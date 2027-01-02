import { inject, onBeforeUnmount, readonly, ref, type InjectionKey, type Ref } from 'vue'
import { LANDED_MS } from '../tree/useSettling'

/**
 * On a narrow screen: the page that the person came back to the list from, for as long as its line is lit there. It may stand in
 * more than one list, and the eye is at the one it was opened from.
 */
export const justLeftKey: InjectionKey<Readonly<Ref<string | null>>> = Symbol('justLeft')

/** The page whose line is lit, or null: most of the time, and always on a wide screen. */
export function useJustLeft(): Readonly<Ref<string | null>> {
  return inject(justLeftKey, () => ref(null), true)
}

/** For the shell, which knows when someone comes back: `light` starts it. */
export function useLight() {
  const page = ref<string | null>(null)
  let timer: ReturnType<typeof setTimeout> | undefined
  function light(id: string) {
    page.value = id
    clearTimeout(timer)
    // A line that is drawn again later, as its folder opens, is not lit again.
    timer = setTimeout(() => (page.value = null), LANDED_MS)
  }
  onBeforeUnmount(() => clearTimeout(timer))
  return { page: readonly(page), light }
}
