import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { RouterView } from 'vue-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useTreeStore } from '../stores/tree'
import { mountAt } from '../testing/helpers'
import { fakeTree, outline, type OtherWorkspace } from '../testing/treeFixtures'

const pages = outline(['Notes', 'Work'])
const club: OtherWorkspace = {
  summary: { id: 'w2', name: 'Club', role: 'viewer', createdAt: '2026-03-01T00:00:00Z' },
  pages: outline(['Agenda']),
}

let wrapper: VueWrapper | null = null

beforeEach(() => {
  localStorage.clear()
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === '(min-width: 48rem)' || query === '(pointer: fine)',
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }))
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function shell(path = '/', locale: 'en' | 'nl' = 'en', others = [club]) {
  const server = fakeTree({ pages, otherWorkspaces: others })
  const mounted = await mountAt(RouterView, path, locale, { attach: true })
  wrapper = mounted.wrapper
  await flushPromises()
  await vi.waitFor(() => expect(wrapper!.find('main').text().length).toBeGreaterThan(0))
  return { server, ...mounted }
}

const treeItems = () =>
  wrapper!.findAll('[role="treeitem"]').map((el) => el.attributes('data-page-id'))

async function openMenu() {
  const trigger = wrapper!.get('[data-testid="workspace-switcher"]')
  ;(trigger.element as HTMLElement).focus()
  await trigger.trigger('keydown', { key: 'ArrowDown' })
  await flushPromises()
}

const menuItems = () => [
  ...document.body.querySelectorAll<HTMLElement>('[role="menuitem"], [role="menuitemradio"]'),
]
const item = (text: string) => menuItems().find((el) => el.textContent?.trim().startsWith(text))!

async function choose(text: string) {
  await openMenu()
  item(text).click()
  await flushPromises()
}

