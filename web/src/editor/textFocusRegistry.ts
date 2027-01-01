/**
 * F6 goes from the text to the list of pages and back to where the caret was (run 2.10c, decision 13). Only the editor knows
 * where that is, so it registers here how to give the text the focus, and the app asks for it.
 *
 * Its own module, with no imports, for the same reason as linkShortcutRegistry: the app shell reads it, and the editor is
 * loaded only on a page.
 */
interface PageText {
  /** The element that has the focus while the person types; null until the text is on the screen. */
  element: () => HTMLElement | null
  /** Gives it the focus, with the caret or the selection where it was. */
  focus: () => void
}

let text: PageText | null = null

export function registerText(registered: PageText): () => void {
  text = registered
  return () => {
    if (text === registered) text = null
  }
}

/** Whether this is the text of the open page. */
export const isText = (element: Element): boolean => text?.element() === element

/** Goes to the caret in the text. False when no page is open, or when it takes no focus (it cannot be changed). */
export function focusText(): boolean {
  const element = text?.element()
  if (!element) return false
  text?.focus()
  return document.activeElement === element
}
