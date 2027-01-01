import { onBeforeUnmount } from 'vue'

/** How long a finger rests before the press counts as long, as on a phone's home screen. */
export const LONG_PRESS_MS = 500
/** A finger never rests perfectly still: this much drift still counts as holding, more is a scroll. */
export const LONG_PRESS_TOLERANCE_PX = 10
/** A finger put down this soon after a scroll most likely stops a fling, and does not press. */
export const SCROLL_SETTLE_MS = 150
/** How long after the finger lifts its click may still come: WebKit sends it a little later. */
export const LIFT_CLICK_MS = 400

const LIFT_EVENTS = ['pointerup', 'pointercancel', 'touchend', 'touchcancel'] as const

/**
 * A long press with a finger, after GarageStack's. Bind the result to a list (`v-bind`): a press that rests for
 * {@link LONG_PRESS_MS} calls `onLongPress` with the element under the finger and how far from the left of the screen the
 * finger is, unless `accepts` refuses that element. A mouse or a pen never does. Moving or lifting the finger, a scroll, or
 * a second finger ends the press. Once it fired, the click and the context menu that the same press may still bring are
 * swallowed, so that what is under the finger does not open as well.
 */
export function useLongPress(
  onLongPress: (pressed: Element, x: number) => void,
  accepts: (pressed: Element) => boolean = () => true,
) {
  let timer: ReturnType<typeof setTimeout> | undefined
  let start: { x: number; y: number; target: Element } | null = null
  let lastScrollAt = Number.NEGATIVE_INFINITY

  // While swallowing: what the lift listeners were added to, and the timer that ends it.
  let liftTargets: EventTarget[] = []
  let liftTimer: ReturnType<typeof setTimeout> | undefined

  function cancel() {
    clearTimeout(timer)
    timer = undefined
    start = null
  }

  function onScroll(event: Event) {
    lastScrollAt = event.timeStamp
    cancel()
  }
  // Scroll events do not bubble, but a capturing listener on the window hears those of every list.
  window.addEventListener('scroll', onScroll, { capture: true, passive: true })

  function swallow(event: Event) {
    event.preventDefault()
    event.stopPropagation()
  }

  function stopSwallowing() {
    clearTimeout(liftTimer)
    window.removeEventListener('click', swallow, true)
    window.removeEventListener('contextmenu', swallow, true)
    window.removeEventListener('pointerdown', stopSwallowing, true)
    for (const target of liftTargets)
      for (const type of LIFT_EVENTS) target.removeEventListener(type, lifted, true)
    liftTargets = []
  }

  function lifted() {
    clearTimeout(liftTimer)
    liftTimer = setTimeout(stopSwallowing, LIFT_CLICK_MS)
  }

  function swallowRestOfPress(pressed: Element) {
    stopSwallowing()
    window.addEventListener('click', swallow, true)
    window.addEventListener('contextmenu', swallow, true)
    // A new touch means that the finger is up, whether or not its lift was heard: that click is another press's.
    window.addEventListener('pointerdown', stopSwallowing, true)
    // WebKit keeps sending a touch's events to the element it began on, even once that left the page, where they do not
    // reach the window: the lift is listened for on both.
    liftTargets = [window, pressed]
    for (const target of liftTargets)
      for (const type of LIFT_EVENTS) target.addEventListener(type, lifted, true)
  }

  function fire() {
    if (!start) return
    const { target: pressed, x } = start
    cancel()
    swallowRestOfPress(pressed)
    // Chrome refuses a vibration before the first tap on the page, and logs it.
    if (navigator.userActivation?.hasBeenActive) navigator.vibrate?.(10)
    onLongPress(pressed, x)
  }

  function onPointerdown(event: PointerEvent) {
    cancel()
    if (event.pointerType !== 'touch' || !event.isPrimary) return
    if (!(event.target instanceof Element) || !accepts(event.target)) return
    if (event.timeStamp - lastScrollAt < SCROLL_SETTLE_MS) return
    start = { x: event.clientX, y: event.clientY, target: event.target }
    timer = setTimeout(fire, LONG_PRESS_MS)
  }

  function onPointermove(event: PointerEvent) {
    if (!start) return
    if (Math.hypot(event.clientX - start.x, event.clientY - start.y) > LONG_PRESS_TOLERANCE_PX)
      cancel()
  }

  // Android opens a context menu of its own on a long press, at about the same moment and sometimes a little sooner: that is
  // the long press too.
  function onContextmenu(event: Event) {
    if (!start) return
    event.preventDefault()
    fire()
  }

  onBeforeUnmount(() => {
    cancel()
    stopSwallowing()
    window.removeEventListener('scroll', onScroll, true)
  })

  return {
    onPointerdown,
    onPointermove,
    onPointerup: cancel,
    onPointercancel: cancel,
    onContextmenu,
  }
}
