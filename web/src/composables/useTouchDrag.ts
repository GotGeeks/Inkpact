import { onBeforeUnmount } from 'vue'

/** How close to the edge of the list the finger scrolls it, and how fast at the very edge. */
const EDGE_PX = 56
const MAX_STEP_PX = 14

export interface TouchDragOptions {
  /** The finger is at this place on the screen: on the way, or because the list scrolled under it. */
  onMove: (x: number, y: number) => void
  onDrop: () => void
  /** The drag ended without a drop: Escape, a second finger, or the browser took the touch over. */
  onCancel: () => void
}

/** The element that scrolls the list this one is in. */
function scrollerOf(element: Element): Element | null {
  for (let at = element.parentElement; at; at = at.parentElement) {
    const { overflowY } = getComputedStyle(at)
    if ((overflowY === 'auto' || overflowY === 'scroll') && at.scrollHeight > at.clientHeight)
      return at
  }
  return null
}

/** How far a list goes in one frame for a finger at `y`: 0 away from its edges, faster the closer to one. */
export function scrollStep(y: number, top: number, bottom: number): number {
  const edge = Math.min(EDGE_PX, (bottom - top) / 4)
  if (edge <= 0) return 0
  if (y < top + edge) return -Math.ceil(Math.min(1, (top + edge - y) / edge) * MAX_STEP_PX)
  if (y > bottom - edge) return Math.ceil(Math.min(1, (y - bottom + edge) / edge) * MAX_STEP_PX)
  return 0
}

/**
 * Dragging by a handle with a finger, which the browser's own drag and drop does not do. The handle needs `touch-none`, or
 * the browser scrolls instead. Near the top or the bottom of its list, the list scrolls along.
 */
export function useTouchDrag({ onMove, onDrop, onCancel }: TouchDragOptions) {
  let pointerId: number | null = null
  let handle: Element | null = null
  let scroller: Element | null = null
  let at = { x: 0, y: 0 }
  let frame = 0

  function stop() {
    cancelAnimationFrame(frame)
    pointerId = null
    handle = null
    scroller = null
    window.removeEventListener('pointermove', move)
    window.removeEventListener('pointerup', up)
    window.removeEventListener('pointercancel', cancelled)
    window.removeEventListener('pointerdown', second, true)
    window.removeEventListener('keydown', key, true)
  }

  function move(event: PointerEvent) {
    if (event.pointerId !== pointerId) return
    at = { x: event.clientX, y: event.clientY }
    onMove(at.x, at.y)
  }

  function up(event: PointerEvent) {
    if (event.pointerId !== pointerId) return
    stop()
    onDrop()
  }

  function giveUp() {
    stop()
    onCancel()
  }

  function cancelled(event: PointerEvent) {
    if (event.pointerId === pointerId) giveUp()
  }

  function second(event: PointerEvent) {
    if (event.pointerId !== pointerId) giveUp()
  }

  function key(event: KeyboardEvent) {
    if (event.key !== 'Escape') return
    // For the drag, and not for the menu the list is in.
    event.preventDefault()
    event.stopPropagation()
    giveUp()
  }

  function scroll() {
    if (pointerId === null) return
    if (scroller) {
      const box = scroller.getBoundingClientRect()
      const step = scrollStep(at.y, box.top, box.bottom)
      const before = scroller.scrollTop
      if (step !== 0) scroller.scrollTop += step
      if (scroller.scrollTop !== before) onMove(at.x, at.y)
    }
    frame = requestAnimationFrame(scroll)
  }

  /** Begins a drag at the press on a handle. */
  function start(event: PointerEvent) {
    if (pointerId !== null || event.button !== 0) return
    handle = event.currentTarget as Element
    pointerId = event.pointerId
    at = { x: event.clientX, y: event.clientY }
    scroller = scrollerOf(handle)
    window.addEventListener('pointermove', move)
    window.addEventListener('pointerup', up)
    window.addEventListener('pointercancel', cancelled)
    window.addEventListener('pointerdown', second, true)
    window.addEventListener('keydown', key, true)
    frame = requestAnimationFrame(scroll)
  }

  onBeforeUnmount(stop)

  return { start }
}
