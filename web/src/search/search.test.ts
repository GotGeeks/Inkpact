import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import { registerLinkShortcut } from '../editor/linkShortcutRegistry'
import { useNotificationsStore } from '../stores/notifications'
import { SEARCH_DEBOUNCE_MS, useSearchStore } from '../stores/search'
import { useTreeStore } from '../stores/tree'
import { jsonResponse, mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'
import type { SharedPage } from '../tree/types'
import type { SearchHit, SearchResponse, SearchSegment } from './types'

// The whole app around it: the field is in one place, what it finds in another, and the shell has the shortcuts.

const pages = outline(['Notebook', '  Weekly meeting', 'Ideas'])

let wrapper: VueWrapper | null = null

beforeEach(() => {
  localStorage.clear()
  vi.useFakeTimers()
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const plain = (text: string): SearchSegment[] => (text ? [{ text, match: false }] : [])
const hit = (id: string, title: SearchSegment[], snippet: SearchSegment[] = []): SearchHit => ({
  id,
  title,
  snippet,
})
/** Found by its text: the title of this page has nothing of what the tests search for. */
const ideas = hit('Ideas', plain('Ideas'), [
  { text: 'We had a ', match: false },
  { text: 'budget', match: true },
  { text: ' for it.', match: false },
])
const answer = (...results: SearchHit[]): SearchResponse => ({ results, more: false })

type Options = NonNullable<Parameters<typeof fakeTree>[0]>
interface Setup extends Omit<Options, 'search'> {
  search?: Options['search']
  locale?: 'en' | 'nl'
  path?: string
  /** What the window is: beside the page on a wide screen with a mouse, or the home screen of a phone. */
  phone?: boolean
}

async function shell(setup: Setup = {}) {
  const { search = () => answer(), locale = 'en', path = '/', phone = false, ...rest } = setup
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: !phone && ['(min-width: 48rem)', '(pointer: fine)'].includes(query),
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }))
  const server = fakeTree({ pages, search, ...rest })
  const mounted = await mountAt(RouterView, path, locale, { attach: true })
  wrapper = mounted.wrapper
  await flushPromises()
  await vi.waitFor(() => expect(wrapper!.find('main').text().length).toBeGreaterThan(0))
  return { server, ...mounted }
}

const find = <T extends HTMLElement>(testId: string) =>
  document.body.querySelector<T>(`[data-testid="${testId}"]`)
const input = () => find<HTMLInputElement>('search-input')!
/** The titles in the list of pages. */
const listed = () =>
  [...document.body.querySelectorAll<HTMLElement>('[role="treeitem"]')].map(
    (row) => row.dataset.pageId,
  )
const row = (id: string) =>
  document.body.querySelector<HTMLElement>(`[role="treeitem"][data-page-id="${id}"]`)
/** What was found in the texts. */
const hits = () => [...(find('search-hits')?.querySelectorAll('a') ?? [])]
const hitIds = () => hits().map((link) => link.dataset.pageId)
const note = () => find('search-note')?.textContent?.trim() ?? null
const status = () => find('search-status')!.textContent
/** On a phone the list is a screen of its own, which stays behind the others. */
const listShown = () => !find('home-list')!.classList.contains('hidden')
const scope = () =>
  document.body.querySelector<HTMLInputElement>('[data-testid="search-scopes"] input:checked')
    ?.value ?? null

async function press(key: string, init: KeyboardEventInit = {}) {
  const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init })
  ;(document.activeElement ?? document.body).dispatchEvent(event)
  await flushPromises()
  return event
}
const openByShortcut = (init: KeyboardEventInit = { ctrlKey: true }) => press('k', init)
const openCommands = () => press('k', { code: 'KeyK', ctrlKey: true, altKey: true })

async function type(text: string) {
  input().value = text
  input().dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
}
/** Types, and waits for the search in the texts that follows the pause after the last key. */
async function typeAndSearch(text: string) {
  await type(text)
  await vi.advanceTimersByTimeAsync(SEARCH_DEBOUNCE_MS)
  await flushPromises()
}
async function click(element: HTMLElement | null | undefined) {
  element!.click()
  await flushPromises()
}
const share = (pageId: string, title: string): SharedPage => ({
  shareId: `s-${pageId}`,
  pageId,
  title,
  workspaceId: 'w9',
  workspaceName: 'Ann’s notes',
  role: 'viewer',
  sharedBy: 'Ann',
  sharedAt: '2026-11-09T09:00:00Z',
})
/** With the advanced part open, as someone who used it before. */
const withAdvanced = (setup: Setup = {}) => {
  localStorage.setItem('inkpact.search-advanced', '1')
  return shell(setup)
}

