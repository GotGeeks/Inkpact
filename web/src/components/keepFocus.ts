import type { Directive } from 'vue'

/**
 * A button that is off while it works loses the focus, and the next Tab starts at the top of the app. This gives it back once
 * the button is on again, unless the focus went somewhere else meanwhile: to an error, to a next step, or by the person.
 */
const waiting = new WeakSet<HTMLButtonElement | HTMLInputElement>()
const hadFocus = new WeakSet<HTMLButtonElement | HTMLInputElement>()

export const vKeepFocus: Directive<HTMLButtonElement | HTMLInputElement> = {
  beforeUpdate(control) {
    // Asked before it is turned off: the browser takes the focus away soon after.
    if (document.activeElement === control) hadFocus.add(control)
    else hadFocus.delete(control)
  },
  updated(control) {
    if (control.disabled) {
      if (hadFocus.has(control)) waiting.add(control)
    } else if (waiting.delete(control)) {
      const active = document.activeElement
      if (!active || active === document.body) control.focus()
    }
  },
}
