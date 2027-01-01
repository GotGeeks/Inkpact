import type { Editor } from '@tiptap/core'

/**
 * The bars that belong to the text: of a link, of a table, and the phone's. In a table Tab goes to the next cell, so from the
 * text they are reached with Alt+F10, as in other editors (run 2.10c, decision 13). In a bar the arrow keys go from button to
 * button, and Escape goes back to the text.
 */
export const isToolbarKey = (event: KeyboardEvent) =>
  event.key === 'F10' && event.altKey && !event.ctrlKey && !event.metaKey && !event.shiftKey

/** To the first of the bars that are on the screen. False when there is none. */
export function focusToolbar(editorView: HTMLElement): boolean {
  const button = editorView.querySelector<HTMLElement>(
    '[role="toolbar"][data-editor-chrome] button:not([tabindex="-1"])',
  )
  button?.focus()
  return button !== null
}

export function onToolbarKeydown(event: KeyboardEvent, editor: Editor) {
  if (event.altKey || event.ctrlKey || event.metaKey) return
  const bar = event.currentTarget as HTMLElement
  const buttons = [...bar.querySelectorAll<HTMLElement>('button')]
  const at = buttons.indexOf(event.target as HTMLElement)
  const to: Partial<Record<string, number>> = {
    ArrowRight: (at + 1) % buttons.length,
    ArrowLeft: (at - 1 + buttons.length) % buttons.length,
    Home: 0,
    End: buttons.length - 1,
  }
  if (event.key === 'Escape') {
    // Only this: a dialog or a menu that the text is in stays open.
    event.stopPropagation()
    editor.view.focus()
  } else if (to[event.key] !== undefined) buttons[to[event.key]!]?.focus()
  else return
  event.preventDefault()
}
