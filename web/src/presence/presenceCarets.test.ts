import type { Editor } from '@tiptap/core'
import { absolutePositionToRelativePosition, ySyncPluginKey } from '@tiptap/y-tiptap'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { Awareness, removeAwarenessStates } from 'y-protocols/awareness'
import * as Y from 'yjs'
import { applyFirstParagraph } from '../editor/firstParagraph'
import { destroyEditors, makeEditor, typeText } from '../testing/editor'
import { NAME_SHOWN_MS, type PresenceCaretsOptions } from './presenceCarets'

const MARIA = 7

let doc: Y.Doc
let awareness: Awareness
let editor: Editor

beforeEach(() => {
  vi.useFakeTimers()
  doc = new Y.Doc()
  applyFirstParagraph(doc)
  awareness = new Awareness(doc)
  awareness.setLocalState(null)
})
afterEach(() => {
  destroyEditors()
  awareness.destroy()
  vi.useRealTimers()
  vi.restoreAllMocks()
})

function open(look: PresenceCaretsOptions['look'] = () => ({ name: 'Maria', colour: 2 })) {
  editor = makeEditor({ doc, presence: { awareness, look } })
  typeText(editor, 'hello world')
}

/** A caret as another client sends it: Yjs relative positions, as JSON. */
function cursorAt(anchor: number, head = anchor) {
  const { type, binding } = ySyncPluginKey.getState(editor.state)!
  const at = (pos: number) =>
    JSON.parse(
      JSON.stringify(absolutePositionToRelativePosition(pos, type, binding!.mapping)),
    ) as unknown
  return { anchor: at(anchor), head: at(head) }
}

async function arrive(clientId: number, cursor: unknown) {
  const known = awareness.states.has(clientId)
  awareness.states.set(clientId, { who: { key: 'm', kind: 'person', name: 'Maria' }, cursor })
  awareness.meta.set(clientId, { clock: 1, lastUpdated: Date.now() })
  const ids = { added: [] as number[], updated: [] as number[], removed: [] as number[] }
  ids[known ? 'updated' : 'added'].push(clientId)
  awareness.emit('change', [ids, 'server'])
  await vi.advanceTimersByTimeAsync(1)
}

const caret = () => editor.view.dom.querySelector<HTMLElement>('[data-testid="presence-caret"]')
/** The text before the caret, in its paragraph. */
function textBefore(element: HTMLElement): string {
  let text = ''
  for (let node = element.previousSibling; node; node = node.previousSibling)
    text = (node.textContent ?? '') + text
  return text
}

describe('the carets of others', () => {
  it('are drawn where they are, with the name, in classes only', async () => {
    open()
    await arrive(MARIA, cursorAt(6))
    const element = caret()!
    expect(textBefore(element)).toBe('hello')
    expect(element.textContent!.replaceAll('\u2060', '')).toBe('Maria')
    expect(element.className).toContain('border-presence-cursor-2')
    expect(element.getAttribute('aria-hidden')).toBe('true')
    expect(editor.view.dom.querySelectorAll('[style]')).toHaveLength(0)
  })

  it('mark what is selected', async () => {
    open()
    await arrive(MARIA, cursorAt(1, 6))
    const marked = editor.view.dom.querySelector('.bg-presence-cursor-2\\/25')
    expect(marked?.textContent).toBe('hello')
    expect(editor.view.dom.querySelectorAll('[style]')).toHaveLength(0)
  })

  it('keep their place while this person types before them', async () => {
    open()
    await arrive(MARIA, cursorAt(6))
    editor.commands.setTextSelection(1)
    typeText(editor, 'oh, ')
    await vi.advanceTimersByTimeAsync(1)
    expect(textBefore(caret()!)).toBe('oh, hello')
  })

  it('stay when this person adds a block elsewhere without moving their own caret', async () => {
    open()
    await arrive(MARIA, cursorAt(1, 6))
    // As a finished upload does (attachmentUpload.ts).
    editor.commands.insertContentAt(
      editor.state.doc.content.size,
      { type: 'paragraph', content: [{ type: 'text', text: 'below' }] },
      { updateSelection: false },
    )
    await vi.advanceTimersByTimeAsync(1)
    expect(textBefore(caret()!)).toBe('hello')
    expect(editor.view.dom.querySelector('.bg-presence-cursor-2\\/25')?.textContent).toBe('hello')
  })

  it('are never part of the page', async () => {
    open()
    await arrive(MARIA, cursorAt(6))
    expect(editor.getText()).toBe('hello world')
    expect(editor.getHTML()).not.toContain('Maria')
  })

  it('go when the person does, and are not there for someone without a caret or left out', async () => {
    open((clientId) => (clientId === MARIA ? { name: 'Maria', colour: 1 } : null))
    await arrive(8, cursorAt(3))
    expect(caret()).toBeNull()
    await arrive(MARIA, undefined)
    expect(caret()).toBeNull()
    await arrive(MARIA, cursorAt(6))
    expect(caret()).not.toBeNull()
    removeAwarenessStates(awareness, [MARIA], 'server')
    await vi.advanceTimersByTimeAsync(1)
    expect(caret()).toBeNull()
  })

  it('show a name that looks like markup as text', async () => {
    open(() => ({ name: '<img src=x onerror=alert(1)>', colour: 1 }))
    await arrive(MARIA, cursorAt(6))
    expect(caret()!.querySelector('img')).toBeNull()
    expect(caret()!.textContent).toContain('<img src=x')
  })
})