describe('WorkspaceSwitcher', () => {
  it('shows the open workspace and the person’s role in it', async () => {
    await shell()

    const trigger = wrapper!.get('[data-testid="workspace-switcher"]')
    expect(trigger.text()).toContain('Private')
    expect(trigger.text()).toContain('Owner')
    // Named by what it shows, after a word that says what it is (the browser puts spaces between the blocks).
    expect(trigger.attributes('aria-label')).toBeUndefined()
    expect(trigger.text()).toMatch(/^Workspace\s*Private\s*Owner$/)
  })

  it('lists every workspace with its role, the open one checked, and offers a new one', async () => {
    await shell()

    await openMenu()

    const radios = menuItems().filter((el) => el.getAttribute('role') === 'menuitemradio')
    expect(radios.map((el) => el.textContent?.replace(/\s+/g, ''))).toEqual([
      'ClubViewer',
      'PrivateOwner',
    ])
    expect(item('Private').getAttribute('aria-checked')).toBe('true')
    expect(item('Club').getAttribute('aria-checked')).toBe('false')
    expect(item('New workspace')).toBeDefined()
  })

  describe('a workspace that is only shared with the person (run 2.3)', () => {
    const shared: OtherWorkspace = {
      summary: {
        id: 'w3',
        name: 'Aardvark club',
        role: null,
        shared: true,
        createdAt: '2026-04-01T00:00:00Z',
      },
      pages: outline(['Minutes']),
      shares: [{ pageId: 'Minutes', role: 'viewer' }],
    }

    it('lists it after their own, under its own heading, as shared with them', async () => {
      await shell('/', 'en', [club, shared])
      await openMenu()

      const radios = menuItems().filter((el) => el.getAttribute('role') === 'menuitemradio')
      expect(radios.map((el) => el.textContent?.replace(/\s+/g, ''))).toEqual([
        'ClubViewer',
        'PrivateOwner',
        'AardvarkclubSharedwithyou',
      ])
      const headings = [
        ...document.body.querySelectorAll('[data-testid="workspace-shared-heading"]'),
      ]
      expect(headings.map((el) => el.textContent)).toEqual(['Shared with me'])
    })

    it('has no heading when nothing is only shared', async () => {
      await shell()
      await openMenu()

      expect(document.body.querySelector('[data-testid="workspace-shared-heading"]')).toBeNull()
    })

    it('opens it, shows only what is shared, and says it is shared with the person', async () => {
      await shell('/', 'en', [club, shared])

      await choose('Aardvark club')

      await vi.waitFor(() => expect(treeItems()).toEqual(['Minutes']))
      const trigger = wrapper!.get('[data-testid="workspace-switcher"]')
      expect(trigger.text()).toContain('Shared with you')
      expect(wrapper!.findAll('button').map((b) => b.text())).not.toContain('New page')
    })

    it('says it in Dutch', async () => {
      await shell('/', 'nl', [shared])
      await openMenu()

      expect(document.body.textContent).toContain('Met mij gedeeld')
      expect(item('Aardvark club').textContent).toContain('Met jou gedeeld')
    })
  })

  it('opens another workspace: its tree, its favorites and its start page', async () => {
    const { server } = await shell()

    await choose('Club')

    await vi.waitFor(() => expect(treeItems()).toEqual(['Agenda']))
    expect(wrapper!.get('[data-testid="workspace-switcher"]').text()).toContain('Viewer')
    const reads = server.fetch.mock.calls.map(([path]) => String(path))
    expect(reads).toContain('/api/workspaces/w2/favorites')
    expect(reads).toContain('/api/workspaces/w2/recent')
    expect(localStorage.getItem('inkpact.workspace.u1')).toBe('w2')
  })

  it('goes to the start page when a page of the other workspace was open', async () => {
    const { router } = await shell('/p/Notes')

    await choose('Club')

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(useTreeStore().workspace?.id).toBe('w2')
  })

  it('leaves the import screen first, whatever it shows', async () => {
    const { router } = await shell('/import/joplin')

    await choose('Club')

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(useTreeStore().workspace?.id).toBe('w2')
  })

  it('switches nothing when the screen may not be left (an upload that asked, and the person stayed)', async () => {
    const { router } = await shell('/p/Notes')
    router.beforeEach(() => false)

    await choose('Club')

    expect(router.currentRoute.value.name).toBe('page')
    expect(useTreeStore().workspace?.id).toBe('w1')
  })

  it('stays on a screen that belongs to no page, which reads the new workspace', async () => {
    const { router, server } = await shell('/settings/history')
    await vi.waitFor(() =>
      expect(wrapper!.find('[data-testid="history-settings"]').exists()).toBe(true),
    )

    await choose('Club')

    expect(router.currentRoute.value.name).toBe('settingsHistory')
    await vi.waitFor(() =>
      expect(server.fetch.mock.calls.map(([path]) => String(path))).toContain(
        '/api/workspaces/w2/history-policy',
      ),
    )
  })

  it('makes a new workspace from the menu and opens it', async () => {
    const { server } = await shell()

    await choose('New workspace')
    const dialog = () => document.body.querySelector('[data-testid="workspace-new-dialog"]')
    expect(dialog()?.textContent).toContain('You are its owner')
    const field = document.getElementById('new-workspace-name') as HTMLInputElement
    field.value = 'Household'
    field.dispatchEvent(new Event('input'))
    dialog()!.querySelector('form')!.dispatchEvent(new Event('submit'))
    await flushPromises()

    expect(server.writes()).toContainEqual({
      method: 'POST',
      path: '/api/workspaces',
      body: { name: 'Household' },
    })
    await vi.waitFor(() => expect(dialog()).toBeNull())
    expect(wrapper!.get('[data-testid="workspace-name"]').text()).toBe('Household')
    expect(treeItems()).toEqual([])
  })

  it('says why a new workspace was refused, and keeps the dialog open', async () => {
    const { server } = await shell()
    server.failNext(409, 'too_many_workspaces')

    await choose('New workspace')
    const field = document.getElementById('new-workspace-name') as HTMLInputElement
    field.value = 'One more'
    field.dispatchEvent(new Event('input'))
    document.body
      .querySelector('[data-testid="workspace-new-dialog"] form')!
      .dispatchEvent(new Event('submit'))
    await flushPromises()

    expect(document.getElementById('new-workspace-name-error')?.textContent).toBe(
      'You can own at most 50 workspaces.',
    )
    expect(field.getAttribute('aria-invalid')).toBe('true')
    expect(useTreeStore().workspace?.name).toBe('Private')
  })

  it('opens the workspace of a page link from another workspace the person is in', async () => {
    await shell('/p/Agenda')

    await vi.waitFor(() => expect(useTreeStore().workspace?.id).toBe('w2'))
    await vi.waitFor(() => expect(treeItems()).toEqual(['Agenda']))
    await vi.waitFor(() => expect(wrapper!.find('[data-testid="page-title"]').exists()).toBe(true))
  })

  it('speaks Dutch', async () => {
    await shell('/', 'nl')

    await openMenu()

    expect(item('Club').textContent).toContain('Lezer')
    expect(item('Nieuwe werkruimte')).toBeDefined()
    expect(wrapper!.get('[data-testid="workspace-switcher"]').text()).toMatch(
      /^Werkruimte\s*Private\s*Eigenaar$/,
    )
  })
})