describe('going to the field', () => {
  it('is for Ctrl+K and Cmd+K, and Ctrl+Alt+K goes to the commands', async () => {
    await shell()
    await openByShortcut({ shiftKey: true, ctrlKey: true })
    await openByShortcut({})
    expect(document.activeElement).not.toBe(input())

    await openByShortcut({ ctrlKey: true })
    expect(document.activeElement).toBe(input())
    expect(find('search-scopes')).toBeNull()

    await openCommands()
    expect(document.activeElement).toBe(input())
    expect(scope()).toBe('commands')

    await openByShortcut({ metaKey: true })
    expect(document.activeElement).toBe(input())
    expect(find('search-scopes')).toBeNull()
  })

  it('leaves the key to the editor when that takes it (selected text, or a link)', async () => {
    await shell()
    let taken = true
    const stop = registerLinkShortcut(() => taken)

    // The shell did not take the key: the editor, which gets it next, does.
    expect((await openByShortcut()).defaultPrevented).toBe(false)
    expect(document.activeElement).not.toBe(input())

    taken = false
    // The browser does not get it either, which has a search of its own.
    expect((await openByShortcut()).defaultPrevented).toBe(true)
    expect(document.activeElement).toBe(input())
    stop()
  })

  it('leaves Ctrl+Alt+K to the text when the layout types a character with it (AltGr)', async () => {
    await shell()
    const field = document.body.appendChild(document.createElement('input'))
    field.focus()
    const event = new KeyboardEvent('keydown', {
      key: 'k',
      code: 'KeyK',
      ctrlKey: true,
      altKey: true,
      bubbles: true,
      cancelable: true,
    })
    vi.spyOn(event, 'getModifierState').mockImplementation((name) => name === 'AltGraph')
    field.dispatchEvent(event)
    await flushPromises()
    expect(event.defaultPrevented).toBe(false)
    expect(document.activeElement).toBe(field)
  })

  it('does not take the focus out of a dialog', async () => {
    await shell()
    document.body.appendChild(document.createElement('div')).setAttribute('role', 'dialog')

    await openByShortcut()
    await openCommands()

    expect(document.activeElement).not.toBe(input())
    expect(scope()).toBeNull()
  })

  it('selects the last search, so that typing replaces it', async () => {
    await shell()
    await openByShortcut()
    await type('meeting')
    input().blur()

    await openByShortcut()
    expect(input().value).toBe('meeting')
    expect([input().selectionStart, input().selectionEnd]).toEqual([0, 'meeting'.length])
  })

  it('has a name that says what is searched, in both languages', async () => {
    await shell({ locale: 'nl' })
    expect(input().getAttribute('aria-label')).toBe('Pagina’s zoeken')
    await click(find('search-advanced'))
    expect(input().getAttribute('aria-label')).toBe('Pagina’s en tekst zoeken')
    await click(find('search-scope-tags'))
    expect(input().getAttribute('aria-label')).toBe('Labels zoeken')
    await openCommands()
    expect(input().getAttribute('aria-label')).toBe('Opdrachten zoeken')
  })
})

describe('Escape', () => {
  it('takes away what was typed, and then goes back to where the person was', async () => {
    await shell()
    const button = wrapper!.get('main').element.appendChild(document.createElement('button'))
    button.focus()
    await openByShortcut()
    await type('meeting')

    await press('Escape')
    expect(input().value).toBe('')
    expect(listed()).toEqual(['Notebook', 'Ideas'])
    expect(document.activeElement).toBe(input())

    await press('Escape')
    expect(document.activeElement).toBe(button)
  })

  it('leaves the commands at once when nothing was typed', async () => {
    await shell()
    await openCommands()
    await press('Escape')
    expect(find('search-commands')).toBeNull()
    expect(listed()).toEqual(['Notebook', 'Ideas'])
    expect(document.activeElement).not.toBe(input())
  })
})

describe('the list of pages while something is typed', () => {
  it('has only what has it in its title, at once and without the server', async () => {
    const { server } = await shell({ favorites: ['Ideas'] })
    expect(find('favorites')).not.toBeNull()

    await typeAndSearch('MEET')

    expect(listed()).toEqual(['Notebook', 'Weekly meeting'])
    expect(row('Weekly meeting')!.querySelector('mark')!.textContent).toBe('meet')
    expect(row('Notebook')!.querySelector('mark')).toBeNull()
    expect(find('favorites')).toBeNull()
    expect(status()).toBe('1 found')
    expect(server.searches()).toEqual([])
  })

  it('is whole again when the field is emptied', async () => {
    await shell({ favorites: ['Ideas'] })
    await type('meet')
    await click(find('search-clear'))

    expect(listed()).toEqual(['Notebook', 'Ideas'])
    expect(find('favorites')).not.toBeNull()
    expect(document.activeElement).toBe(input())
    expect(find('search-clear')).toBeNull()
  })

  it('has what others shared filtered as well', async () => {
    await shell({ shared: [share('p1', 'Meeting room'), share('p2', 'Garden')] })
    const shared = () =>
      [...(find('shared-with-me')?.querySelectorAll('a') ?? [])].map(
        (link) => link.querySelector('.truncate')!.textContent,
      )
    expect(shared()).toEqual(['Meeting room', 'Garden'])
    await type('meet')
    expect(shared()).toEqual(['Meeting room'])
    await type('zebra')
    expect(find('shared-with-me')).toBeNull()
  })

  it('says that no title has it, and offers to look further', async () => {
    const { server } = await shell({ search: () => answer(ideas) })
    await openByShortcut()
    await typeAndSearch('budget')
    expect(find('tree-empty')!.textContent).toContain('No title has “budget” in it.')
    expect(server.searches()).toEqual([])

    await click(find('search-further'))
    expect(hitIds()).toEqual(['Ideas'])
    expect(document.activeElement).toBe(input())
    // To go on typing, and not to type over it.
    expect(input().selectionStart).toBe(input().selectionEnd)
  })

  it('does not offer that for one letter', async () => {
    await shell()
    await type('m')
    expect(listed()).toEqual(['Notebook', 'Weekly meeting'])
    expect(find('search-further')).toBeNull()
  })
})

