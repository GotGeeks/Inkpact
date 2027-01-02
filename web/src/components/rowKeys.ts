import { nextTick, type Directive } from 'vue'

/**
 * The keys of a list of rows, such as the to-dos or the trash (run 2.10c, decision 13): the whole list is one stop for the Tab key,
 * Up, Down, Home and End go from row to row, and Right and Left go along what a row has: its box, its link, its buttons. Up and
 * Down stay in the same column, so that a list is ticked off with Space and Down. The tree of pages has keys of its own.
 *
 * A directive on the list, or on what holds a few lists that are one to the person: `v-row-keys`. A row is an `li`. When the row
 * with the focus goes away (ticked, restored, by someone else), the focus goes to the row that took its place. The value, if there
 * is one, says where it goes when no row is left: `v-row-keys="() => heading"`. In a list whose rows are beside each other, Right and
 * Left go from row to row as well: `v-row-keys.across`.
 */
type Fallback = () => HTMLElement | null | undefined

/** Which control has the focus: the number of its row, and its number in that row. */
export interface Place {
  row: number
  column: number
}

interface State {
  /** The control that the Tab key stops at: the one that had the focus last. */
  current: Element | null
  /** Where the focus was just before the list changed. */
  before: Place | null
  /** The rows are beside each other. */
  across: boolean
}

const states = new WeakMap<HTMLElement, State>()

const CONTROLS = 'a[href], button:not(:disabled), input[type="checkbox"]:not(:disabled)'

function rowsOf(list: HTMLElement): HTMLElement[][] {
  const rows = new Map<Element, HTMLElement[]>()
  for (const control of list.querySelectorAll<HTMLElement>(CONTROLS)) {
    const row = control.closest('li')
    if (!row || !list.contains(row)) continue
    const controls = rows.get(row)
    if (controls) controls.push(control)
    else rows.set(row, [control])
  }
  return [...rows.values()]
}

/** The place of this control in the list; null when it is not in it. */
export function placeIn(list: HTMLElement, control: Element | null): Place | null {
  const rows = rowsOf(list)
  for (const [row, controls] of rows.entries()) {
    const column = controls.findIndex((each) => each === control)
    if (column >= 0) return { row, column }
  }
  return null
}

/** Focuses what is in this place now, or the last row when there are fewer. False when there is no row. */
export function focusPlace(list: HTMLElement, { row, column }: Place): boolean {
  const controls = rowsOf(list)
  const target = controls[Math.min(row, controls.length - 1)]
  if (!target) return false
  target[Math.min(column, target.length - 1)]?.focus()
  return true
}

const focusIsLost = () => !document.activeElement || document.activeElement === document.body

/** One control is a stop for the Tab key: where the person was, else the page that is open, else the first. */
function setStop(list: HTMLElement, state: State) {
  const controls = rowsOf(list).flat()
  const stop =
    controls.find((each) => each === state.current) ??
    controls.find((each) => each.hasAttribute('aria-current')) ??
    controls[0]
  for (const control of controls) {
    const wanted = control === stop ? 0 : -1
    if (control.tabIndex !== wanted) control.tabIndex = wanted
  }
}

function onKeydown(event: KeyboardEvent) {
  if (event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey)
    return
  const list = event.currentTarget as HTMLElement
  const target = event.target as HTMLElement
  const rows = rowsOf(list)
  const row = rows.findIndex((controls) => controls.includes(target))
  const controls = rows[row]
  if (!controls) return
  const column = controls.indexOf(target)
  const across = states.get(list)?.across

  const go = (to: Place) => {
    // Also at the end of the list: the page does not start to scroll there.
    event.preventDefault()
    focusPlace(list, to)
  }
  switch (event.key) {
    case 'ArrowDown':
      go({ row: row + 1, column })
      break
    case 'ArrowUp':
      go({ row: Math.max(row - 1, 0), column })
      break
    case 'Home':
      go({ row: 0, column })
      break
    case 'End':
      go({ row: rows.length - 1, column })
      break
    case 'ArrowRight':
      go(across ? { row: row + 1, column } : { row, column: column + 1 })
      break
    case 'ArrowLeft':
      go(across ? { row: Math.max(row - 1, 0), column } : { row, column: Math.max(column - 1, 0) })
      break
    case 'Enter':
      // As in the tree: Space ticks and Enter opens. A box does nothing with Enter by itself.
      if (target instanceof HTMLInputElement) {
        event.preventDefault()
        controls.find((each) => each.matches('a[href]'))?.click()
      }
      break
  }
}

export const vRowKeys: Directive<HTMLElement, Fallback | undefined, 'across'> = {
  mounted(list, { modifiers }) {
    const state: State = { current: null, before: null, across: modifiers.across === true }
    states.set(list, state)
    list.addEventListener('keydown', onKeydown)
    list.addEventListener('focusin', (event) => {
      if (!placeIn(list, event.target as Element)) return
      state.current = event.target as Element
      setStop(list, state)
    })
    setStop(list, state)
  },
  beforeUpdate(list) {
    const state = states.get(list)
    if (state) state.before = placeIn(list, document.activeElement)
  },
  updated(list, { value: fallback }) {
    const state = states.get(list)
    if (!state) return
    setStop(list, state)
    const { before } = state
    state.before = null
    if (before && focusIsLost() && !focusPlace(list, before)) fallback?.()?.focus()
  },
  beforeUnmount(list) {
    const state = states.get(list)
    if (state) state.before = placeIn(list, document.activeElement)
  },
  unmounted(list, { value: fallback }) {
    if (!states.get(list)?.before) return
    // What is left of the view is on the screen then. When the whole view went, there is no fallback either.
    void nextTick(() => {
      const target = fallback?.()
      if (target?.isConnected && focusIsLost()) target.focus()
    })
  },
}
