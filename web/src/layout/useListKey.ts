import { nextTick, watch, type Ref } from 'vue'
import { useRoute } from 'vue-router'
import { focusText, isText } from '../editor/textFocusRegistry'
import { useCurrentPageStore } from '../stores/currentPage'

/** What the list of pages lets the app do with its focus (SidebarTree). */
export interface PageList {
  hasFocus: () => boolean
  /** To the row of the open page. False when there is nothing in the list to go to. */
  focusOpenPage: () => boolean
}

/** F6, as in Office and Slack: a letter with Ctrl and Alt types a character on a keyboard with AltGr. */
export const isListKey = (event: KeyboardEvent) =>
  event.key === 'F6' && !event.ctrlKey && !event.altKey && !event.metaKey

/**
 * The key that goes to the list of pages and back to where the person was, from anywhere (run 2.10c, decision 13). On a
 * narrow screen, or a page that is zoomed in, the list is in the menu: the key opens and closes it.
 */
export function useListKey(options: {
  main: Readonly<Ref<HTMLElement | null>>
  list: () => PageList | null | undefined
  wide: Readonly<Ref<boolean>>
  menuOpen: Ref<boolean>
}) {
  const { main, list, wide, menuOpen } = options
  const route = useRoute()

  /** What had the focus last beside the list, and on which page. Also when a click took it to the list. */
  let place: { element: HTMLElement; path: string } | null = null
  function onMainFocus(event: FocusEvent) {
    const element = event.target
    if (element instanceof HTMLElement && element !== main.value)
      place = { element, path: route.fullPath }
  }

  /** To where the person was; when that is gone, to the caret in the page that is open, or else to the page itself. */
  function goBack() {
    const element = place?.path === route.fullPath ? place.element : null
    if (element?.isConnected && !isText(element)) {
      element.focus()
      if (document.activeElement === element) return
    }
    if (!focusText()) main.value?.focus({ preventScroll: true })
  }

  /** The menu was opened with the key, so closing it goes back, and not to the button that opens it. */
  let menuByKey = false

  function press() {
    if (wide.value) {
      const pages = list()
      if (pages?.hasFocus()) goBack()
      else pages?.focusOpenPage()
      return
    }
    if (!menuOpen.value) menuByKey = true
    menuOpen.value = !menuOpen.value
  }

  /** The focus starts on the menu itself, which says what it is, and not on its first button, which would show a ring. */
  function onMenuOpened(event: Event) {
    event.preventDefault()
    if (menuByKey && list()?.focusOpenPage()) return
    ;(event.target as HTMLElement).focus()
  }

  function onMenuClosed(event: Event) {
    if (!menuByKey) return
    menuByKey = false
    event.preventDefault()
    goBack()
  }

  // A link opened with Enter goes away with the view it is in. The next Tab starts at the page that came, and not at the top
  // of the app. The text of another page comes later than its address. When the app starts nothing had the focus: the first
  // Tab is the skip link's.
  const current = useCurrentPageStore()
  watch(
    [() => route.fullPath, () => current.id],
    async () => {
      await nextTick()
      const active = document.activeElement
      if (place && !place.element.isConnected && (!active || active === document.body))
        main.value?.focus({ preventScroll: true })
    },
    { flush: 'post' },
  )

  return { press, goBack, onMainFocus, onMenuOpened, onMenuClosed }
}
