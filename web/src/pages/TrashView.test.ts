import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { RouterView } from 'vue-router'
import NoticeToaster from '../layout/NoticeToaster.vue'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline } from '../testing/treeFixtures'
import type { PageNode, WorkspaceSummary } from '../tree/types'

const NOW = Date.parse('2026-12-24T12:00:00Z')
const DAY = 24 * 60 * 60 * 1000

let wrapper: VueWrapper | null = null
beforeEach(() => {
  localStorage.clear()
  // Only the clock: the timers of the app and of the tests go on as they are.
  vi.useFakeTimers({ toFake: ['Date'], now: NOW })
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

/** A page in the trash that goes in so many days, with so many pages in it. */
const trashed = (title: string, days: number | null = 12, below = 0): PageNode => ({
  ...outline([title])[0]!,
  deletedAt: '2026-12-06T10:00:00Z',
  ...(days === null ? {} : { deletesAt: new Date(NOW + days * DAY).toISOString() }),
  pagesBelow: below,
})

async function open(
  trash: PageNode[],
  options: { role?: WorkspaceSummary['role']; locale?: 'en' | 'nl' } = {},
) {
  const server = fakeTree({ pages: [], trash, role: options.role })
  const mounted = await mountAt(RouterView, '/trash', options.locale, { attach: true })
  wrapper = mounted.wrapper
  await useTreeStore().init()
  await flushPromises()
  return server
}

/** The trash itself: around it, the shell says things of its own (no storage in this environment). */
const main = () => wrapper!.get('main section:has(h1)')
const lines = () => wrapper!.findAll('[data-testid="trash-list"] li').map((line) => line.text())
const buttons = () =>
  main()
    .findAll('button')
    .map((button) => button.text())
const dialog = () => document.querySelector<HTMLElement>('[data-testid="delete-for-good-dialog"]')
const inDialog = (name: string) =>
  [...dialog()!.querySelectorAll('button')].find((button) => button.textContent!.trim() === name)!
async function press(name: string) {
  await main()
    .findAll('button')
    .find((button) => button.attributes('aria-label') === name || button.text() === name)!
    .trigger('click')
  await flushPromises()
}
const deletions = (server: ReturnType<typeof fakeTree>) =>
  server.writes().map(({ method, path }) => `${method} ${path}`)

describe('when a page in the trash goes', () => {
  it.each([
    [12, 'Deleted for good in 12 days'],
    // The part of a day that is left counts: it does not go before that.
    [11.2, 'Deleted for good in 12 days'],
    [1, 'Deleted for good in 1 day'],
    [0.5, 'Deleted for good in 1 day'],
    // Its day has come, and the server looks once a day.
    [0, 'Deleted for good within a day'],
    [-0.7, 'Deleted for good within a day'],
  ])('says so for each page: %s days', async (days, text) => {
    await open([trashed('Old', days)])

    expect(lines()[0]).toContain(text)
    expect(main().text()).toContain('is deleted for good on its day')
  })

  it('says it in Dutch for someone who chose Dutch', async () => {
    await open([trashed('Oud', 12, 3)], { locale: 'nl' })

    expect(lines()[0]).toContain('Wordt over 12 dagen definitief verwijderd')
    expect(lines()[0]).toContain('3 pagina’s erin')
  })

  it('says that pages stay when the server is set to keep them', async () => {
    await open([trashed('Old', null)])

    expect(main().text()).toContain('Pages stay here until the owner of the workspace deletes them')
    expect(main().text()).not.toContain('Deleted for good')
    expect(main().text()).not.toContain('on its day')
  })

  it('says how many pages are below one, and nothing when there are none', async () => {
    await open([trashed('Notebook', 12, 1234), trashed('Single')])

    expect(lines()[0]).toContain('1,234 pages in it')
    expect(lines()[1]).not.toContain('below')
  })

  it('says nothing about it when the trash is empty', async () => {
    await open([])

    expect(main().text()).toContain('The trash is empty.')
    expect(wrapper!.find('[data-testid="trash-rule"]').exists()).toBe(false)
    expect(buttons()).toEqual([])
  })
})

describe('deleting for good before that', () => {
  it.each(['editor', 'viewer'] as const)('is not offered to an %s', async (role) => {
    await open([trashed('Old')], { role })

    expect(buttons()).toEqual(role === 'editor' ? ['Restore'] : [])
    // They do see when it goes.
    expect(lines()[0]).toContain('Deleted for good in 12 days')
  })

  it('asks first, and does nothing when the owner thinks better of it', async () => {
    const server = await open([trashed('Old')])

    await press('Delete now: Old')
    expect(dialog()!.textContent).toContain('Delete “Old” for good?')
    expect(dialog()!.textContent).toContain('It goes for everyone, with its files.')
    // Enter on what has the focus does not delete.
    expect(document.activeElement!.textContent!.trim()).toBe('Cancel')
    inDialog('Cancel').click()
    await flushPromises()

    expect(dialog()).toBeNull()
    expect(deletions(server)).toEqual([])
    expect(lines()).toHaveLength(1)
  })

  it('deletes the page, takes it off the list and says how many went', async () => {
    const server = await open([trashed('Notebook', 12, 311), trashed('Other')])

    await press('Delete now: Notebook')
    expect(dialog()!.textContent).toContain(
      '312 pages go for everyone: this folder and what is in it',
    )
    inDialog('Delete 312 pages').click()
    await vi.waitFor(() => expect(dialog()).toBeNull())

    expect(deletions(server)).toEqual(['DELETE /api/pages/Notebook'])
    expect(lines()).toHaveLength(1)
    expect(useNotificationsStore().notices).toMatchObject([{ type: 'deletedForGood', count: 312 }])
    // Its button is gone, so the focus goes to the same one of the next page, and not to the top of the app.
    await vi.waitFor(() =>
      expect(document.activeElement!.getAttribute('aria-label')).toBe('Delete now: Other'),
    )
  })

  it('gives the focus to the heading when the last page is restored', async () => {
    const server = await open([trashed('Old')])
    const restore = wrapper!.get<HTMLElement>('[aria-label="Restore Old"]')
    restore.element.focus()

    server.setTrash([])
    await restore.trigger('click')
    await vi.waitFor(() => expect(main().text()).toContain('The trash is empty.'))
    await flushPromises()

    expect(document.activeElement!.textContent!.trim()).toBe('Trash')
  })

  it('empties the whole trash, after asking with the number of all its pages', async () => {
    const server = await open([trashed('Notebook', 12, 1311), trashed('Other', null)])

    await press('Empty the trash')
    expect(dialog()!.textContent).toContain('Empty the trash?')
    expect(dialog()!.textContent).toContain('1,313 pages go for everyone')
    inDialog('Delete 1,313 pages').click()
    await vi.waitFor(() => expect(dialog()).toBeNull())

    expect(deletions(server)).toEqual(['DELETE /api/workspaces/w1/trash'])
    expect(main().text()).toContain('The trash is empty.')
    expect(useNotificationsStore().notices).toMatchObject([{ type: 'deletedForGood', count: 1313 }])
  })

  it('counts a page that someone else put in the trash since the list was read', async () => {
    const server = await open([trashed('Old')])
    server.setTrash([trashed('New', 30, 4), trashed('Old')])

    await press('Empty the trash')

    await vi.waitFor(() => expect(dialog()!.textContent).toContain('6 pages go for everyone'))
    expect(lines()).toHaveLength(2)
  })

  it('stays open while it works, says the same number, and sends it once', async () => {
    const server = await open([trashed('Notebook', 12, 311)])
    const real = server.fetch.getMockImplementation()!
    let finish = () => {}
    const held = new Promise<void>((resolve) => (finish = resolve))
    server.fetch.mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method === 'DELETE') await held
      return real(input, init)
    })

    await press('Empty the trash')
    const confirm = inDialog('Delete 312 pages')
    confirm.click()
    await flushPromises()
    confirm.click()
    dialog()!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
    await flushPromises()
    expect(dialog()!.textContent).toContain('312 pages')
    expect(inDialog('Cancel').disabled).toBe(true)

    finish()
    await vi.waitFor(() => expect(dialog()).toBeNull())
    expect(deletions(server)).toHaveLength(1)
  })

  it('says why when it did not work, and shows the trash as it is', async () => {
    const server = await open([trashed('Old')])
    await press('Delete now: Old')
    // Someone restored it meanwhile.
    server.setTrash([])
    server.failNext(409, 'page_not_in_trash')
    inDialog('Delete 1 page').click()
    await vi.waitFor(() => expect(dialog()).toBeNull())

    expect(useNotificationsStore().notices).toMatchObject([
      { type: 'error', code: 'page_not_in_trash' },
    ])
    expect(main().text()).toContain('The trash is empty.')
  })
})

describe('the notice after it', () => {
  it.each([
    [0, 'Nothing was deleted: the trash was empty already.'],
    [1, '1 page was deleted for good.'],
    [1313, '1,313 pages were deleted for good.'],
  ])('is right for %i pages', async (count, text) => {
    fakeTree()
    const mounted = await mountAt(NoticeToaster, '/', 'en', { attach: true })
    wrapper = mounted.wrapper
    useNotificationsStore().post({ type: 'deletedForGood', count })
    await flushPromises()

    expect(document.body.textContent).toContain(text)
  })
})
