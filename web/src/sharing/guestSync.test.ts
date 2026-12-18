import { afterEach, describe, expect, it, vi } from 'vitest'
import * as Y from 'yjs'
import { applyFirstParagraph, FIELD } from '../editor/firstParagraph'
import { FakeSyncHub } from '../testing/fakeSyncHub'
import { createGuestSync, type GuestSync } from './guestSync'

const LINK = '5b7e2c1a-0000-4000-8000-0000000000aa'
const PAGE = '0a1b2c3d-0000-4000-8000-000000000001'

let sync: GuestSync | null = null
afterEach(() => {
  sync?.destroy()
  sync = null
})

const tick = () => new Promise((resolve) => setTimeout(resolve, 0))

function textOf(doc: Y.Doc): Y.XmlText {
  return (doc.getXmlFragment(FIELD).get(0) as Y.XmlElement).get(0) as Y.XmlText
}

describe('createGuestSync', () => {
  it('tells the guest when the page was replaced under typing the server never got', async () => {
    const hub = new FakeSyncHub()
    const start = new Y.Doc()
    applyFirstParagraph(start)
    textOf(start).insert(0, 'old')
    hub.store(PAGE, Y.encodeStateAsUpdate(start))
    const lost = vi.fn()
    sync = createGuestSync(LINK, {
      onEnded: vi.fn(),
      onConnectFailing: vi.fn(),
      onEditsLost: lost,
      createSocket: hub.createSocket,
    })
    const handle = sync.open(PAGE, { init: applyFirstParagraph })
    for (let i = 0; i < 5; i++) await tick()
    expect(textOf(handle.doc).toString()).toBe('old')

    // A restore replaces the page while the guest's typing is on its way.
    const author = new Y.Doc()
    Y.applyUpdate(author, Y.encodeStateAsUpdate(hub.doc(PAGE)))
    let replacement: Uint8Array = new Uint8Array()
    author.on('update', (update: Uint8Array) => (replacement = update))
    author.transact(() => {
      const fragment = author.getXmlFragment(FIELD)
      fragment.delete(0, fragment.length)
      const paragraph = new Y.XmlElement('paragraph')
      paragraph.insert(0, [new Y.XmlText('new')])
      fragment.insert(0, [paragraph])
    })
    hub.holding = true
    hub.publish(PAGE, replacement)
    await tick()
    textOf(handle.doc).insert(3, ' typed meanwhile')
    await tick()
    hub.release()
    for (let i = 0; i < 5; i++) await tick()

    expect(lost).toHaveBeenCalledWith(PAGE)
  })

  it('says the link ended when the server ends the session', async () => {
    const hub = new FakeSyncHub()
    const ended = vi.fn()
    sync = createGuestSync(LINK, {
      onEnded: ended,
      onConnectFailing: vi.fn(),
      createSocket: hub.createSocket,
    })
    sync.open(PAGE, { init: applyFirstParagraph })
    await tick()
    expect(sync.connection).toBe('open')

    hub.current.serverClose(4401, 'session_ended')
    await tick()
    expect(ended).toHaveBeenCalledOnce()
    expect(sync.connection).toBe('offline')
  })
})
