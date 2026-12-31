import type { Editor } from '@tiptap/core'
import { Fragment, Slice } from '@tiptap/pm/model'
import { NodeSelection } from '@tiptap/pm/state'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { destroyEditors, makeEditor } from '../testing/editor'
import { ADOPT_CHUNK, attachmentIdsIn } from './attachmentAdopt'
import { addFiles } from './attachmentUpload'

afterEach(() => {
  destroyEditors()
  vi.restoreAllMocks()
})

const THEIRS = '01a17c5f-59ca-7a6b-ab64-550260ea03b6'
const MINE = '01a17c5f-59ca-7a6b-ab64-550260ea03c1'
const OTHER = '01a17c5f-59ca-7a6b-ab64-550260ea03b7'
const OTHER_MINE = '01a17c5f-59ca-7a6b-ab64-550260ea03c2'

const imageHtml = (id: string) => `<img data-attachment-id="${id}" alt="">`
const fileHtml = (id: string) =>
  `<p><a data-attachment-id="${id}" data-file-name="manual.pdf" data-size="20">manual.pdf</a></p>`

type Adopt = (ids: string[]) => Promise<Record<string, string>>

function setUp(adopt: Adopt = async () => ({}), noRoom: string[] = []) {
  const spy = vi.fn(adopt)
  const onNoRoom = vi.fn()
  const editor = makeEditor({
    adopt: { adopt: async (ids) => ({ ids: await spy(ids), noRoom }), onNoRoom },
  })
  editor.commands.focus('end')
  return { editor, adopt: spy, onNoRoom }
}

/** Every file in the page, in order, as [type, id]. */
const files = (editor: Editor) => {
  const found: [string, string][] = []
  editor.state.doc.descendants((node) => {
    if (node.type.name === 'image' || node.type.name === 'attachment')
      found.push([node.type.name, node.attrs.attachmentId as string])
  })
  return found
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0))

