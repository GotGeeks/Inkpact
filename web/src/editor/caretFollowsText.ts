import { Extension } from '@tiptap/core'
import { Plugin, TextSelection } from '@tiptap/pm/state'
import {
  type ProsemirrorBinding,
  relativePositionToAbsolutePosition,
  ySyncPluginKey,
} from '@tiptap/y-tiptap'
import { changeBeingApplied } from '../sync/unseenText'

/**
 * Keeps the caret, and a selection, at the same characters when somebody else changes the block they are in. The binding
 * deletes that block and makes a new one (`unseenText.ts`). It keeps the caret as a place in the old one, and finds it again
 * only in a block of the same type: in any other case the caret went to the next block, and so did what was typed next. It
 * also guesses by the text of the blocks when that changed, which can put the caret next to where it was.
 */
export const CaretFollowsText = Extension.create({
  name: 'caretFollowsText',

  addProseMirrorPlugins() {
    return [
      new Plugin({
        appendTransaction(transactions, _before, state) {
          if (!transactions.some((each) => each.getMeta(ySyncPluginKey)?.isChangeOrigin))
            return null
          const binding: ProsemirrorBinding | undefined = ySyncPluginKey.getState(state)?.binding
          const change = binding && changeBeingApplied(binding.doc)
          if (!change) return null

          // Text that is put back comes right after the change: where the caret was before both is what counts.
          change.selection ??= binding.beforeTransactionSelection
          const old = change.selection as ProsemirrorBinding['beforeTransactionSelection']
          if (old?.type !== 'text') return null
          const now = (position: typeof old.anchor) => {
            const place = position && change.follow(position)
            return place
              ? relativePositionToAbsolutePosition(
                  binding.doc,
                  binding.type,
                  place,
                  binding.mapping,
                )
              : null
          }
          const [anchor, head] = [now(old.anchor), now(old.head)]
          if (anchor === null && head === null) return null
          const { doc, selection, tr } = state
          const next = TextSelection.between(
            doc.resolve(anchor ?? selection.anchor),
            doc.resolve(head ?? selection.head),
          )
          return next.eq(selection) ? null : tr.setSelection(next).setMeta('addToHistory', false)
        },
      }),
    ]
  },
})