describe('Enter in the field', () => {
  it('opens the first page that was found, which is marked, and keeps the search for the next one', async () => {
    const { router } = await shell()
    await openByShortcut()
    await type('meet')
    expect(row('Weekly meeting')!.querySelector('[data-testid="enter-hint"]')).not.toBeNull()
    expect(row('Notebook')!.querySelector('[data-testid="enter-hint"]')).toBeNull()

    await press('Enter')
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Weekly meeting'))
    expect(document.activeElement).toBe(row('Weekly meeting'))
    expect(input().value).toBe('meet')
    // Enter is not for the field any more.
    expect(find('enter-hint')).toBeNull()
  })

  it('shows a folder in the whole list, with all that is in it', async () => {
    const list = pages.map((page) =>
      page.id === 'Notebook' ? { ...page, kind: 'folder' as const } : page,
    )
    const { router } = await shell({ pages: list })
    await openByShortcut()
    await type('note')
    expect(listed()).toEqual(['Notebook'])
    await press('Enter')

    expect(listed()).toEqual(['Notebook', 'Weekly meeting', 'Ideas'])
    expect(document.activeElement).toBe(row('Notebook'))
    expect(useTreeStore().selectedFolder?.id).toBe('Notebook')
    expect(router.currentRoute.value.name).toBe('home')
  })

  it('looks further when no title has it, and opens what that finds the next time', async () => {
    const { router } = await shell({ search: () => answer(ideas) })
    await openByShortcut()
    await type('budget')
    await press('Enter')
    expect(router.currentRoute.value.name).toBe('home')
    expect(hitIds()).toEqual(['Ideas'])
    expect(hits()[0]!.querySelector('[data-testid="enter-hint"]')).not.toBeNull()

    await press('Enter')
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Ideas'))
    expect(document.activeElement).toBe(hits()[0])
  })

  it('waits for the answer when it is pressed before that is there, and does not open one of the old list', async () => {
    let release = () => {}
    const { router, server } = await withAdvanced({
      search: (query) =>
        query === 'budget'
          ? answer(hit('Notebook', plain('Notebook')))
          : new Promise((resolve) => (release = () => resolve(answer(ideas)))),
    })
    await openByShortcut()
    await typeAndSearch('budget')
    await type('budgets')
    await press('Enter')
    expect(router.currentRoute.value.name).toBe('home')

    // The pause after the last key passes meanwhile: the server is asked once.
    await vi.advanceTimersByTimeAsync(SEARCH_DEBOUNCE_MS)
    release()
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Ideas'))
    expect(server.searches()).toEqual(['budget', 'budgets'])
  })

  it('forgets that when the text changes again', async () => {
    const waiting = new Map<string, () => void>()
    const { router } = await withAdvanced({
      search: (query) => new Promise((resolve) => waiting.set(query, () => resolve(answer(ideas)))),
    })
    await openByShortcut()
    await type('budgets')
    await press('Enter')
    await typeAndSearch('budget')
    waiting.get('budget')!()
    await flushPromises()

    expect(hitIds()).toEqual(['Ideas'])
    expect(router.currentRoute.value.name).toBe('home')
  })

  it('does nothing when nothing was found, or nothing was typed', async () => {
    const { router } = await withAdvanced()
    await openByShortcut()
    await press('Enter')
    await typeAndSearch('zebra')
    await press('Enter')
    expect(router.currentRoute.value.name).toBe('home')
    expect(document.activeElement).toBe(input())
  })

  it('leaves a word that is being composed alone', async () => {
    const { router } = await shell()
    await openByShortcut()
    await type('meet')
    await press('Enter', { isComposing: true })
    await press('Escape', { isComposing: true })
    expect(router.currentRoute.value.name).toBe('home')
    expect(input().value).toBe('meet')
  })
})

