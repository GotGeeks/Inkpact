import * as Y from 'yjs'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { applyFirstParagraph } from '../editor/firstParagraph'
import { OfflineDocument } from '../offline/offlineDocument'
import type { CachedPage, OfflineRepository } from '../offline/types'
import { makeEditor, pressKey, typeText } from '../testing/editor'
import { FakeSyncHub, type FakeSocket, type HubMode } from '../testing/fakeSyncHub'
import {
  at,
  changes,
  everybodyLeaves,
  html,
  lines,
  pageId,
  person,
  settle,
  type,
} from '../testing/people'
import { SyncClient } from './syncClient'
import { applyFromOthers, BLOCKS, INLINE, TEXT_BLOCKS } from './unseenText'

afterEach(everybodyLeaves)

describe('text typed into a block that somebody else changes at the same time', () => {
  describe.each(['diff', 'log'] as HubMode[])('with a server in %s mode', (mode) => {
    async function two(page: string) {
      const hub = new FakeSyncHub()
      hub.mode = mode
      const typist = await person(hub)
      typist.editor.commands.setContent(page)
      await settle()
      return { hub, typist, changer: await person(hub) }
    }

    it.each(changes)('is kept when it $name by somebody who was offline', async (c) => {
      const { hub, typist, changer } = await two(c.page)
      changer.leave()
      type(typist.editor, at(typist.editor, 'one', 'end'), ' and more')
      c.change(changer.editor)
      await settle()
      await changer.comeBack()

      for (const each of [typist, changer]) expect(html(each.editor)).toBe(c.result)
      expect(Y.encodeStateVector(hub.doc(pageId))).toEqual(Y.encodeStateVector(typist.handle.doc))
      // It is in the page, so there is nothing to keep a copy of.
      expect([...typist.lost, ...changer.lost]).toEqual([])
    })

    it.each(changes)('is kept when it $name at the same moment', async (c) => {
      const { typist, changer } = await two(c.page)
      const { clientID } = typist.handle.doc
      // Neither has anything of the other before both are done.
      type(typist.editor, at(typist.editor, 'one', 'end'), ' and more')
      c.change(changer.editor)
      await settle()

      for (const each of [typist, changer]) expect(html(each.editor)).toBe(c.result)
      // Yjs gives a document another id when it thinks that two have the same, and presence still has the old one then.
      expect(typist.handle.doc.clientID).toBe(clientID)
    })
  })

  async function two(page: string) {
    const hub = new FakeSyncHub()
    const typist = await person(hub)
    typist.editor.commands.setContent(page)
    await settle()
    return { hub, typist, changer: await person(hub) }
  }

  it('is kept when the person who typed it has left before the other is back', async () => {
    const { hub, typist, changer } = await two('<p>one two</p><p>after</p>')
    changer.leave()
    type(typist.editor, at(typist.editor, 'two', 'end'), ' typed on Monday')
    await settle()
    typist.leave()
    changer.editor.chain().setTextSelection(1).setHeading({ level: 2 }).run()
    await changer.comeBack()

    expect(html(changer.editor)).toBe('<h2>one two typed on Monday</h2><p>after</p>')
    expect(html((await person(hub)).editor)).toBe(html(changer.editor))
  })

  it('is kept when the page was loaded again while the other was offline', async () => {
    const { hub, typist, changer } = await two('<p>one two</p><p>after</p>')
    changer.leave()
    changer.editor.chain().setTextSelection(1).setHeading({ level: 1 }).run()
    // What the device keeps of the page, in another tab later on.
    const stored = Y.encodeStateAsUpdate(changer.handle.doc)
    type(typist.editor, at(typist.editor, 'two', 'end'), ' three')
    await settle()

    const repository = {
      readSnapshots: async () => [{ update: stored, unconfirmed: 1 }],
      saveSnapshot: async () => {},
    } as unknown as OfflineRepository
    const kept = await OfflineDocument.open(repository, {} as CachedPage, false, () => {})
    const reopened = await person(hub, kept.doc)
    await settle()
    for (const each of [typist, reopened])
      expect(html(each.editor)).toBe('<h1>one two three</h1><p>after</p>')
  })

  it('keeps what was typed at several places of one block, each at its place', async () => {
    const { typist, changer } = await two('<p>one two three</p><p>after</p>')
    changer.leave()
    type(typist.editor, at(typist.editor, 'one', 'end'), ' (1)')
    type(typist.editor, at(typist.editor, 'two', 'end'), ' (2)')
    type(typist.editor, at(typist.editor, 'three', 'end'), ' (3)')
    await settle()
    changer.editor.chain().setTextSelection(1).setHeading({ level: 1 }).run()
    await changer.comeBack()
    expect(lines(typist.editor)[0]).toBe('one (1) two (2) three (3)')
  })

  it('keeps a list item that was added to a list which was made another kind of list', async () => {
    const { typist, changer } = await two('<ul><li><p>milk</p></li></ul><p>after</p>')
    changer.leave()
    typist.editor.commands.setTextSelection(at(typist.editor, 'milk', 'end'))
    pressKey(typist.editor, 'Enter')
    typeText(typist.editor, 'eggs')
    await settle()
    changer.editor.chain().setTextSelection(at(changer.editor, 'milk')).toggleOrderedList().run()
    await changer.comeBack()
    for (const each of [typist, changer])
      expect(html(each.editor)).toBe('<ol><li><p>milk</p></li></ol><p>eggs</p><p>after</p>')
  })

  it('keeps whole blocks that were added inside a quote which was deleted, with their formatting', async () => {
    const { typist, changer } = await two('<blockquote><p>said</p></blockquote><p>after</p>')
    changer.leave()
    typist.editor.commands.insertContentAt(
      at(typist.editor, 'said', 'end') + 1,
      '<h2>Title</h2><p>some <strong>bold</strong> text</p><table><tr><td><p>cell</p></td></tr></table>',
    )
    await settle()
    const quote = changer.editor.state.doc.firstChild!
    changer.editor.commands.deleteRange({ from: 0, to: quote.nodeSize })
    await changer.comeBack()
    for (const each of [typist, changer])
      expect(html(each.editor)).toMatch(
        /^<h2>Title<\/h2><p>some <strong>bold<\/strong> text<\/p><table>.*cell.*<\/table><p>after<\/p>$/,
      )
  })

  it('does not bring back what the other had seen when they deleted it', async () => {
    const { typist, changer } = await two('<p>zero</p><p>one two</p><p>after</p>')
    type(typist.editor, at(typist.editor, 'two', 'end'), ' three')
    await settle()
    changer.leave()
    const start = at(changer.editor, 'one') - 1
    changer.editor.commands.deleteRange({ from: start, to: start + 15 })
    await changer.comeBack()
    for (const each of [typist, changer]) expect(html(each.editor)).toBe('<p>zero</p><p>after</p>')
  })

  it('does not bring back what the person who typed it deleted again', async () => {
    const { typist, changer } = await two('<p>one two</p><p>after</p>')
    changer.leave()
    const from = at(typist.editor, 'two', 'end')
    type(typist.editor, from, ' oops')
    await settle()
    typist.editor.commands.deleteRange({ from, to: from + 5 })
    await settle()
    changer.editor.chain().setTextSelection(1).setHeading({ level: 1 }).run()
    await changer.comeBack()
    for (const each of [typist, changer])
      expect(html(each.editor)).toBe('<h1>one two</h1><p>after</p>')
  })
})

