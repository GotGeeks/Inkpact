import { effectScope, nextTick, ref, type EffectScope } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { Awareness, removeAwarenessStates } from 'y-protocols/awareness'
import * as Y from 'yjs'
import type { PageState } from '../sync/syncClient'
import { usePresence, type Presence } from './usePresence'

const ME = 'me'

let awareness: Awareness
let scope: EffectScope
let visibility: DocumentVisibilityState
const state = ref<PageState | undefined>('synced')

beforeEach(() => {
  awareness = new Awareness(new Y.Doc())
  awareness.setLocalState(null)
  scope = effectScope()
  visibility = 'visible'
  state.value = 'synced'
  vi.spyOn(document, 'visibilityState', 'get').mockImplementation(() => visibility)
})
afterEach(() => {
  scope.stop()
  awareness.destroy()
  vi.restoreAllMocks()
})

const start = (userId: string | null = ME): Presence =>
  scope.run(() => usePresence({ awareness, state: () => state.value, userId: () => userId }))!

function show(next: DocumentVisibilityState) {
  visibility = next
  document.dispatchEvent(new Event('visibilitychange'))
}

/** Someone's state as the server relays it. */
function arrive(clientId: number, key: string, name?: string, more: object = {}) {
  const known = awareness.states.has(clientId)
  awareness.states.set(clientId, {
    who: { key, kind: name === undefined ? 'guest' : 'person', name },
    ...more,
  })
  awareness.meta.set(clientId, { clock: 1, lastUpdated: Date.now() })
  const ids = { added: [] as number[], updated: [] as number[], removed: [] as number[] }
  ids[known ? 'updated' : 'added'].push(clientId)
  awareness.emit('change', [ids, 'server'])
}

const names = (presence: Presence) => presence.people.value.map((person) => person.name)

describe('saying this person is here', () => {
  it('says so while the page is in step and the tab can be seen, with nothing about who it is', () => {
    start()
    expect(awareness.getLocalState()).toEqual({})
  })

  it('leaves when the tab is hidden, and is back when it is shown', () => {
    start()
    show('hidden')
    expect(awareness.getLocalState()).toBeNull()
    show('visible')
    expect(awareness.getLocalState()).toEqual({})
  })

  it('does not say so for a page that opens in a hidden tab', () => {
    visibility = 'hidden'
    start()
    expect(awareness.getLocalState()).toBeNull()
  })

  it.each(['missing', 'full', 'tooLarge', 'blocked'] as const)(
    'leaves a page that is %s, and nothing else brings it back',
    async (bad) => {
      start()
      state.value = bad
      await nextTick()
      expect(awareness.getLocalState()).toBeNull()
      show('hidden')
      show('visible')
      expect(awareness.getLocalState()).toBeNull()
    },
  )

  it('keeps the caret through a reconnect, for the sync client to announce again', async () => {
    start()
    awareness.setLocalStateField('cursor', { anchor: 1, head: 1 })
    state.value = 'syncing'
    await nextTick()
    state.value = 'synced'
    await nextTick()
    expect(awareness.getLocalState()).toEqual({ cursor: { anchor: 1, head: 1 } })
  })

  it('leaves with the editor, also when the page stays subscribed to send its last changes', () => {
    start()
    scope.stop()
    expect(awareness.getLocalState()).toBeNull()
    show('hidden')
    show('visible')
    expect(awareness.getLocalState()).toBeNull()
  })
})

describe('who else is here', () => {
  it('is everyone else, in the order they came, and one entry for a person with two devices', () => {
    const presence = start()
    arrive(11, 'maria', 'Maria')
    arrive(12, 'x1')
    arrive(13, 'maria', 'Maria')
    expect(names(presence)).toEqual(['Maria', null])
    expect(presence.personOf(11)?.colour).toBe(presence.personOf(13)?.colour)

    removeAwarenessStates(awareness, [11], 'server')
    expect(names(presence)).toEqual([null, 'Maria'])
    removeAwarenessStates(awareness, [13], 'server')
    expect(names(presence)).toEqual([null])
  })

  it('leaves out this person’s own other devices, in the list and as a caret', () => {
    const presence = start()
    arrive(11, ME, 'Me elsewhere')
    expect(presence.people.value).toEqual([])
    expect(presence.personOf(11)).toBeNull()
    expect(presence.personOf(awareness.clientID)).toBeNull()
  })

  it('shows a guest everyone, as there is no user to leave out', () => {
    const presence = start(null)
    arrive(11, 'random')
    expect(presence.people.value).toHaveLength(1)
  })

  it('finds who was there before the editor opened', () => {
    arrive(11, 'maria', 'Maria')
    expect(names(start())).toEqual(['Maria'])
  })

  it('stays the same list while a caret moves', () => {
    const presence = start()
    arrive(11, 'maria', 'Maria')
    const before = presence.people.value
    arrive(11, 'maria', 'Maria', { cursor: { anchor: 1, head: 2 } })
    expect(presence.people.value).toBe(before)
    arrive(11, 'maria', 'Maria B', { cursor: { anchor: 1, head: 2 } })
    expect(names(presence)).toEqual(['Maria B'])
  })

  it('gives everyone the colour of their caret', () => {
    const presence = start()
    for (let i = 0; i < 5; i++) arrive(20 + i, `p${i}`, `Person ${i}`)
    presence.people.value.forEach((person, i) =>
      expect(presence.personOf(20 + i)?.colour).toBe(person.colour),
    )
    expect(new Set(presence.people.value.map((person) => person.colour)).size).toBe(4)
  })
})