describe('the advanced part', () => {
  it('opens in the same box, and is still open the next time', async () => {
    await shell()
    const button = find('search-advanced')!
    expect(button.getAttribute('aria-expanded')).toBe('false')
    await click(button)
    expect(button.getAttribute('aria-expanded')).toBe('true')
    expect(document.getElementById(button.getAttribute('aria-controls')!)).toBe(
      find('search-scopes'),
    )
    expect(scope()).toBe('pages')

    wrapper!.unmount()
    await shell()
    expect(find('search-scopes')).not.toBeNull()
    await click(find('search-advanced'))
    expect(find('search-scopes')).toBeNull()

    wrapper!.unmount()
    await shell()
    expect(find('search-scopes')).toBeNull()
  })

  it('closes with the commands that the shortcut showed in it, and was not kept open by them', async () => {
    await shell()
    await openCommands()
    expect(localStorage.getItem('inkpact.search-advanced')).toBeNull()
    await click(find('search-advanced'))
    expect(find('search-commands')).toBeNull()
    expect(find('search-scopes')).toBeNull()
  })

  it('keeps what was typed when something else is looked for', async () => {
    const { server } = await withAdvanced({
      search: () => answer(ideas),
      tags: { Ideas: [{ id: 't1', name: 'Budget' }] },
    })
    await typeAndSearch('budget')
    await click(find('search-scope-tags'))
    expect(input().value).toBe('budget')
    expect(find('search-tags')!.querySelectorAll('li')).toHaveLength(1)
    expect(find('search-hits')).toBeNull()

    await click(find('search-scope-pages'))
    expect(hitIds()).toEqual(['Ideas'])
    expect(server.searches()).toEqual(['budget', 'budget'])
  })
})

