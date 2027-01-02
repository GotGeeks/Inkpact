import { onBeforeUnmount, readonly, ref, type Ref } from 'vue'

/**
 * Less than this is not a keyboard: the address bar of the browser that comes and goes, or the row of keys that an iPhone shows
 * with a separate keyboard.
 */
const LEAST = 120

/**
 * Whether the on-screen keyboard is open. It makes the part of the page that is in sight lower and leaves the layout as it is
 * (see useKeyboardInset). Also true on an iPhone that moved the page up under the keyboard, where nothing is covered; not for
 * a page that is zoomed in. False where there is no visual viewport.
 */
export function useOnScreenKeyboard(): Readonly<Ref<boolean>> {
  const open = ref(false)
  const viewport = window.visualViewport ?? null
  function update() {
    if (!viewport) return
    open.value = document.documentElement.clientHeight - viewport.height * viewport.scale >= LEAST
  }
  viewport?.addEventListener('resize', update)
  update()
  onBeforeUnmount(() => viewport?.removeEventListener('resize', update))
  return readonly(open)
}
