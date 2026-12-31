import { inject, shallowRef, type InjectionKey, type ShallowRef } from 'vue'

/**
 * The room in the top bar of a narrow screen, between the menu button and the search, where the open page puts its
 * buttons. The element itself and not a selector: the bar goes while the app is offline and a new one comes afterwards,
 * and a Teleport looks a selector up only once. Null when there is no bar.
 */
export const pageBarKey: InjectionKey<Readonly<ShallowRef<HTMLElement | null>>> = Symbol('pageBar')

/** The bar's room for the page, or null outside the shell and where the shell shows no bar. */
export function usePageBar(): Readonly<ShallowRef<HTMLElement | null>> {
  return inject(pageBarKey, () => shallowRef(null), true)
}