describe('what is found in text and tags', () => {
  it('needs two letters', async () => {
    const { server } = await withAdvanced({ search: () => answer(ideas) })
    await typeAndSearch('m')
    expect(note()).toBe('Type at least 2 letters to search the text too.')
    expect(server.searches()).toEqual([])
  })

  it('is asked for 150 ms after the last key, once', async () => {
    const { server } = await withAdvanced({ search: () => answer(ideas) })
    await type('bu')
    await vi.advanceTimersByTimeAsync(SEARCH_DEBOUNCE_MS / 2)
    await type('bud')
    await vi.advanceTimersByTimeAsync(SEARCH_DEBOUNCE_MS / 2)
    expect(server.searches()).toEqual([])
    await vi.advanceTimersByTimeAsync(SEARCH_DEBOUNCE_MS)
    await flushPromises()
    expect(server.searches()).toEqual(['bud'])
    expect(hitIds()).toEqual(['Ideas'])
    expect(status()).toBe('0 found 1 more in text and tags')
  })

  it('is asked for with the text trimmed and encoded', async () => {
    const { server } = await withAdvanced()
    await typeAndSearch('  café & ko  ')
    expect(server.searches()).toEqual(['café & ko'])
  })

  it('leaves out what the list above it shows already', async () => {
    await withAdvanced({
      search: () => answer(hit('Weekly meeting', plain('Weekly meeting')), ideas),
    })
    await typeAndSearch('meet')
    expect(listed()).toEqual(['Notebook', 'Weekly meeting'])
    expect(hitIds()).toEqual(['Ideas'])
  })

  it('has its matches marked, with the place of the page and its icon', async () => {
    await withAdvanced({
      search: () =>
        answer(hit('Weekly meeting', [], [{ text: 'budget', match: true }]), {
          ...ideas,
          title: [
            { text: 'Id', match: true },
            { text: 'eas', match: false },
          ],
        }),
    })
    const tree = useTreeStore()
    tree.pages = tree.pages.map((p) => (p.id === 'Ideas' ? { ...p, icon: '💡' } : p))
    await typeAndSearch('budget')

    const [first, second] = hits()
    expect(first!.textContent).toContain('Untitled')
    expect(first!.querySelector('[data-testid="search-path"]')!.textContent).toBe('Notebook')
    expect(second!.querySelector('[data-testid="search-path"]')).toBeNull()
    expect(second!.querySelector('[data-testid="page-icon"]')!.textContent).toBe('💡')
    expect([...second!.querySelectorAll('mark')].map((mark) => mark.textContent)).toEqual([
      'Id',
      'budget',
    ])
    expect(second!.querySelector('[data-testid="search-snippet"]')!.textContent).toBe(
      'We had a budget for it.',
    )
  })

  it('shows no lines of a page that was found by a tag: they would not say why it is there', async () => {
    await withAdvanced({
      search: () => answer(hit('Ideas', plain('Ideas'), plain('The first lines'))),
    })
    await typeAndSearch('budget')
    expect(hitIds()).toEqual(['Ideas'])
    expect(find('search-snippet')).toBeNull()
  })

  it('never turns what a page holds into markup', async () => {
    await withAdvanced({
      search: () =>
        answer(
          hit(
            'Ideas',
            [{ text: '<img src=x onerror=alert(1)>', match: true }],
            [
              { text: '<b>bold</b>', match: false },
              { text: '<script>x</script>', match: true },
            ],
          ),
        ),
    })
    await typeAndSearch('budget')
    const found = hits()[0]!
    expect(found.querySelector('img, b, script')).toBeNull()
    expect(found.textContent).toContain('<img src=x onerror=alert(1)>')
    expect(found.textContent).toContain('<script>x</script>')
  })

  it('says when there is nothing, when there is more, and in Dutch', async () => {
    let more = false
    await withAdvanced({ search: () => ({ results: more ? [ideas] : [], more }), locale: 'nl' })
    await typeAndSearch('zebra')
    expect(find('tree-empty')!.textContent).toContain('Geen titel met “zebra” erin.')
    expect(note()).toBe('Verder niets gevonden.')
    more = true
    await typeAndSearch('budget')
    expect(note()).toBe('Er zijn er meer. Typ meer om ze te verfijnen.')
  })

  it('says why it failed, while the titles still work', async () => {
    let offline = true
    await withAdvanced({
      search: () => {
        if (offline) throw new Error('offline')
        return jsonResponse(500, { code: 'server_error' })
      },
    })
    await typeAndSearch('meet')
    expect(note()).toContain('Searching the text needs a connection to the server.')
    expect(listed()).toEqual(['Notebook', 'Weekly meeting'])
    offline = false
    await typeAndSearch('meeti')
    expect(note()).toContain('Something went wrong on the server.')
  })

  it('goes when a search fails, so that it cannot be opened as the answer to the new text', async () => {
    const { router } = await withAdvanced({
      search: (query) => {
        if (query === 'budget') return answer(ideas)
        throw new Error('offline')
      },
    })
    await openByShortcut()
    await typeAndSearch('budget')
    await typeAndSearch('budgets')
    await press('Enter')
    expect(hits()).toHaveLength(0)
    expect(router.currentRoute.value.name).toBe('home')
  })

  it('stays while the next answer is on its way, and only the newest answer counts', async () => {
    const waiting = new Map<string, (response: SearchResponse) => void>()
    const signals: AbortSignal[] = []
    await withAdvanced({
      search: (query, signal) => {
        if (query === 'bu') return answer(ideas)
        signals.push(signal!)
        return new Promise<SearchResponse>((resolve) => waiting.set(query, resolve))
      },
    })
    await typeAndSearch('bu')
    await typeAndSearch('bud')
    await typeAndSearch('budg')
    expect(hitIds()).toEqual(['Ideas'])
    expect(find('search-hits')!.querySelector('ul')!.getAttribute('aria-busy')).toBe('true')
    expect(signals.map((signal) => signal.aborted)).toEqual([true, false])

    waiting.get('budg')!(answer(hit('Notebook', plain('Notebook'))))
    await flushPromises()
    waiting.get('bud')!(answer(ideas))
    await flushPromises()
    expect(hitIds()).toEqual(['Notebook'])
  })

  it('goes when the text gets too short again', async () => {
    await withAdvanced({ search: () => answer(ideas) })
    await typeAndSearch('budget')
    await typeAndSearch('b')
    expect(hits()).toHaveLength(0)
  })

  it('does not offer a page that went to the trash since, and reads the list again for one it does not know', async () => {
    const { server } = await withAdvanced({
      search: () => answer(ideas, hit('New', plain('New elsewhere'))),
    })
    const extra = { ...pages[2]!, id: 'New', title: 'New elsewhere', sortKey: 'k9' }
    server.setPages([...pages, extra])
    await typeAndSearch('budget')
    await vi.waitFor(() => expect(hitIds()).toEqual(['Ideas', 'New']))

    const tree = useTreeStore()
    tree.pages = tree.pages.filter((page) => page.id !== 'Ideas')
    await flushPromises()
    expect(hitIds()).toEqual(['New'])
  })

  it('opens the page that is clicked, and stays there for the next one', async () => {
    const { router } = await withAdvanced({ search: () => answer(ideas) })
    await typeAndSearch('budget')
    await click(hits()[0])
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Ideas'))
    await flushPromises()
    expect(hitIds()).toEqual(['Ideas'])
    expect(hits()[0]!.getAttribute('aria-current')).toBe('page')
  })

  it('is asked for once, however often the shortcut is pressed', async () => {
    const { server } = await withAdvanced({
      search: () => new Promise<SearchResponse>(() => undefined),
    })
    await typeAndSearch('budget')
    for (let times = 0; times < 3; times++) await openByShortcut()
    expect(server.searches()).toEqual(['budget'])
  })
})

