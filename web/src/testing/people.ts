import type { Editor } from '@tiptap/core'
import * as Y from 'yjs'
import { applyFirstParagraph } from '../editor/firstParagraph'
import { SyncClient, type PageHandle } from '../sync/syncClient'
import { destroyEditors, makeEditor, pressKey, typeText } from './editor'
import { FakeSyncHub, type FakeSocket } from './fakeSyncHub'

/** People with one page open, each with a real editor on the real sync client, and what they do to each other's blocks. */

export const pageId = '0a1b2c3d-0000-4000-8000-000000000001'

/** Lets everything that is on its way arrive. */
export const settle = () => new Promise((resolve) => setTimeout(resolve, 0))

export interface Person {
  client: SyncClient
  handle: PageHandle
  editor: Editor
  lost: Uint8Array[]
  leave(): void
  comeBack(): Promise<void>
}

const people: Person[] = []

/** For after each test: closes every editor and every connection. */
export function everybodyLeaves() {
  destroyEditors()
  for (const person of people.splice(0)) person.client.destroy()
}

/** Someone with the page open in a real editor, on the real sync client. */
export async function person(hub: FakeSyncHub, doc?: Y.Doc): Promise<Person> {
  const lost: Uint8Array[] = []
  let online = true
  let socket: FakeSocket | null = null
  const client = new SyncClient({
    url: 'ws://x',
    createSocket: () => (socket = hub.createSocket() as FakeSocket),
    beforeConnect: async () => (online ? 'allow' : 'retry'),
    onEditsLost: (_, before) => lost.push(before),
  })
  const handle = client.subscribe(
    pageId,
    doc ? { doc, unconfirmed: true } : { init: applyFirstParagraph },
  )
  await settle()
  const made: Person = {
    client,
    handle,
    editor: makeEditor({ doc: handle.doc }),
    lost,
    leave() {
      online = false
      socket!.serverClose(1006)
    },
    async comeBack() {
      online = true
      ;(client as unknown as { reconnectNow(): void }).reconnectNow()
      await settle()
      await settle()
    },
  }
  people.push(made)
  return made
}

export const lines = (editor: Editor) => editor.getText({ blockSeparator: '\n' }).split('\n')
export const html = (editor: Editor) =>
  editor
    .getHTML()
    .replace(/<(\w+) [^>]*>/g, '<$1>')
    .replace(/<p><\/p>$/, '')

/** The position just before (or after) a piece of text. */
export function at(editor: Editor, text: string, side: 'start' | 'end' = 'start'): number {
  let found = -1
  editor.state.doc.descendants((node, pos) => {
    const index = node.isText ? node.text!.indexOf(text) : -1
    if (index >= 0) found = pos + index + (side === 'end' ? text.length : 0)
  })
  if (found < 0) throw new Error(`"${text}" is not in the page`)
  return found
}

export function type(editor: Editor, where: number, text: string) {
  editor.commands.setTextSelection(where)
  typeText(editor, text)
}

/** What somebody does to a block while another types in it, and what the page must be then. */
export const changes: {
  name: string
  page: string
  change: (editor: Editor) => void
  result: string
}[] = [
  {
    name: 'is made a heading',
    page: '<p>one two</p><p>after</p>',
    change: (e) => void e.chain().setTextSelection(at(e, 'one')).setHeading({ level: 1 }).run(),
    result: '<h1>one and more two</h1><p>after</p>',
  },
  {
    name: 'is made a list',
    page: '<p>one two</p><p>after</p>',
    change: (e) => void e.chain().setTextSelection(at(e, 'one')).toggleBulletList().run(),
    result: '<ul><li><p>one and more two</p></li></ul><p>after</p>',
  },
  {
    name: 'is made a heading by typing "# "',
    page: '<p>one two</p><p>after</p>',
    change: (e) => type(e, at(e, 'one'), '# '),
    result: '<h1>one and more two</h1><p>after</p>',
  },
  {
    name: 'is made a list by typing "- "',
    page: '<p>one two</p><p>after</p>',
    change: (e) => type(e, at(e, 'one'), '- '),
    result: '<ul><li><p>one and more two</p></li></ul><p>after</p>',
  },
  {
    name: 'is made a heading from the slash menu',
    page: '<p>one two</p><p>after</p>',
    change: (e) => {
      type(e, at(e, 'two', 'end'), ' /h2')
      const from = at(e, '/h2')
      e.chain()
        .deleteRange({ from, to: from + 3 })
        .setHeading({ level: 2 })
        .run()
    },
    result: '<h2>one and more two </h2><p>after</p>',
  },
  {
    name: 'is joined to the line above',
    page: '<p>zero</p><p>one two</p><p>after</p>',
    change: (e) => {
      e.commands.setTextSelection(at(e, 'one'))
      pressKey(e, 'Backspace')
    },
    result: '<p>zeroone and more two</p><p>after</p>',
  },
  {
    name: 'is indented in a list',
    page: '<ul><li><p>zero</p></li><li><p>one two</p></li></ul><p>after</p>',
    change: (e) => {
      e.commands.setTextSelection(at(e, 'one'))
      pressKey(e, 'Tab')
    },
    result: '<ul><li><p>zero</p><ul><li><p>one and more two</p></li></ul></li></ul><p>after</p>',
  },
  {
    name: 'is deleted',
    page: '<p>zero</p><p>one two</p><p>after</p>',
    change: (e) => {
      const start = at(e, 'one') - 1
      e.commands.deleteRange({ from: start, to: start + 9 })
    },
    // Only what the person who deleted it never saw.
    result: '<p>zero</p><p>and more </p><p>after</p>',
  },
]
