import { computed, readonly, ref, type Ref } from 'vue'
import { useOnScreenKeyboard } from '../composables/useOnScreenKeyboard'

/** So far is scrolling, in pixels. Less is a finger that is not still. */
const STEP = 8
/** So near the top the bar is always there. An iPhone springs back there, which is no scrolling down. */
const TOP = 24

/**
 * The bar at the bottom of a narrow screen makes room for what is read: it slides away on the way down, and comes back on the
 * way up and at the end, where the page has room for it. It lies over the page, so that nothing in the page moves with it.
 * While the on-screen keyboard is open the room is the keyboard's and the editor's.
 *
 * `stays` is for the list of pages: people go from there to somewhere else, and do not read.
 */
export function useBarAway(bar: () => HTMLElement | undefined, stays: Readonly<Ref<boolean>>) {
  const keyboard = useOnScreenKeyboard()
  const scrolled = ref(false)
  let last = 0

  /** With the keyboard, and not after a tap: what was tapped keeps the focus, and would keep the bar. */
  const hasKeyboardFocus = () =>
    bar()?.contains(document.activeElement) === true &&
    document.activeElement!.matches(':focus-visible')

  /** What is read was scrolled. */
  function onScroll(event: Event) {
    const { scrollTop, clientHeight, scrollHeight } = event.currentTarget as HTMLElement
    const by = scrollTop - last
    // Slow scrolling comes in steps of a pixel or two, which count together.
    if (Math.abs(by) >= STEP) last = scrollTop
    const atEnd = scrollTop + clientHeight > scrollHeight - (bar()?.offsetHeight ?? 0)
    if (scrollTop < TOP || atEnd || by <= -STEP) scrolled.value = false
    else if (by >= STEP && !keyboard.value && !hasKeyboardFocus()) scrolled.value = true
  }

  /** Another screen came, or the focus went into the bar. */
  function show() {
    scrolled.value = false
  }

  const away = computed(() => !stays.value && (scrolled.value || keyboard.value))
  return { away: readonly(away), onScroll, show }
}