it('knows every block and every inline thing of the editor', () => {
  const { nodes, topNodeType } = makeEditor().schema
  const all = Object.values(nodes).filter((type) => !type.isText)
  const names = (types: typeof all) => types.map((type) => type.name).sort()
  expect([...BLOCKS].sort()).toEqual(
    names(all.filter((type) => topNodeType.contentMatch.matchType(type))),
  )
  expect([...INLINE].sort()).toEqual(names(all.filter((type) => type.isInline)))
  expect([...TEXT_BLOCKS].sort()).toEqual(names(all.filter((type) => type.isTextblock)))
})

it('throws deleted blocks away once the server has the deletion, and not before', async () => {
  const hub = new FakeSyncHub()
  const one = await person(hub)
  one.editor.commands.setContent('<p>one two</p><p>after</p>')
  await settle()
  const stored = () => new TextDecoder().decode(Y.encodeStateAsUpdate(one.handle.doc))

  // By somebody else, as the editor's undo keeps what it may have to bring back.
  one.leave()
  one.handle.doc.getXmlFragment('default').delete(0, 1)
  expect(stored()).toContain('one two')
  await one.comeBack()
  expect(hub.doc(pageId).getXmlFragment('default').length).toBe(1)
  await vi.waitFor(() => expect(one.handle.unconfirmed).toBe(false), 4_000)
  expect(stored()).not.toContain('one two')
  expect(stored()).toContain('after')
})

