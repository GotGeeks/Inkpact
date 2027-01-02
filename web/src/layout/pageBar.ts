import { inject, shallowRef, type InjectionKey, type ShallowRef } from 'vue'

/**
 * The room in the top bar of a narrow screen, between the way back and the search, where the open page puts its
 * buttons, and the list of pages its search field. The element itself and not a selector: the bar goes while the app is offline and a new one comes afterwards,
 * and a Teleport looks a selector up only once. Null when there is no bar.
 */
export const pageBarKey: InjectionKey<Readonly<ShallowRef<HTMLElement | null>>> = Symbol('pageBar')

/** That room, or null outside the shell and where the shell shows no bar. */
export function usePageBar(): Readonly<ShallowRef<HTMLElement | null>> {
  return inject(pageBarKey, () => shallowRef(null), true)
}

/**
 * How much of the screen the bar at the bottom of a narrow screen takes now, in pixels: what stays in sight lies above it. It slides
 * away while a page is read, so this changes, and can be watched.
 */
export const bottomBarKey: InjectionKey<() => number> = Symbol('bottomBar')

/** Its height while it is there, or else 0. */
export function useBottomBar(): () => number {
  return inject(bottomBarKey, () => () => 0, true)
}
