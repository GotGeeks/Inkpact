import { Extension, type Editor } from '@tiptap/core'
import type { Node as ProseMirrorNode } from '@tiptap/pm/model'
import { Plugin } from '@tiptap/pm/state'
import { ReplaceAroundStep, ReplaceStep } from '@tiptap/pm/transform'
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
  adoptAll: () => Promise<void>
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
 * undo history. Anything that goes wrong (offline, an error) leaves the ids as they are: the next time an editor opens the
 * page it is tried again.
 */
export async function adoptAttachments(
  editor: Editor,
  options: AttachmentAdoptOptions,
  storage: AttachmentAdoptStorage,
  ids: string[],
): Promise<void> {
  const wanted = [...new Set(ids.map((id) => id.toLowerCase()))].filter(
    (id) => !storage.known.has(id),
  )
  if (wanted.length === 0) return
  const answer: Record<string, string> = {}
  try {
    for (let from = 0; from < wanted.length; from += ADOPT_CHUNK) {
      Object.assign(answer, await options.adopt(wanted.slice(from, from + ADOPT_CHUNK)))
    }
  } catch {
    // Kept as they are; nothing to tell the person, who sees the file as before.
  }
  for (const [from, to] of Object.entries(answer)) {
    // What the server answers is the page's own, whichever it is: nothing is asked about it again.
    storage.known.add(from.toLowerCase())
    storage.known.add(to.toLowerCase())
  }
  // The page may have been closed or made read-only while the answer was on its way.
  if (editor.isDestroyed || !editor.isEditable) return
  const { tr, doc } = editor.state
  doc.descendants((node, pos) => {
    if (!NODES.has(node.type.name) || !isAttachmentId(node.attrs.attachmentId)) return
    const to = answer[node.attrs.attachmentId.toLowerCase()]
    if (to && to.toLowerCase() !== node.attrs.attachmentId.toLowerCase()) {
      tr.setNodeMarkup(pos, undefined, { ...node.attrs, attachmentId: to })
    }
  })
  if (tr.docChanged) editor.view.dispatch(tr.setMeta('addToHistory', false))
}

/** The ids of the files in what a paste or a drop put into the page. */
function insertedIds(
  transactions: readonly { steps: readonly unknown[]; getMeta: (key: string) => unknown }[],
): string[] {
  const ids: string[] = []
  for (const tr of transactions) {
    const from = tr.getMeta('uiEvent')
    if (from !== 'paste' && from !== 'drop') continue
    for (const step of tr.steps) {
      if (step instanceof ReplaceStep || step instanceof ReplaceAroundStep) {
        ids.push(...attachmentIdsIn(step.slice.content))
      }
    }
  }
  return ids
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
    return { known: new Set<string>(), adoptAll: () => Promise.resolve() }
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
        appendTransaction(transactions) {
          const ids = insertedIds(transactions)
          if (ids.length > 0)
            queueMicrotask(() => void adoptAttachments(editor, options, storage, ids))
          return null
        },
      }),
    ]
  },
})
