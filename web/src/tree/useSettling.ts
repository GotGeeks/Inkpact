import { onBeforeUnmount, ref } from 'vue'

/** How long a to-do stays where it was ticked, after the last tick: long enough to see which one it was, and to take it back. */
export const HOLD_MS = 700
/** How long its row takes to fold shut: the time of `--animate-row-out`. */
export const FOLD_MS = 200
/** How long the place it went to is lit: the time of `--animate-landed`. */
export const LANDED_MS = 1200

/**
 * To-dos whose box was pressed in the list. They would be gone under Completed in the same instant, and on a phone it is hard to
 * see what happened. So each stays at its place for a moment with its new box, then folds shut, and where it went is lit.
 * Those that are ticked shortly after each other go together, so that no row moves under the finger on its way to the next.
 *
 * `doneNow` says whether a to-do is done, and undefined for one that is gone.
 */
export function useSettling(doneNow: (id: string) => boolean | undefined) {
  /** Where each of them still stands: among the done ones or not. */
  const held = ref(new Map<string, { done: boolean; folding: boolean }>())
  /** Those that just arrived. `round` tells one arrival from the next, so that the light starts again. */
  const landed = ref<{ round: number; ids: ReadonlySet<string> }>({ round: 0, ids: new Set() })

  let holdTimer: ReturnType<typeof setTimeout> | undefined
  let foldTimer: ReturnType<typeof setTimeout> | undefined
  let landedTimer: ReturnType<typeof setTimeout> | undefined

  /** The box of this one is pressed. Called before the page changes. */
  function press(id: string) {
    // Pressed again before it left: it stays where it is.
    if (held.value.delete(id)) return
    const done = doneNow(id)
    if (done === undefined) return
    held.value.set(id, { done, folding: false })
    clearTimeout(holdTimer)
    holdTimer = setTimeout(fold, HOLD_MS)
  }

  function fold() {
    for (const each of held.value.values()) each.folding = true
    // Shorter than the hold, so these are gone before the next ones fold.
    foldTimer = setTimeout(land, FOLD_MS)
  }

  function land() {
    const ids = new Set<string>()
    for (const [id, { done, folding }] of held.value) {
      if (!folding) continue
      held.value.delete(id)
      // After a refusal of the server it is what it was, and went nowhere.
      const now = doneNow(id)
      if (now !== undefined && now !== done) ids.add(id)
    }
    if (ids.size === 0) return
    landed.value = { round: landed.value.round + 1, ids }
    clearTimeout(landedTimer)
    // A row that is drawn again later, as its folder opens, is not lit again.
    landedTimer = setTimeout(() => {
      landed.value = { ...landed.value, ids: new Set() }
    }, LANDED_MS)
  }

  onBeforeUnmount(() => {
    clearTimeout(holdTimer)
    clearTimeout(foldTimer)
    clearTimeout(landedTimer)
  })

  return {
    press,
    landed,
    /** Whether a to-do stands among the done ones, when that is not yet what it is. */
    placeOf: (id: string) => held.value.get(id)?.done,
    /** Whether its row is folding shut. Not when it turned back into what it was on the way. */
    isFolding(id: string) {
      const each = held.value.get(id)
      return each !== undefined && each.folding && doneNow(id) !== each.done
    },
  }
}
