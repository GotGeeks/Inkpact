import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, ref, unref, type MaybeRef } from 'vue'
import { useNotificationsStore } from '../stores/notifications'
import { useTagsStore } from '../stores/tags'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'
import PageTags from './PageTags.vue'

let wrapper: VueWrapper | null = null

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

interface Tag {
  id: string
  name: string
}

const Host = (pageId: string, tags: Tag[], readOnly: MaybeRef<boolean> = false) =>
  defineComponent({ render: () => h(PageTags, { pageId, tags, readOnly: unref(readOnly) }) })

async function open(
  options: Parameters<typeof fakeTree>[0],
  tags: Tag[] = [],
  readOnly: MaybeRef<boolean> = false,
  locale: 'en' | 'nl' = 'en',
) {
  const server = fakeTree({ pages: outline(['Target', 'Other']), ...options })
  const mounted = await mountAt(Host('Target', tags, readOnly), '/', locale, { attach: true })
  wrapper = mounted.wrapper
  return { server, ...mounted }
}

const pillNames = () => wrapper!.findAll('[data-testid="tag-pill"]').map((li) => li.text())

/**
 * Holds back the server's answers to the requests `matches` picks, until the test lets each go: every other request is
 * answered at once, as before.
 */
function holdBack(
  server: ReturnType<typeof fakeTree>,
  matches: (method: string, path: string) => boolean,
) {
  const answer = server.fetch.getMockImplementation()!
  const held: Array<() => void> = []
  server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
    if (!matches(init?.method ?? 'GET', String(input))) return answer(input, init)
    await new Promise<void>((release) => held.push(release))
    return answer(input, init)
  })
  return {
    count: () => held.length,
    releaseNext: async () => {
      held.shift()?.()
      await flushPromises()
    },
  }
}

/** The dialog is at the end of the document, not in the row of tags that opens it. */
const dialog = () => document.body.querySelector<HTMLElement>('[data-testid="tags-dialog"]')
const field = () => dialog()!.querySelector<HTMLInputElement>('[data-testid="tags-field"]')!
const options = () => [...dialog()!.querySelectorAll<HTMLElement>('[role="option"]')]
const optionNames = () => options().map((option) => option.textContent!.trim())
/** The tags with a check mark: the page has them. */
const checked = () =>
  options()
    .filter((option) => option.getAttribute('aria-selected') === 'true')
    .map((option) => option.textContent!.trim())

async function openDialog() {
  await wrapper!.get('[data-testid="add-tag-button"]').trigger('click')
  await flushPromises()
}

async function type(text: string) {
  field().value = text
  field().dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
}

async function press(key: string, init: KeyboardEventInit = {}) {
  field().dispatchEvent(
    new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init }),
  )
  await flushPromises()
}

async function choose(name: string) {
  options()
    .find((option) => option.textContent!.trim() === name)!
    .click()
  await flushPromises()
}

