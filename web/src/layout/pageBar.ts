import { inject, shallowRef, type InjectionKey, type ShallowRef } from 'vue'

/**
 * The room in the top bar of a narrow screen, between the way back and the search, where the open page puts its
 * buttons. The element itself and not a selector: the bar goes while the app is offline and a new one comes afterwards,
 * and a Teleport looks a selector up only once. Null when there is no bar.
 */
export const pageBarKey: InjectionKey<Readonly<ShallowRef<HTMLElement | null>>> = Symbol('pageBar')

/** The bar's room for the page, or null outside the shell and where the shell shows no bar. */
export function usePageBar(): Readonly<ShallowRef<HTMLElement | null>> {
  return inject(pageBarKey, () => shallowRef(null), true)
}

/** How high the bar at the bottom is that a narrow screen has on every screen, in pixels: what stays in sight lies above it. */
export const bottomBarKey: InjectionKey<() => number> = Symbol('bottomBar')

/** Its height when it is asked for, or 0 where there is no such bar. */
export function useBottomBar(): () => number {
  return inject(bottomBarKey, () => () => 0, true)
}
