import { Extension, type Editor } from '@tiptap/core'
import type { Node as ProseMirrorNode } from '@tiptap/pm/model'
import { Plugin } from '@tiptap/pm/state'
import { isAttachmentId } from './attachmentNodes'

/** How many ids the server takes in one request. */
export const ADOPT_CHUNK = 200

export interface AttachmentAdoptOptions {
  /** Asks the server for the id to use on this page for each of these; an id it leaves out cannot be used. */
  adopt: (ids: string[]) => Promise<Record<string, string>>
}

/** What the extension keeps: the ids that are known to belong to this page, so that nothing asks about them twice. */
export interface AttachmentAdoptStorage {
  known: Set<string>
  /** Adopts the files of the whole page (when it is opened). */
  adoptAll: () => Promise<boolean>
}

declare module '@tiptap/core' {
  interface Storage {
    attachmentAdopt: AttachmentAdoptStorage
  }
}

const NODES = new Set(['image', 'attachment'])

/** The ids of the files in the content, lower-case, each once, in the order they come. */
export function attachmentIdsIn(content: {
  descendants: ProseMirrorNode['descendants']
}): string[] {
  const ids = new Set<string>()
  content.descendants((node) => {
    if (NODES.has(node.type.name) && isAttachmentId(node.attrs.attachmentId)) {
      ids.add(node.attrs.attachmentId.toLowerCase())
    }
  })
  return [...ids]
}

/**
 * Gives every file in the page an id that belongs to the page (run 2.3): a file pasted or dropped from another page keeps
 * that page's id, which shows only to people who can read that page and breaks when it is deleted for good. The server
 * makes a row of its own for the file on this page; the nodes then name that row, in one step that is not added to the
 * undo history. Anything that goes wrong (offline, an error) leaves the ids as they are, and the answer is false: the caller
 * may try again, and an editor's next opening of the page does.
 */
export async function adoptAttachments(
  editor: Editor,
  options: AttachmentAdoptOptions,
  storage: AttachmentAdoptStorage,
  ids: string[],
): Promise<boolean> {
  const wanted = [...new Set(ids.map((id) => id.toLowerCase()))].filter(
    (id) => !storage.known.has(id),
  )
  if (wanted.length === 0) return true
  const answer: Record<string, string> = {}
  let asked = true
  try {
    for (let from = 0; from < wanted.length; from += ADOPT_CHUNK) {
      Object.assign(answer, await options.adopt(wanted.slice(from, from + ADOPT_CHUNK)))
    }
  } catch {
    // Kept as they are; nothing to tell the person, who sees the file as before.
    asked = false
  }
  for (const [from, to] of Object.entries(answer)) {
    // What the server answers is the page's own; an id that was answered with another one is not, and is asked about again
    // when it comes in again (a second paste of the same picture), which finds the copy that is there.
    storage.known.add(to.toLowerCase())
    if (from.toLowerCase() === to.toLowerCase()) storage.known.add(from.toLowerCase())
  }
  // The page may have been closed or made read-only while the answer was on its way.
  if (editor.isDestroyed || !editor.isEditable) return asked
  const { tr, doc } = editor.state
  doc.descendants((node, pos) => {
    if (!NODES.has(node.type.name) || !isAttachmentId(node.attrs.attachmentId)) return
    const to = answer[node.attrs.attachmentId.toLowerCase()]
    if (to && to.toLowerCase() !== node.attrs.attachmentId.toLowerCase()) {
      tr.setNodeMarkup(pos, undefined, { ...node.attrs, attachmentId: to })
    }
  })
  if (tr.docChanged) editor.view.dispatch(tr.setMeta('addToHistory', false))
  return asked
}

/**
 * Asks the server for a row of the page's own for the files that a paste or a drop brings from another page, and when the
 * page is opened by someone who can edit it, for every file in it (`storage.adoptAll`). Only the page's editor has it.
 */
export const AttachmentAdopt = Extension.create<AttachmentAdoptOptions, AttachmentAdoptStorage>({
  name: 'attachmentAdopt',

  addOptions() {
    return { adopt: () => Promise.resolve({}) }
  },

  addStorage() {
    return { known: new Set<string>(), adoptAll: () => Promise.resolve(true) }
  },

  addProseMirrorPlugins() {
    const editor = this.editor
    const options = this.options
    const storage = this.storage
    // Here and not in `onCreate`, which TipTap runs a moment after the editor exists: the page asks as soon as it can.
    storage.adoptAll = () =>
      adoptAttachments(editor, options, storage, attachmentIdsIn(editor.state.doc))
    return [
      new Plugin({
        props: {
          // The handlers only look: they return false, and the paste or the drop is made as it would be. What was pasted is
          // asked about once it is in the page (the microtask), and only from a real event, never from a trial of a change.
          handlePaste(_view, _event, slice) {
            const ids = attachmentIdsIn(slice.content)
            if (ids.length > 0)
              queueMicrotask(() => void adoptAttachments(editor, options, storage, ids))
            return false
          },
          handleDrop(_view, _event, slice, moved) {
            // A file moved within this page is the page's own already.
            const ids = moved ? [] : attachmentIdsIn(slice.content)
            if (ids.length > 0)
              queueMicrotask(() => void adoptAttachments(editor, options, storage, ids))
            return false
          },
        },
      }),
    ]
  },
})