describe('a paste of a file from another page', () => {
  it('asks for an id of the page for it, and names that one in the page', async () => {
    const { editor, adopt } = setUp(async () => ({ [THEIRS]: MINE }))

    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()

    expect(adopt).toHaveBeenCalledExactlyOnceWith([THEIRS])
    expect(files(editor)).toEqual([['image', MINE]])
  })

  it('does the same for a file in the text, and for several files at once', async () => {
    const { editor, adopt } = setUp(async () => ({ [THEIRS]: MINE, [OTHER]: OTHER_MINE }))

    editor.view.pasteHTML(`${imageHtml(THEIRS)}${fileHtml(OTHER)}`)
    await settle()

    expect(adopt).toHaveBeenCalledExactlyOnceWith([THEIRS, OTHER])
    expect(files(editor)).toEqual([
      ['image', MINE],
      ['attachment', OTHER_MINE],
    ])
  })

  it('is one step for the person: undo takes the picture away, not just its new id', async () => {
    const { editor } = setUp(async () => ({ [THEIRS]: MINE }))

    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()
    editor.commands.undo()

    expect(files(editor)).toEqual([])
  })

  it('leaves an id the server leaves out, and the others change', async () => {
    const { editor } = setUp(async () => ({ [OTHER]: OTHER_MINE }))

    editor.view.pasteHTML(`${imageHtml(THEIRS)}${imageHtml(OTHER)}`)
    await settle()

    expect(files(editor)).toEqual([
      ['image', THEIRS],
      ['image', OTHER_MINE],
    ])
  })

  it('tells the person once that a pasted file does not fit, and keeps its id', async () => {
    const { editor, onNoRoom } = setUp(async () => ({ [OTHER]: OTHER_MINE }), [THEIRS])

    editor.view.pasteHTML(`${imageHtml(THEIRS)}${imageHtml(OTHER)}`)
    await settle()

    expect(onNoRoom).toHaveBeenCalledOnce()
    expect(files(editor)).toEqual([
      ['image', THEIRS],
      ['image', OTHER_MINE],
    ])
    // The same when the page is opened later is no news.
    await editor.storage.attachmentAdopt.adoptAll()
    expect(onNoRoom).toHaveBeenCalledOnce()
  })

  it('leaves the ids as they are when the server cannot be asked', async () => {
    const { editor, adopt } = setUp(() => Promise.reject(new Error('offline')))

    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()

    expect(adopt).toHaveBeenCalledOnce()
    expect(files(editor)).toEqual([['image', THEIRS]])
  })

  it('asks in lower case, whatever case the id came in, and still finds the node', async () => {
    const { editor, adopt } = setUp(async () => ({ [THEIRS]: MINE }))

    editor.view.pasteHTML(imageHtml(THEIRS.toUpperCase()))
    await settle()

    expect(adopt).toHaveBeenCalledExactlyOnceWith([THEIRS])
    expect(files(editor)).toEqual([['image', MINE]])
  })

  it('does not change a page that stopped being editable while the answer was on its way', async () => {
    let answer!: (value: Record<string, string>) => void
    const { editor } = setUp(() => new Promise((resolve) => (answer = resolve)))

    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()
    editor.setEditable(false, false)
    answer({ [THEIRS]: MINE })
    await settle()

    expect(files(editor)).toEqual([['image', THEIRS]])
  })

  it('does not ask for a file that is on the page already, and not twice for one the server said is', async () => {
    const { editor, adopt } = setUp(async (ids) => Object.fromEntries(ids.map((id) => [id, id])))

    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()
    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()

    expect(adopt).toHaveBeenCalledOnce()
  })

  it('asks again when the same file is pasted a second time, and finds the copy that is there', async () => {
    const { editor, adopt } = setUp(async () => ({ [THEIRS]: MINE }))

    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()
    editor.view.pasteHTML(imageHtml(THEIRS))
    await settle()

    expect(adopt).toHaveBeenCalledTimes(2)
    expect(files(editor).length).toBeGreaterThan(0)
    expect(files(editor).every(([, id]) => id === MINE)).toBe(true)
  })

  it('does not ask for what was just uploaded to the page', async () => {
    const { editor, adopt } = setUp()
    const uploaded = {
      id: MINE,
      fileName: 'cat.png',
      contentType: 'image/png',
      size: 1,
      inline: true,
    }

    await addFiles(
      editor,
      { upload: async () => uploaded, onError: () => {}, onBusyChange: () => {} },
      [new File(['x'], 'cat.png')],
      editor.state.selection.from,
    )
    editor.view.pasteHTML(imageHtml(MINE))
    await settle()

    expect(adopt).not.toHaveBeenCalled()
  })

  it('does not ask about a paste of text', async () => {
    const { editor, adopt } = setUp()

    editor.view.pasteHTML('<p>just words</p>')
    await settle()

    expect(adopt).not.toHaveBeenCalled()
  })

  it('does not ask about an id that is not an id', async () => {
    const { editor, adopt } = setUp()

    editor.view.pasteHTML(imageHtml('../../etc/passwd'))
    await settle()

    expect(adopt).not.toHaveBeenCalled()
  })
})

describe('a drop of a file from another page', () => {
  /** What a drop does: the handlers are asked about the slice, then it goes into the page. */
  function drop(editor: Editor, id: string, moved: boolean | NodeSelection) {
    const { view, schema } = editor
    const slice = new Slice(Fragment.from(schema.nodes.image!.create({ attachmentId: id })), 0, 0)
    const event = new Event('drop') as DragEvent
    view.someProp('handleDrop', (handler) => handler(view, event, slice, moved))
    view.dispatch(view.state.tr.replaceSelection(slice))
  }

  it('is adopted like a paste', async () => {
    const { editor, adopt } = setUp(async () => ({ [THEIRS]: MINE }))

    drop(editor, THEIRS, false)
    await settle()

    expect(adopt).toHaveBeenCalledExactlyOnceWith([THEIRS])
    expect(files(editor)).toEqual([['image', MINE]])
  })

  it('is not asked about when the file was moved within the page', async () => {
    const { editor, adopt } = setUp()

    drop(editor, THEIRS, true)
    drop(editor, THEIRS, NodeSelection.create(editor.state.doc, 0))
    await settle()

    expect(adopt).not.toHaveBeenCalled()
  })

  it('does not ask about a change that is not a paste or a drop, such as one from another client', async () => {
    const { editor, adopt } = setUp()
    const { view, schema } = editor

    view.dispatch(
      view.state.tr.replaceSelectionWith(schema.nodes.image!.create({ attachmentId: THEIRS })),
    )
    await settle()

    expect(adopt).not.toHaveBeenCalled()
  })
})

