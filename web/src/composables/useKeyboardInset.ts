import { onBeforeUnmount, ref, watch, type Ref } from 'vue'

const PROPERTIES = { editor: '--keyboard-inset', dialog: '--dialog-inset' } as const

/** Who needs which property now: it goes when the last of them stops, as one dialog can lie over another. */
const users = { editor: new Set<symbol>(), dialog: new Set<symbol>() }

/**
 * How far the on-screen keyboard covers the bottom of the page, in pixels, while `active`. The layout viewport does not
 * shrink when the keyboard opens (on iOS, and on Android Chrome by default), only the visual viewport does, so this is
 * the layout height minus the visual viewport's height and its offset. Written on the document element (through the style
 * object, which the strict policy allows) for whatever has to sit above the keyboard, and removed again when nobody
 * needs it. Zero where there is no visual viewport.
 *
 * The bar of the editor reads `--keyboard-inset`: on a page that is zoomed in, it follows the part that is on the screen.
 * `atLeast` is what covers the bottom when there is no keyboard: the app's own bar, which the editor's then lies above. It is
 * followed when it changes.
 * A dialog reads `--dialog-inset`, which counts the keyboard alone: zooming in on a dialog must not make it smaller.
 */
export function useKeyboardInset(
  active: Ref<boolean>,
  purpose: keyof typeof PROPERTIES = 'editor',
  atLeast: () => number = () => 0,
): Ref<number> {
  const inset = ref(0)
  const property = PROPERTIES[purpose]
  const me = Symbol(purpose)
  const viewport = typeof window === 'undefined' ? null : (window.visualViewport ?? null)

  function update() {
    if (!viewport) return
    const zoomed = purpose === 'dialog' && viewport.scale > 1
    const onScreen = zoomed
      ? viewport.height * viewport.scale
      : viewport.height + viewport.offsetTop
    const covered = Math.round(document.documentElement.clientHeight - onScreen)
    inset.value = Math.max(atLeast(), covered)
    document.documentElement.style.setProperty(property, `${inset.value}px`)
  }

  function stop() {
    viewport?.removeEventListener('resize', update)
    viewport?.removeEventListener('scroll', update)
    inset.value = 0
    if (users[purpose].delete(me) && users[purpose].size === 0)
      document.documentElement.style.removeProperty(property)
  }

  watch(
    active,
    (on) => {
      if (!viewport) return
      if (on) {
        users[purpose].add(me)
        viewport.addEventListener('resize', update)
        viewport.addEventListener('scroll', update)
        update()
      } else stop()
    },
    { immediate: true },
  )
  watch(atLeast, () => active.value && update())
  onBeforeUnmount(stop)
  return inset
}
