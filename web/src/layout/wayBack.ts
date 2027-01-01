import { onBeforeUnmount } from 'vue'
import { useRouter, type RouteLocationNormalized } from 'vue-router'

/** What an entry of the browser's history remembers: the place in it of the list of pages, below that entry. */
const KEY = 'inkpactList'

/**
 * The way back on a narrow screen, where the list of pages is the home screen. The arrow does what the phone's own back
 * gesture does. To the list goes back to the entry that it has in the browser's history, and does not add another one: from
 * the list the gesture then leaves the app, and does not go through every page that was opened.
 *
 * The browser does not tell what is in its history, so each entry remembers the list's place itself. That also holds after a
 * reload, which a phone does by itself to an app that was away for a while.
 */
export function useWayBack() {
  const router = useRouter()
  /** What vue-router knows of the entry that is open. Nothing where the history is not the browser's (a test). */
  const entry = () => router.options.history.state as { back?: unknown; position?: unknown }

  let listAt: number | null = null

  function remember(to: Pick<RouteLocationNormalized, 'name'>) {
    const { position } = entry()
    if (typeof position !== 'number') return
    const state = (window.history.state ?? {}) as Record<string, unknown>
    // An entry that is new knows nothing yet: what is below it is what was below the one before it, and that one.
    const known = state[KEY] === undefined ? listAt : (state[KEY] as number | null)
    if (to.name === 'home') listAt = position
    // The list was here itself, and a page took its place.
    else listAt = known !== null && known < position ? known : null
    if (state[KEY] !== listAt) window.history.replaceState({ ...state, [KEY]: listAt }, '')
  }

  remember(router.currentRoute.value)
  onBeforeUnmount(
    router.afterEach((to, _from, failure) => {
      if (!failure) remember(to)
    }),
  )

  function toList() {
    const { position } = entry()
    if (router.currentRoute.value.name === 'home') return
    if (listAt !== null && typeof position === 'number') router.go(listAt - position)
    else void router.replace({ name: 'home' })
  }

  /** One step, or to the list when the app was opened here: by a notification, or a link from elsewhere. */
  function back() {
    if (entry().back) router.back()
    else toList()
  }

  return { back, toList }
}