describe('the files of a page when it is opened', () => {
  it('asks once for every file in it, and makes the ones that came from elsewhere its own', async () => {
    const { editor, adopt } = setUp(async () => ({ [THEIRS]: MINE, [OTHER]: OTHER }))
    editor.commands.insertContent([
      { type: 'image', attrs: { attachmentId: THEIRS, alt: '' } },
      { type: 'image', attrs: { attachmentId: OTHER, alt: '' } },
      { type: 'image', attrs: { attachmentId: THEIRS, alt: '' } },
    ])
    adopt.mockClear()

    await editor.storage.attachmentAdopt.adoptAll()

    expect(adopt).toHaveBeenCalledExactlyOnceWith([THEIRS, OTHER])
    expect(files(editor).map(([, id]) => id)).toEqual([MINE, OTHER, MINE])
  })

  it('says whether the server could be asked, so that a failure can be tried again', async () => {
    let fail = true
    const { editor } = setUp(async () =>
      fail ? Promise.reject(new Error('503')) : { [THEIRS]: MINE },
    )
    editor.commands.insertContent([{ type: 'image', attrs: { attachmentId: THEIRS, alt: '' } }])

    expect(await editor.storage.attachmentAdopt.adoptAll()).toBe(false)
    expect(files(editor)).toEqual([['image', THEIRS]])
    fail = false
    expect(await editor.storage.attachmentAdopt.adoptAll()).toBe(true)
    expect(files(editor)).toEqual([['image', MINE]])
  })

  it('asks for nothing in a page without files', async () => {
    const { editor, adopt } = setUp()

    await editor.storage.attachmentAdopt.adoptAll()

    expect(adopt).not.toHaveBeenCalled()
  })

  it('asks for at most 200 ids at a time', async () => {
    const { editor, adopt } = setUp(async () => ({}))
    const ids = Array.from(
      { length: ADOPT_CHUNK + 1 },
      (_, i) => `01a17c5f-59ca-7a6b-ab64-${String(i).padStart(12, '0')}`,
    )
    editor.commands.insertContent(
      ids.map((id) => ({ type: 'image', attrs: { attachmentId: id, alt: '' } })),
    )

    await editor.storage.attachmentAdopt.adoptAll()

    expect(adopt.mock.calls.map(([asked]) => asked.length)).toEqual([ADOPT_CHUNK, 1])
  })

  it("does not ask again for ids that are the page's own now", async () => {
    const { editor, adopt } = setUp(async () => ({ [THEIRS]: MINE }))
    editor.commands.insertContent([{ type: 'image', attrs: { attachmentId: THEIRS, alt: '' } }])

    await editor.storage.attachmentAdopt.adoptAll()
    await editor.storage.attachmentAdopt.adoptAll()

    expect(adopt).toHaveBeenCalledOnce()
  })
})

describe('attachmentIdsIn', () => {
  it('lists each id once, in lower case, for images and files', async () => {
    const { editor } = setUp()
    editor.commands.insertContent([
      { type: 'image', attrs: { attachmentId: THEIRS.toUpperCase(), alt: '' } },
      { type: 'image', attrs: { attachmentId: THEIRS, alt: '' } },
      { type: 'image', attrs: { attachmentId: 'nope', alt: '' } },
    ])

    expect(attachmentIdsIn(editor.state.doc)).toEqual([THEIRS])
  })
})
