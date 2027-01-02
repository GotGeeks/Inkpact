import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { ApiError, api } from '../api'
import type { SearchHit, SearchResponse } from '../search/types'
import { filteredLines } from '../tree/treeModel'
import { useTreeStore } from './tree'

/** Fewer letters than this match nearly every text: the titles are filtered from the first letter, the texts from here on. */
export const MIN_SEARCH_LENGTH = 2

/** How long after the last key a search in the texts starts. */
export const SEARCH_DEBOUNCE_MS = 150

export type SearchState = 'idle' | 'loading' | 'done' | 'error'
/** What is looked for. Pages are looked for in the list of pages itself. */
export type SearchScope = 'pages' | 'tags' | 'commands'

/** Whether the person has the advanced part open, kept on this device. */
const storageKey = 'inkpact.search-advanced'
function readAdvanced(): boolean {
  try {
    return localStorage.getItem(storageKey) === '1'
  } catch {
    // Storage can be blocked: start without it.
    return false
  }
}

/**
 * The one search of the app: a field above the list of pages. What is typed filters that list by title at once, without the
 * server. The advanced part also looks in the texts and the tags of the pages, which the server does, and finds tags and
 * commands. A new search in the texts cancels the one before it, and only the answer to the newest text is ever shown. Errors
 * are a state with the server's code, not thrown.
 */
export const useSearchStore = defineStore('search', () => {
  const tree = useTreeStore()

  /** Whether there is a workspace to search. Not yet while the app loads: the field is disabled until then. */
  const available = computed(() => tree.workspace !== null)
  const query = ref('')
  /** The field is in the top bar of a phone. It goes when the search ends, not when someone only empties it to type again. */
  const open = ref(false)
  const text = computed(() => query.value.trim())
  const scope = ref<SearchScope>('pages')
  const keepsAdvanced = ref(readAdvanced())
  /** Tags and commands are in the advanced part, so that shows with them, whatever the person chose. */
  const advanced = computed(() => keepsAdvanced.value || scope.value !== 'pages')
  /** The list of the keyboard shortcuts is open. */
  const helpOpen = ref(false)
  /** Enter in the field opens the first result, which the list then marks. */
  const enterOpens = ref(false)

  /** The pages with this in their title, as the list shows them; null while nothing filters it. */
  const titles = computed(() =>
    scope.value === 'pages' && text.value ? filteredLines(tree.pages, text.value) : null,
  )
  /** Whether the texts are searched too. */
  const deep = computed(
    () => advanced.value && scope.value === 'pages' && text.value.length >= MIN_SEARCH_LENGTH,
  )

  const hits = ref<SearchHit[]>([])
  const more = ref(false)
  const state = ref<SearchState>('idle')
  /** The text the hits on screen were found for. */
  const searchedFor = ref('')
  /** Why the last search failed: `network_error`, or a code from the server. */
  const errorCode = ref<string | null>(null)
  /** The hits that the filtered list does not show already. What went to the trash since is not offered. */
  const textHits = computed(() =>
    hits.value.filter((hit) => tree.byId.has(hit.id) && !titles.value?.found.has(hit.id)),
  )
  /** The hits are the answer to the text that is in the field now. */
  const answered = computed(() => state.value === 'done' && searchedFor.value === text.value)

  let timer: ReturnType<typeof setTimeout> | undefined
  let controller: AbortController | undefined
  let latest = 0
  /** The text that the server is asked about now. */
  let asked: string | null = null

  function setQuery(value: string) {
    query.value = value
    if (value) open.value = true
    plan(SEARCH_DEBOUNCE_MS)
  }

  /** What was typed stays: someone who looks for a page and then for a tag of that name types it once. */
  function setScope(next: SearchScope) {
    scope.value = next
    plan()
  }

  function setAdvanced(open: boolean) {
    keepsAdvanced.value = open
    if (!open) scope.value = 'pages'
    try {
      if (open) localStorage.setItem(storageKey, '1')
      else localStorage.removeItem(storageKey)
    } catch {
      // Not remembered, which is fine.
    }
    plan()
  }

  /**
   * The person comes to the field with a shortcut or a button. The last search is still there, and is done again: a page may
   * have changed since. For something else than what they were looking for they start with nothing typed.
   */
  function begin(next: SearchScope = 'pages') {
    if (next !== scope.value) query.value = ''
    open.value = true
    setScope(next)
  }

  /** The list of pages is whole again. */
  function clear() {
    query.value = ''
    open.value = false
    setScope('pages')
  }

  /** The person went to another screen: a search that has something in it is there when they come back. */
  function leave() {
    if (!text.value && scope.value === 'pages') clear()
  }

  function forget() {
    hits.value = []
    more.value = false
    searchedFor.value = ''
    errorCode.value = null
  }

  function cancel() {
    latest++
    controller?.abort()
    controller = undefined
    asked = null
  }

  /** Searches the texts after this long, when they are to be searched at all. */
  function plan(wait = 0) {
    clearTimeout(timer)
    if (!deep.value) {
      // What was on screen is not the answer to this any more.
      cancel()
      forget()
      state.value = 'idle'
      return
    }
    if (wait > 0) timer = setTimeout(() => void run(), wait)
    else void run()
  }

  async function run() {
    const workspace = tree.workspace
    if (!workspace || !deep.value) return
    const wanted = text.value
    // The shortcut again, or Enter, while the answer is on its way.
    if (asked === wanted) return

    cancel()
    asked = wanted
    const mine = latest
    controller = new AbortController()
    state.value = 'loading'
    try {
      const answer = await api<SearchResponse>(
        'GET',
        `/api/workspaces/${workspace.id}/search?q=${encodeURIComponent(wanted)}`,
        undefined,
        controller.signal,
      )
      if (mine !== latest) return
      asked = null
      hits.value = answer.results
      more.value = answer.more
      searchedFor.value = wanted
      errorCode.value = null
      state.value = 'done'
      // Made on another device since the list was read: the list gets it, and then it can be shown.
      if (answer.results.some((hit) => !tree.byId.has(hit.id))) void tree.refresh()
    } catch (error) {
      // Cancelled by a newer search, or because nothing is searched any more.
      if (mine !== latest || (error instanceof DOMException && error.name === 'AbortError')) return
      asked = null
      // The old list is not the answer to this text: it goes, so it cannot be opened as if it were.
      forget()
      errorCode.value = error instanceof ApiError ? error.code : 'unknown'
      state.value = 'error'
    }
  }

  function showHelp() {
    helpOpen.value = true
  }
  function hideHelp() {
    helpOpen.value = false
  }

  function reset() {
    clear()
    helpOpen.value = false
  }

  return {
    available,
    query,
    open,
    text,
    scope,
    advanced,
    helpOpen,
    enterOpens,
    titles,
    deep,
    textHits,
    more,
    state,
    answered,
    errorCode,
    setQuery,
    setScope,
    setAdvanced,
    begin,
    clear,
    leave,
    /** Searches the texts now, without waiting for the pause after the last key. */
    flush: () => plan(),
    showHelp,
    hideHelp,
    reset,
  }
})