describe('the arrow keys', () => {
  it('go from the field through all that was found, and back', async () => {
    await withAdvanced({
      search: () => answer(ideas),
      shared: [share('p1', 'Meeting room')],
    })
    const shared = () => find('shared-with-me')!.querySelector('a')
    await openByShortcut()
    await typeAndSearch('meet')

    const way = [
      () => row('Notebook'),
      () => row('Weekly meeting'),
      () => hits()[0]!,
      () => shared(),
    ]
    for (const stop of way) {
      await press('ArrowDown')
      expect(document.activeElement).toBe(stop())
    }
    await press('ArrowDown')
    expect(document.activeElement).toBe(shared())
    for (const stop of way.slice(0, -1).reverse()) {
      await press('ArrowUp')
      expect(document.activeElement).toBe(stop())
    }
    await press('ArrowUp')
    expect(document.activeElement).toBe(input())
  })

  it('go past the list of pages when no title has it, and Escape goes to the field', async () => {
    await withAdvanced({ search: () => answer(ideas) })
    await openByShortcut()
    await typeAndSearch('budget')
    await press('ArrowDown')
    expect(document.activeElement).toBe(hits()[0])
    await press('Escape')
    expect(document.activeElement).toBe(input())
    expect(input().value).toBe('budget')

    await type('meet')
    await press('ArrowDown')
    expect(document.activeElement).toBe(row('Notebook'))
    await press('Escape')
    expect(document.activeElement).toBe(input())
  })

  it('do as before in the list that is not filtered', async () => {
    await shell()
    row('Notebook')!.focus()
    await press('ArrowUp')
    expect(document.activeElement).toBe(row('Notebook'))
    row('Ideas')!.focus()
    await press('ArrowDown')
    expect(document.activeElement).toBe(row('Ideas'))
  })
})

describe('the pages opened last', () => {
  const recent = ['Ideas', 'Gone', 'Weekly meeting'].map((pageId, hour) => ({
    pageId,
    openedAt: `2026-11-09T1${9 - hour}:00:00Z`,
  }))
  const offered = () =>
    [...(find('search-recent')?.querySelectorAll('a') ?? [])].map((link) => link.dataset.pageId)

  it('are offered in the field before anything is typed, without the one that is open', async () => {
    const { router } = await shell({ recent, path: '/p/Ideas' })
    expect(offered()).toEqual([])
    await openByShortcut()
    await vi.waitFor(() => expect(offered()).toEqual(['Weekly meeting']))
    // As every menu, it points at what it belongs to.
    expect(find('search-recent')!.querySelector('[data-testid="menu-arrow"]')).not.toBeNull()

    await press('ArrowDown')
    const link = find('search-recent')!.querySelector('a')!
    expect(document.activeElement).toBe(link)
    await press('ArrowUp')
    expect(document.activeElement).toBe(input())
    await press('ArrowDown')
    await press('Escape')
    expect(document.activeElement).toBe(input())

    // A press keeps the focus in the field, as the list would be gone before the click.
    const down = new MouseEvent('mousedown', { bubbles: true, cancelable: true })
    link.dispatchEvent(down)
    expect(down.defaultPrevented).toBe(true)
    await click(link)
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Weekly meeting'))
    expect(offered()).toEqual([])
  })

  it('make way for the list: when something is typed, when that is taken away, and when the focus goes', async () => {
    await shell({ recent })
    await openByShortcut()
    await vi.waitFor(() => expect(offered()).toEqual(['Ideas', 'Weekly meeting']))
    await type('meet')
    expect(offered()).toEqual([])
    await press('Escape')
    expect(offered()).toEqual([])

    // Safari gives the focus to no button that is pressed: the field loses it, and gets it back.
    await type('meet')
    input().blur()
    await click(find('search-clear'))
    expect(document.activeElement).toBe(input())
    expect(offered()).toEqual([])

    input().blur()
    await openByShortcut()
    await vi.waitFor(() => expect(offered()).toHaveLength(2))
    row('Ideas')!.focus()
    await flushPromises()
    expect(offered()).toEqual([])
  })
})

