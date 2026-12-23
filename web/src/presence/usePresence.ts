import { onScopeDispose, readonly, ref, shallowRef, watch, type Ref } from 'vue'
import type { Awareness } from 'y-protocols/awareness'
import type { PageState } from '../sync/syncClient'
import { peerOf, PresenceColours, type Person } from './people'

export interface Presence {
  /** Everyone else on the page, one entry per person, in the order they came. */
  readonly people: Readonly<Ref<readonly Person[]>>
  /** The person behind a client's caret; null for this person's own other devices, and for a state that says nobody. */
  personOf(clientId: number): Person | null
}

/**
 * Says that this person is on the page, and keeps who else is (run 2.7, decision 2). Someone counts as here while the page
 * is open in a visible tab and in step with the server. A hidden tab leaves and comes back: its timers are slowed so much
 * that the others would see it vanish and return every minute.
 */
export function usePresence(options: {
  awareness: Awareness
  state: () => PageState | undefined
  /** The signed-in person, whose other devices are left out. Null for a guest of a share link. */
  userId: () => string | null
}): Presence {
  const { awareness } = options
  const colours = new PresenceColours()
  const people = shallowRef<readonly Person[]>([])

  const visible = ref(document.visibilityState === 'visible')
  const onVisibility = () => (visible.value = document.visibilityState === 'visible')
  document.addEventListener('visibilitychange', onVisibility)

  // While the page is syncing the state is kept but not sent: the sync client announces it with the Sync that follows.
  watch(
    () => visible.value && (options.state() === 'synced' || options.state() === 'syncing'),
    (here) => {
      if (here === (awareness.getLocalState() !== null)) return
      // The caret is added by the editor (presenceCarets.ts); who this is, by the server.
      awareness.setLocalState(here ? {} : null)
    },
    { immediate: true, flush: 'sync' },
  )

  function otherOf(clientId: number) {
    if (clientId === awareness.clientID) return null
    const peer = peerOf(awareness.getStates().get(clientId))
    return peer && !(peer.kind === 'person' && peer.key === options.userId()) ? peer : null
  }

  function personOf(clientId: number): Person | null {
    const peer = otherOf(clientId)
    return peer && { ...peer, colour: colours.of(peer.key) }
  }

  function read() {
    const found = new Map<string, NonNullable<ReturnType<typeof otherOf>>>()
    for (const clientId of awareness.getStates().keys()) {
      const peer = otherOf(clientId)
      if (peer && !found.has(peer.key)) found.set(peer.key, peer)
    }
    colours.keepOnly(new Set(found.keys()))
    const next = [...found.values()].map((peer) => ({ ...peer, colour: colours.of(peer.key) }))
    // Every move of a caret comes by here: only a change in who is there is passed on.
    if (!same(people.value, next)) people.value = next
  }
  awareness.on('change', read)
  watch(options.userId, read)
  read()

  onScopeDispose(() => {
    document.removeEventListener('visibilitychange', onVisibility)
    awareness.off('change', read)
    // The page may stay subscribed a while to send its last changes, without anyone looking at it.
    if (awareness.getLocalState() !== null) awareness.setLocalState(null)
  })

  return { people: readonly(people) as Readonly<Ref<readonly Person[]>>, personOf }
}

function same(a: readonly Person[], b: readonly Person[]): boolean {
  return (
    a.length === b.length &&
    a.every((person, i) => {
      const other = b[i]!
      return (
        person.key === other.key &&
        person.kind === other.kind &&
        person.name === other.name &&
        person.colour === other.colour
      )
    })
  )
}