describe('a page’s tags', () => {
  it('shows each as a pill linking to that tag’s page, with an add button', async () => {
    await open({}, [
      { id: 't1', name: 'Work' },
      { id: 't2', name: 'Home' },
    ])

    expect(pillNames()).toEqual(['Work', 'Home'])
    expect(wrapper!.findAll('a').map((a) => a.attributes('href'))).toEqual(['/tags/t1', '/tags/t2'])
    expect(wrapper!.get('[data-testid="add-tag-button"]').text()).toBe('Add tag')
  })

  it('shows nothing at all when there are no tags and the person may not change them', async () => {
    await open({}, [], true)

    expect(wrapper!.find('[role="list"]').exists()).toBe(false)
  })

  it('shows pills without a remove button, and no add button, when the person may not change them', async () => {
    await open({}, [{ id: 't1', name: 'Work' }], true)

    expect(pillNames()).toEqual(['Work'])
    expect(wrapper!.find('button').exists()).toBe(false)
  })

  it('removes a tag when its remove button is pressed', async () => {
    const { server } = await open({}, [{ id: 't1', name: 'Work' }])

    await wrapper!.get('[aria-label="Remove tag Work"]').trigger('click')
    await flushPromises()

    expect(pillNames()).toEqual([])
    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/Target/tags', body: { remove: ['t1'] } },
    ])
  })

  it('offers the workspace’s tags and a way to create a new one, filtered by what is typed', async () => {
    await open({ tags: { Other: [{ id: 't1', name: 'Work' }] } }, [])
    await openDialog()

    await type('Wo')
    // Both: the existing tag it matches, and the option to make a new one with exactly what was typed.
    expect(optionNames()).toEqual(['Create tag “Wo”', 'Work'])

    await type('Work')
    // Typed in full: only the existing tag, since making a new one would just be a duplicate.
    expect(optionNames()).toEqual(['Work'])

    await type('Travel')
    expect(optionNames()).toEqual(['Create tag “Travel”'])
  })

  it('puts a tag on the page with a press and takes it off with another, and stays open', async () => {
    const { server } = await open({ tags: { Other: [{ id: 't1', name: 'Work' }] } }, [])
    await openDialog()
    expect(checked()).toEqual([])

    await choose('Work')
    expect(checked()).toEqual(['Work'])
    expect(pillNames()).toEqual(['Work'])

    await choose('Work')
    expect(checked()).toEqual([])
    expect(pillNames()).toEqual([])
    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/Target/tags', body: { add: ['Work'] } },
      { method: 'POST', path: '/api/pages/Target/tags', body: { remove: ['t1'] } },
    ])
  })

  it('shows a check mark at once, before the server has answered', async () => {
    const { server } = await open(
      {
        tags: {
          Other: [
            { id: 't1', name: 'Home' },
            { id: 't2', name: 'Work' },
          ],
        },
      },
      [],
    )
    const posts = holdBack(server, (method, path) => method === 'POST' && path.endsWith('/tags'))
    await openDialog()

    await choose('Home')
    await choose('Work')
    await choose('Home')
    expect(checked()).toEqual(['Work'])
    expect(pillNames()).toEqual([])

    // The answers come one by one, and none of them brings an older state back.
    while (posts.count() > 0) {
      await posts.releaseNext()
      expect(checked()).toEqual(['Work'])
    }
    expect(pillNames()).toEqual(['Work'])
  })

  it('adds a new tag by typing a name and pressing Enter, and has the field ready for the next', async () => {
    const { server } = await open({}, [])
    await openDialog()

    await type('Travel')
    await press('Enter')

    expect(server.writes()).toEqual([
      { method: 'POST', path: '/api/pages/Target/tags', body: { add: ['Travel'] } },
    ])
    expect(pillNames()).toEqual(['Travel'])
    expect(field().value).toBe('')
    expect(checked()).toEqual(['Travel'])
  })

  it('closes with Escape, keeping what was there before, and gives the focus back to "Add tag"', async () => {
    await open({}, [{ id: 't1', name: 'Work' }])
    await openDialog()

    await press('Escape')

    expect(dialog()).toBeNull()
    expect(pillNames()).toEqual(['Work'])
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(wrapper!.get('[data-testid="add-tag-button"]').element),
    )
  })

  it('closes when the page can no longer be changed, and stays closed when it can be again', async () => {
    const readOnly = ref(false)
    await open({}, [], readOnly)
    await openDialog()
    expect(dialog()).not.toBeNull()

    readOnly.value = true
    await flushPromises()
    readOnly.value = false
    await flushPromises()

    expect(dialog()).toBeNull()
  })

  it('reads the tags again when the tab comes back, so a tag added since is found', async () => {
    // The page opened with no tags; one was added elsewhere since (another tab, or the import).
    await open({ tags: { Target: [{ id: 't1', name: 'Work' }] } }, [])
    expect(pillNames()).toEqual([])

    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
    document.dispatchEvent(new Event('visibilitychange'))
    await flushPromises()

    expect(pillNames()).toEqual(['Work'])
  })

  it('is not asked again while the tab is hidden', async () => {
    const { server } = await open({ tags: { Target: [{ id: 't1', name: 'Work' }] } }, [])
    const readsBefore = server.writes().length

    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true })
    document.dispatchEvent(new Event('visibilitychange'))
    await flushPromises()

    expect(pillNames()).toEqual([])
    expect(server.writes().length).toBe(readsBefore)
  })

  // ---- review fixes ----------------------------------------------------------------------------------------------

  it('sends one change at a time, so an older answer can never replace a newer one', async () => {
    const { server } = await open({ tags: { Target: [{ id: 't1', name: 'Work' }] } }, [
      { id: 't1', name: 'Work' },
    ])
    const posts = holdBack(server, (method, path) => method === 'POST' && path.endsWith('/tags'))

    await wrapper!.get('[aria-label="Remove tag Work"]').trigger('click')
    await openDialog()
    await type('Home')
    await press('Enter')

    // The add waits until the remove has been answered.
    expect(posts.count()).toBe(1)
    await posts.releaseNext()
    expect(posts.count()).toBe(1)
    await posts.releaseNext()

    expect(server.writes().map((w) => w.body)).toEqual([{ remove: ['t1'] }, { add: ['Home'] }])
    expect(pillNames()).toEqual(['Home'])
  })

  it('reads the tags again after its own change, never in the middle of one', async () => {
    const { server } = await open({}, [])
    const posts = holdBack(server, (method, path) => method === 'POST' && path.endsWith('/tags'))
    await openDialog()
    await type('Travel')
    await press('Enter')

    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
    document.dispatchEvent(new Event('visibilitychange'))
    await flushPromises()
    const readsWhileHeld = server.fetch.mock.calls.filter(
      ([input]) => String(input) === '/api/pages/Target',
    ).length
    await posts.releaseNext()

    expect(readsWhileHeld).toBe(0)
    expect(pillNames()).toEqual(['Travel'])
  })

  it('reads the tags again when a change fails, and says why', async () => {
    const { server } = await open({ tags: { Target: [{ id: 't1', name: 'Work' }] } }, [])
    server.failNext(409, 'page_in_trash')

    await openDialog()
    await type('Home')
    await press('Enter')

    expect(pillNames()).toEqual(['Work'])
    expect(checked()).toEqual(['Work'])
    expect(useNotificationsStore().notices).toMatchObject([
      { type: 'error', code: 'page_in_trash' },
    ])
  })

  it('starts at the first option again when the text changes, so Enter takes what is now first', async () => {
    const { server } = await open(
      {
        tags: {
          Other: [
            { id: 't1', name: 'Wood' },
            { id: 't2', name: 'Work' },
            { id: 't3', name: 'Workout' },
          ],
        },
      },
      [],
    )
    await openDialog()
    await type('W')
    await press('ArrowDown')
    await press('ArrowDown')
    expect(dialog()!.querySelector('[data-highlighted]')!.textContent!.trim()).toBe('Work')

    // "Work" is still in the list, but what was typed is first again.
    await type('Wo')
    expect(options()).toHaveLength(4)
    await press('Enter')

    expect(server.writes().map((w) => w.body)).toEqual([{ add: ['Wo'] }])
  })

  it('offers to make a tag that differs from one only by its accents, as the server allows', async () => {
    await open({ tags: { Other: [{ id: 't1', name: 'café' }] } }, [])
    await openDialog()
    await type('cafe')

    expect(optionNames()).toEqual(['Create tag “cafe”', 'café'])
  })

  it('focuses the field at once, before the workspace’s tags are read', async () => {
    const { server } = await open({}, [])
    const reads = holdBack(server, (method, path) => method === 'GET' && path.endsWith('/tags'))

    await wrapper!.get('[data-testid="add-tag-button"]').trigger('click')
    await flushPromises()

    expect(reads.count()).toBe(1)
    expect(document.activeElement).toBe(field())
    expect(dialog()!.textContent).toContain('Loading tags…')
    await reads.releaseNext()
    expect(dialog()!.textContent).toContain('There are no tags yet.')
  })

  it('moves the focus to the next pill’s remove button when one is removed, and to "Add tag" after the last', async () => {
    const both = [
      { id: 't1', name: 'Home' },
      { id: 't2', name: 'Work' },
    ]
    await open({ tags: { Target: both } }, both)
    const remove = (name: string) => wrapper!.get(`[aria-label="Remove tag ${name}"]`)

    ;(remove('Home').element as HTMLElement).focus()
    await remove('Home').trigger('click')
    // The button that was clicked is gone; a real browser drops the focus to the page.
    ;(document.activeElement as HTMLElement | null)?.blur()
    await flushPromises()
    expect(document.activeElement).toBe(remove('Work').element)

    await remove('Work').trigger('click')
    ;(document.activeElement as HTMLElement | null)?.blur()
    await flushPromises()
    expect(document.activeElement).toBe(wrapper!.get('[data-testid="add-tag-button"]').element)
  })

  it('leaves Enter to an input method that is composing a word', async () => {
    const { server } = await open({}, [])
    await openDialog()
    await type('とうきょう')

    await press('Enter', { isComposing: true })

    expect(server.writes()).toEqual([])
  })
  it('shows a tag from another device when the server says that tags changed', async () => {
    const { server } = await open({}, [])
    await server.fetch('/api/pages/Target/tags', { method: 'POST', body: '{"add":["Work"]}' })

    useTagsStore().changed()

    await vi.waitFor(() => expect(pillNames()).toEqual(['Work']))
  })

  it('catches up with a change that came in while the page was read', async () => {
    const Later = defineComponent({
      setup: () => {
        useTagsStore().changed()
        return () => h(PageTags, { pageId: 'Target', tags: [], readOnly: false })
      },
    })
    fakeTree({ pages: outline(['Target']), tags: { Target: [{ id: 't1', name: 'Work' }] } })
    wrapper = (await mountAt(Later, '/', 'en', { attach: true })).wrapper

    await vi.waitFor(() => expect(pillNames()).toEqual(['Work']))
  })
})