describe('tags', () => {
  it('are read when they are looked for, filtered without accents, and opened with Enter', async () => {
    const { server, router } = await withAdvanced({
      tags: {
        Ideas: [{ id: 't1', name: 'Café' }],
        'Weekly meeting': [{ id: 't2', name: 'Work' }],
      },
    })
    const reads = () => server.fetch.mock.calls.filter((call) => String(call[0]).endsWith('/tags'))
    const names = () =>
      [...find('search-tags')!.querySelectorAll('li')].map((item) => item.textContent)
    expect(reads()).toHaveLength(0)

    // A press on the choice goes to the field. The arrow keys, which click as well, stay on the choice.
    await click(find('search-scope-tags'))
    expect(document.activeElement).not.toBe(input())
    find('search-scope-tags')!.dispatchEvent(new MouseEvent('click', { bubbles: true, detail: 1 }))
    await flushPromises()
    expect(document.activeElement).toBe(input())
    await vi.waitFor(() => expect(names()).toHaveLength(2))
    // The list of pages is out of the way, and as it was afterwards.
    expect(wrapper!.get('#pages-label').isVisible()).toBe(false)
    await type('CAFE')
    expect(names()).toEqual(['Café1 page'])
    expect(status()).toBe('1 found')

    await press('ArrowDown')
    await press('ArrowUp')
    expect(document.activeElement).toBe(input())
    await press('Enter')
    await vi.waitFor(() => expect(router.currentRoute.value.params.tagId).toBe('t1'))
    expect(server.searches()).toEqual([])
    // The pages are back, and the focus is at the tag.
    await flushPromises()
    expect(find('search-tags')).toBeNull()
    expect(listed()).toEqual(['Notebook', 'Ideas'])
    expect(input().value).toBe('')
    expect(document.activeElement!.id).toBe('main')

    await click(find('search-scope-tags'))
    await type('zebra')
    expect(note()).toBe('No tags match “zebra”.')
  })

  it('say so when they cannot be read, and can be read again', async () => {
    const { server } = await withAdvanced({ tags: { Ideas: [{ id: 't1', name: 'Work' }] } })
    const original = server.fetch.getMockImplementation()!
    let fail = true
    server.fetch.mockImplementation(async (request, init) =>
      fail && String(request).endsWith('/tags')
        ? jsonResponse(503, { code: 'server_error' })
        : original(request, init),
    )
    await click(find('search-scope-tags'))
    const alert = () => find('search-tags')!.querySelector('[role="alert"]')
    await vi.waitFor(() => expect(alert()!.textContent).toContain('Tags could not be loaded.'))
    fail = false
    await click(alert()!.querySelector('button'))
    await vi.waitFor(() => expect(find('search-tags')!.textContent).toContain('Work'))
    expect(alert()).toBeNull()
  })
})

describe('commands', () => {
  const commands = () => [...(find('search-commands')?.querySelectorAll('button') ?? [])]
  const command = (id: string) => commands().find((button) => button.dataset.command === id)
  const created = (server: ReturnType<typeof fakeTree>) =>
    server.writes().filter((write) => write.path === '/api/workspaces/w1/pages')

  function includeNewPageInTree(server: ReturnType<typeof fakeTree>, wait?: Promise<void>) {
    const original = server.fetch.getMockImplementation()!
    server.fetch.mockImplementation(async (request, init) => {
      const response = await original(request, init)
      if (response.ok && init?.method === 'POST' && String(request).endsWith('/w1/pages')) {
        await wait
        server.setPages([...pages, { ...pages[2]!, id: 'new', title: '', sortKey: 'k9' }])
      }
      return response
    })
  }

  it('are the ones that the person may use, and go where they say', async () => {
    const { router, server } = await shell({ role: 'viewer' })
    await openCommands()
    expect(commands().map((button) => button.dataset.command)).toEqual([
      'home',
      'tags',
      'trash',
      'shortcuts',
    ])
    await type('TAG')
    expect(commands()).toHaveLength(1)
    await press('Enter')
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('tags'))
    expect(find('search-commands')).toBeNull()
    expect(input().value).toBe('')
    expect(document.activeElement).not.toBe(input())
    expect(server.searches()).toEqual([])

    await openCommands()
    await type('zebra')
    expect(note()).toBe('No commands match “zebra”.')
  })

  it('star the page that is open, for a viewer too, and not one in the trash', async () => {
    const { server, router } = await shell({
      role: 'viewer',
      favorites: [],
      path: '/p/Weekly meeting',
      trash: outline(['Gone']),
    })
    await vi.waitFor(() => expect(find('page-title')).not.toBeNull())
    await openCommands()
    await vi.waitFor(() => expect(command('toggleFavorite')).toBeDefined())
    await click(command('toggleFavorite'))
    await vi.waitFor(() => expect(server.favorites()).toContain('Weekly meeting'))

    await router.push('/p/Gone')
    await flushPromises()
    await openCommands()
    await vi.waitFor(() => expect(command('toggleFavorite')).toBeUndefined())
  })

  it('make one page, and put the cursor in its title', async () => {
    const { server, router } = await shell()
    includeNewPageInTree(server)
    await openCommands()
    await press('Enter')
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('new'))
    await vi.waitFor(() => expect(document.activeElement).toBe(find('page-title')))
    expect(created(server)).toEqual([
      {
        method: 'POST',
        path: '/api/workspaces/w1/pages',
        body: { title: '', parentId: null, afterId: null, beforeId: null },
      },
    ])
  })

  it('make one page with the shortcut, also when it is pressed again meanwhile', async () => {
    let release = () => {}
    const { server, router } = await shell()
    includeNewPageInTree(server, new Promise<void>((resolve) => (release = resolve)))
    await type('meet')
    const shortcut = { code: 'KeyN', ctrlKey: true, altKey: true }
    await press('n', shortcut)
    await press('n', shortcut)
    release()
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('new'))
    expect(created(server)).toHaveLength(1)
    // In a list that is filtered it would not be there.
    expect(listed()).toContain('new')
  })

  it('leave that shortcut alone in the field', async () => {
    const { server } = await shell()
    await openByShortcut()
    await press('n', { code: 'KeyN', ctrlKey: true, altKey: true })
    expect(server.writes()).toEqual([])
  })

  it('do not take the focus from someone who went on meanwhile, and offer to open the page', async () => {
    let release = () => {}
    const { server, router } = await shell()
    includeNewPageInTree(server, new Promise<void>((resolve) => (release = resolve)))
    await openCommands()
    await click(command('newPage'))
    await vi.waitFor(() => expect(created(server)).toHaveLength(1))
    const other = document.body.appendChild(document.createElement('button'))
    other.focus()
    release()

    await vi.waitFor(() =>
      expect(useNotificationsStore().notices).toMatchObject([
        { type: 'pageCreated', pageId: 'new', title: '' },
      ]),
    )
    expect(router.currentRoute.value.name).toBe('home')
    expect(document.activeElement).toBe(other)
  })

  it('show the keyboard shortcuts, and closing those goes back to where the person was', async () => {
    await shell()
    const button = wrapper!.get('main').element.appendChild(document.createElement('button'))
    button.focus()
    await openCommands()
    await click(command('shortcuts'))
    await vi.runOnlyPendingTimersAsync()
    expect(find('shortcut-dialog')!.textContent).toContain('Ctrl+Alt+N')
    expect(find('search-commands')).toBeNull()

    await press('Escape')
    await vi.runOnlyPendingTimersAsync()
    expect(find('shortcut-dialog')).toBeNull()
    expect(document.activeElement).toBe(button)
  })
})

