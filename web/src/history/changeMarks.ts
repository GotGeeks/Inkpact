import { Extension } from '@tiptap/core'
import type { Node as ProseMirrorNode } from '@tiptap/pm/model'
import { Plugin, PluginKey } from '@tiptap/pm/state'
import { Decoration, DecorationSet } from '@tiptap/pm/view'
import type { Change } from './compareVersions'

/** What a change that has no words of its own is called: a picture that came, a to-do that was ticked. */
export type ChangeLabel = 'added' | 'removed' | 'formatting' | 'ticked' | 'unticked' | 'changed'

export interface ChangeMarksOptions {
  /** The changes in the document the editor is made with. */
  changes: readonly Change[]
  label: (name: ChangeLabel) => string
}

/**
 * Underlined or struck through, on a tint: the colour is never the only sign. The text keeps its own colour, which is
 * readable on the tint in both themes.
 */
const WORDS = {
  added: 'bg-surface-container-high underline decoration-sync-active decoration-2',
  removed: 'bg-surface-container-high line-through decoration-error decoration-2',
} as const
const BLOCK = {
  added: 'border-s-2 border-sync-active ps-space-sm',
  removed: 'border-s-2 border-error ps-space-sm',
} as const
// Its own box, so that neither the line of removed words nor that of a ticked to-do runs through it.
const LABEL =
  'me-space-xs inline-block rounded-sm bg-surface-container-highest px-space-xs align-middle text-label-xs text-on-surface no-underline'

function labelAt(pos: number, name: ChangeLabel, label: ChangeMarksOptions['label']): Decoration {
  return Decoration.widget(
    pos,
    () => {
      const element = document.createElement('span')
      element.className = LABEL
      element.dataset.changeLabel = name
      element.textContent = label(name)
      return element
    },
    { side: -1, key: `change-${name}-${pos}` },
  )
}

/** Where the first text block in a block starts: a label belongs there, as a list itself may only hold items. */
function firstText(doc: ProseMirrorNode, from: number, to: number): number {
  let found = -1
  doc.nodesBetween(from, to, (node, pos) => {
    if (found >= 0) return false
    if (pos >= from && node.isTextblock) found = pos + 1
    return found < 0
  })
  return found >= 0 ? found : from
}

function attributesLabel(node: ProseMirrorNode): ChangeLabel {
  if (node.type.name !== 'taskItem') return 'changed'
  return node.attrs.checked ? 'ticked' : 'unticked'
}

function decorationsOf(
  doc: ProseMirrorNode,
  { changes, label }: ChangeMarksOptions,
): DecorationSet {
  const found: Decoration[] = []
  for (const change of changes) {
    const { kind, from, to } = change
    if (kind === 'formatting') {
      found.push(labelAt(firstText(doc, from, to), 'formatting', label))
      continue
    }
    if (kind === 'attributes') {
      found.push(labelAt(firstText(doc, from, to), attributesLabel(doc.nodeAt(from)!), label))
      continue
    }

    const words = { nodeName: kind === 'added' ? 'ins' : 'del', class: WORDS[kind] }
    // The line of `ins` and `del` does not run through the box of a file in the text.
    doc.nodesBetween(from, to, (node, pos) => {
      if (node.isInline && node.isAtom && !node.isText && node.type.name !== 'hardBreak')
        found.push(labelAt(pos, kind, label))
    })
    if (!change.block) {
      found.push(Decoration.inline(from, to, words))
      continue
    }
    const block = doc.nodeAt(from)!
    found.push(Decoration.node(from, to, { class: BLOCK[kind], 'data-change': kind }))
    // A picture, a line or a table does not show by its words that it came or went.
    if (block.isLeaf || block.type.spec.tableRole) found.push(labelAt(from, kind, label))
    doc.nodesBetween(from, to, (node, pos) => {
      if (!node.isTextblock) return true
      if (node.content.size > 0)
        found.push(Decoration.inline(pos + 1, pos + 1 + node.content.size, words))
      return false
    })
  }
  return DecorationSet.create(doc, found)
}

/** Marks what changed in a version, over a document that `compareVersions` made. The document itself holds no marks. */
export const ChangeMarks = Extension.create<ChangeMarksOptions>({
  name: 'changeMarks',

  addOptions() {
    return { changes: [], label: (name) => name }
  },

  addProseMirrorPlugins() {
    const { options } = this
    const key = new PluginKey<DecorationSet>('changeMarks')
    return [
      new Plugin<DecorationSet>({
        key,
        state: {
          init: (_config, state) => decorationsOf(state.doc, options),
          apply: (transaction, set) => set.map(transaction.mapping, transaction.doc),
        },
        props: { decorations: (state) => key.getState(state) },
      }),
    ]
  },
})