it('applies what it can of an update that breaks off in what it deletes', () => {
  const doc = new Y.Doc()
  applyFirstParagraph(doc)
  const text = (doc.getXmlFragment('default').get(0) as Y.XmlElement).get(0) as Y.XmlText
  text.insert(0, 'mine')
  const other = new Y.Doc()
  Y.applyUpdate(other, Y.encodeStateAsUpdate(doc))
  const before = Y.encodeStateVector(other)
  other.getXmlFragment('default').delete(0, 1)
  const whole = Y.encodeStateAsUpdate(other, before)
  const broken = whole.slice(0, -1)
  const apply = () => {
    try {
      Y.applyUpdate(doc, broken, 'remote')
    } catch {
      // As the sync client does: what does not parse is skipped.
    }
  }
  expect(() => applyFromOthers(doc, broken, apply, 'remote', true)).not.toThrow()
})

describe('three people who change each other’s blocks at random', () => {
  /** A small seeded generator, so a failing run can be made again from its number. */
  function mulberry32(seed: number) {
    let a = seed
    return () => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296
    }
  }

  const block = (name: string, text: string) => {
    const made = new Y.XmlElement(name)
    const content = new Y.XmlText()
    content.insert(0, text)
    made.insert(0, [content])
    return made
  }
  const textOf = (doc: Y.Doc, index: number) =>
    (doc.getXmlFragment('default').get(index) as Y.XmlElement).get(0) as Y.XmlText
  const allText = (doc: Y.Doc) =>
    doc
      .getXmlFragment('default')
      .toArray()
      .map((_, i) => textOf(doc, i).toString())
      .join('\n')

  it.each(Array.from({ length: 40 }, (_, i) => i + 1))(
    'lose nothing that nobody deleted (seed %i)',
    async (seed) => {
      const random = mulberry32(seed)
      const pick = (n: number) => Math.floor(random() * n)
      const hub = new FakeSyncHub()
      hub.mode = seed % 2 ? 'diff' : 'log'
      const group = Array.from({ length: 3 }, () => {
        const lost: Uint8Array[] = []
        const one = {
          online: true,
          socket: null as FakeSocket | null,
          lost,
          client: null as never as SyncClient,
          doc: null as never as Y.Doc,
        }
        one.client = new SyncClient({
          url: 'ws://x',
          createSocket: () => (one.socket = hub.createSocket() as FakeSocket),
          beforeConnect: async () => (one.online ? 'allow' : 'retry'),
          onEditsLost: (_, before) => lost.push(before),
        })
        one.doc = one.client.subscribe(pageId, { init: applyFirstParagraph }).doc
        return one
      })
      const leave = (one: (typeof group)[number]) => {
        one.online = false
        one.socket!.serverClose(1006)
      }
      const comeBack = async (one: (typeof group)[number]) => {
        one.online = true
        ;(one.client as unknown as { reconnectNow(): void }).reconnectNow()
        await settle()
        await settle()
      }
      await settle()
      const first = group[0]!.doc
      first.getXmlFragment('default').insert(1, [block('paragraph', 'ab'), block('heading', 'cd')])
      await settle()

      const typed: string[] = []
      const deleted = new Set<string>()
      for (let step = 0; step < 60; step++) {
        const one = group[pick(3)]!
        const { doc } = one
        const page = doc.getXmlFragment('default')
        const index = pick(page.length)
        const action = pick(20)
        if (action < 9) {
          // Every character is another one, so each can be looked for.
          const character = String.fromCharCode(0x4e00 + typed.length)
          typed.push(character)
          const text = textOf(doc, index)
          text.insert(pick(text.length + 1), character)
        } else if (action < 13) {
          doc.transact(() => {
            const text = textOf(doc, index).toString()
            const name = (page.get(index) as Y.XmlElement).nodeName
            page.delete(index, 1)
            page.insert(index, [block(name === 'heading' ? 'paragraph' : 'heading', text)])
          })
        } else if (action < 14 && index > 0) {
          doc.transact(() => {
            const text = textOf(doc, index).toString()
            page.delete(index, 1)
            textOf(doc, index - 1).insert(textOf(doc, index - 1).length, text)
          })
        } else if (action < 15 && page.length > 2) {
          for (const character of textOf(doc, index).toString()) deleted.add(character)
          page.delete(index, 1)
        } else if (action < 17) {
          await settle()
          if (one.online) leave(one)
          else await comeBack(one)
        } else {
          await settle()
        }
      }
      await settle()
      for (const one of group) if (!one.online) await comeBack(one)
      await settle()

      const server = hub.doc(pageId)
      for (const { doc } of group) expect(allText(doc)).toBe(allText(server))
      const copies = group.flatMap(({ lost }) =>
        lost.map((before) => {
          const copy = new Y.Doc()
          Y.applyUpdate(copy, before)
          return allText(copy)
        }),
      )
      const kept = [allText(server), ...copies].join('\n')
      expect(typed.filter((c) => !deleted.has(c) && !kept.includes(c))).toEqual([])
      for (const { client } of group) client.destroy()
    },
  )
})