describe('on a phone', () => {
  const openSearch = async () => {
    await click(find('search-open'))
    await vi.runOnlyPendingTimersAsync()
  }
  const toList = async () => {
    await click(find('bar-pages'))
    await vi.runOnlyPendingTimersAsync()
  }

  it('goes from a page to the list with the cursor in the field, and the list by itself does not', async () => {
    const { router } = await shell({ phone: true, path: '/p/Ideas' })
    await toList()
    expect(listShown()).toBe(true)
    expect(document.activeElement).not.toBe(input())

    await router.push('/tags')
    await openSearch()
    expect(router.currentRoute.value.name).toBe('home')
    expect(listShown()).toBe(true)
    expect(document.activeElement).toBe(input())
  })

  it('goes to the field with the shortcuts of a keyboard, from a page and in the list', async () => {
    const { router } = await shell({ phone: true, path: '/p/Ideas' })
    await openByShortcut()
    await vi.runOnlyPendingTimersAsync()
    expect(router.currentRoute.value.name).toBe('home')
    expect(document.activeElement).toBe(input())

    input().blur()
    await openCommands()
    expect(document.activeElement).toBe(input())
    expect(find('search-commands')).not.toBeNull()
  })

  it('goes into the list with Enter, which puts the keyboard away, and opens nothing by that', async () => {
    const { router } = await shell({ phone: true })
    await openSearch()
    await type('meet')
    expect(find('enter-hint')).toBeNull()
    await press('Enter')
    expect(router.currentRoute.value.name).toBe('home')
    expect(document.activeElement).toBe(row('Notebook'))
  })

  it('keeps the search when a page that was found is opened, and not when Pages is pressed in the list', async () => {
    localStorage.setItem('inkpact.search-advanced', '1')
    const { router } = await shell({ phone: true, search: () => answer(ideas) })
    await openSearch()
    await type('meet')
    await click(row('Weekly meeting'))
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Weekly meeting'))
    expect(listShown()).toBe(false)

    await openSearch()
    expect(input().value).toBe('meet')
    await typeAndSearch('budget')
    await click(hits()[0])
    await vi.waitFor(() => expect(router.currentRoute.value.params.pageId).toBe('Ideas'))

    await toList()
    expect(input().value).toBe('budget')
    await toList()
    expect(find('search-input')).toBeNull()
    expect(listed()).toContain('Notebook')
  })

  it('empties the field with Escape, then closes it, and stays in the list', async () => {
    await shell({ phone: true })
    await openSearch()
    await type('meet')
    await press('Escape')
    expect(input().value).toBe('')
    await press('Escape')
    await vi.runOnlyPendingTimersAsync()
    expect(find('search-input')).toBeNull()
    expect(listShown()).toBe(true)
  })

  it('opens a tag and a command in the place of the list', async () => {
    localStorage.setItem('inkpact.search-advanced', '1')
    const { router } = await shell({
      phone: true,
      tags: { Ideas: [{ id: 't1', name: 'Work' }] },
    })
    await openSearch()
    await click(find('search-scope-tags'))
    await vi.waitFor(() => expect(find('search-tags')!.querySelector('a')).not.toBeNull())
    await click(find('search-tags')!.querySelector('a'))
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('tag'))
    expect(listShown()).toBe(false)
    expect(useSearchStore().scope).toBe('pages')

    await openSearch()
    await click(find('search-scope-commands'))
    await click(document.querySelector<HTMLElement>('[data-command="trash"]'))
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('trash'))
    await vi.runOnlyPendingTimersAsync()
    expect(listShown()).toBe(false)
  })
})