describe('the name above a caret', () => {
  it('shows while the caret moves and for three seconds after', async () => {
    open()
    await arrive(MARIA, cursorAt(3))
    expect(caret()!.hasAttribute('data-moving')).toBe(true)
    await vi.advanceTimersByTimeAsync(NAME_SHOWN_MS - 500)
    await arrive(MARIA, cursorAt(4))
    await vi.advanceTimersByTimeAsync(NAME_SHOWN_MS - 500)
    expect(caret()!.hasAttribute('data-moving')).toBe(true)
    await vi.advanceTimersByTimeAsync(600)
    expect(caret()!.hasAttribute('data-moving')).toBe(false)
  })

  it('stays on its side of the caret when the caret is drawn again', async () => {
    open()
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (
      this: HTMLElement,
    ) {
      // Every caret is at the right edge of a page of 300 wide.
      return this.classList.contains('ProseMirror') ? new DOMRect(0, 0, 300, 100) : new DOMRect(290)
    })
    await arrive(MARIA, cursorAt(12))
    const first = caret()!
    expect(first.hasAttribute('data-flipped')).toBe(true)

    editor.commands.insertContentAt(0, { type: 'paragraph' }, { updateSelection: false })
    await vi.advanceTimersByTimeAsync(1)
    expect(caret()).not.toBe(first)
    expect(caret()!.hasAttribute('data-moving')).toBe(true)
    expect(caret()!.hasAttribute('data-flipped')).toBe(true)
  })

  it('does not come back by itself: not when the state is only renewed, nor when this person types', async () => {
    open()
    const cursor = cursorAt(6)
    await arrive(MARIA, cursor)
    await vi.advanceTimersByTimeAsync(NAME_SHOWN_MS)
    await arrive(MARIA, { ...cursor })
    editor.commands.setTextSelection(1)
    typeText(editor, 'x')
    await vi.advanceTimersByTimeAsync(1)
    expect(caret()!.hasAttribute('data-moving')).toBe(false)
  })
})

describe('this person’s own caret', () => {
  it('is sent while the editor has the focus and the person is announced, and withdrawn after', () => {
    open()
    vi.spyOn(editor.view, 'hasFocus').mockReturnValue(true)
    editor.commands.setTextSelection(3)
    // Not announced (a hidden tab): nothing is sent.
    expect(awareness.getLocalState()).toBeNull()

    awareness.setLocalState({})
    editor.commands.setTextSelection({ from: 1, to: 6 })
    expect(awareness.getLocalState()?.cursor).toMatchObject({
      anchor: expect.anything(),
      head: expect.anything(),
    })

    vi.spyOn(editor.view, 'hasFocus').mockReturnValue(false)
    editor.view.dom.dispatchEvent(new FocusEvent('focusout'))
    expect(awareness.getLocalState()?.cursor).toBeNull()
  })
})
