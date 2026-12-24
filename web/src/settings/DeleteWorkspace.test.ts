import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createAppI18n, type Locale } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import { jsonResponse } from '../testing/helpers'
import { fakeTree, memberJos, outline, workspace } from '../testing/treeFixtures'
import type { Member } from './members'
import WorkspaceSection from './WorkspaceSection.vue'

let wrapper: VueWrapper | null = null
beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  document.body.innerHTML = ''
})

const own = { id: 'w2', name: 'Mine', role: 'owner' as const, createdAt: '2026-03-01T00:00:00Z' }
const member = (userId: string): Member => ({
  ...memberJos('editor'),
  userId,
  displayName: userId,
  you: false,
})

async function section(
  options: Parameters<typeof fakeTree>[0] = {},
  locale: Locale = 'en',
  another = true,
) {
  const [first] = outline(['Old'])
  const server = fakeTree({
    pages: outline(['One', 'Two']),
    trash: [{ ...first!, pagesBelow: 3 }],
    otherWorkspaces: another ? [{ summary: own }] : [],
    ...options,
  })
  const pinia = createPinia()
  setActivePinia(pinia)
  await useAuthStore().load()
  const tree = useTreeStore()
  await tree.init()
  await tree.select(workspace.id)
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/settings', name: 'settings', component: { template: '<div />' } },
    ],
  })
  await router.push('/settings')
  wrapper = mount(WorkspaceSection, {
    global: { plugins: [pinia, router, createAppI18n(locale)] },
    attachTo: document.body,
  })
  await flushPromises()
  return { server, router, tree }
}

const part = () => wrapper!.get('[data-testid="delete-workspace"]')
async function ask() {
  await wrapper!.get('#delete-workspace').trigger('click')
  await flushPromises()
}
async function answer(name: string) {
  await wrapper!.get('#delete-workspace-name').setValue(name)
  await part().get('form').trigger('submit')
  await flushPromises()
}

describe('DeleteWorkspace', () => {
  it('says what goes, and deletes the workspace once its name is typed', async () => {
    const { server, router, tree } = await section({
      members: [memberJos(), member('anna'), member('bram')],
    })

    await ask()
    expect(document.activeElement?.textContent).toContain('Delete “Private” for good?')
    // Two, and one in the trash with three below it.
    expect(wrapper!.get('[data-testid="delete-workspace-pages"]').text()).toContain('6 pages go')
    expect(wrapper!.get('[data-testid="delete-workspace-members"]').text()).toBe(
      '2 other members lose it too.',
    )
    await answer('Private')

    expect(server.writes()).toEqual([
      { method: 'DELETE', path: `/api/workspaces/${workspace.id}`, body: { name: 'Private' } },
    ])
    expect(tree.workspace?.id).toBe('w2')
    expect(router.currentRoute.value.name).toBe('home')
    // What they did themselves, and not that it is suddenly gone.
    expect(useNotificationsStore().notices).toEqual([
      expect.objectContaining({ type: 'workspaceDeleted', name: 'Private' }),
    ])
  })

  it('does not call it empty when its pages could not be read, and reads them again', async () => {
    const { tree } = await section()
    const answer = fetch
    let fails = true
    vi.stubGlobal('fetch', (path: string, init?: RequestInit) =>
      fails && path.endsWith('/pages')
        ? Promise.resolve(jsonResponse(500, { code: 'server_error' }))
        : answer(path, init),
    )
    await tree.select('w2')
    await tree.select(workspace.id)
    await flushPromises()

    await ask()
    const line = () => wrapper!.get('[data-testid="delete-workspace-pages"]').text()
    expect(line()).toContain('All pages in it go')

    fails = false
    await part()
      .findAll('button')
      .find((b) => b.text() === 'Cancel')!
      .trigger('click')
    await ask()
    expect(line()).toContain('6 pages go')
  })

  it('keeps everything when the name is wrong, and says so at the field', async () => {
    const { tree, router } = await section()

    await ask()
    await answer('private')

    expect(document.activeElement?.id).toBe('delete-workspace-name')
    expect(wrapper!.get('#delete-workspace-name-error').text()).toBe(
      'That is not the name of this workspace.',
    )
    expect(tree.workspace?.id).toBe(workspace.id)
    expect(router.currentRoute.value.name).toBe('settings')
    expect(useNotificationsStore().notices).toEqual([])
  })

  it('says why it cannot go now', async () => {
    const { server, tree } = await section()
    await ask()
    server.failNext(409, 'import_in_progress')
    await answer('Private')

    expect(part().get('[role="alert"]').text()).toBe(
      'An import is already running in this workspace. Wait until it has finished.',
    )
    expect(tree.workspace?.id).toBe(workspace.id)
  })

  it('waits for the export that was made first', async () => {
    const { server, tree } = await section()
    await ask()
    server.failNext(409, 'export_in_progress')
    await answer('Private')

    expect(part().get('[role="alert"]').text()).toContain('Wait until the download has finished')
    expect(tree.workspace?.id).toBe(workspace.id)
  })

  it('goes on when the workspace was deleted already, in another tab', async () => {
    const { server, router } = await section()
    await ask()
    server.failNext(404, 'not_found')
    await answer('Private')

    expect(router.currentRoute.value.name).toBe('home')
  })

  it('offers the export first', async () => {
    await section()
    const clicked: string[] = []
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      clicked.push(this.getAttribute('href')!)
    })
    await ask()
    await part()
      .findAll('button')
      .find((b) => b.text() === 'Export everything first')!
      .trigger('click')
    await flushPromises()

    expect(clicked).toEqual([`/api/workspaces/${workspace.id}/export?lang=en`])
  })

  it('gives the focus back after a second thought', async () => {
    const { server } = await section()
    await ask()
    await part()
      .findAll('button')
      .find((b) => b.text() === 'Cancel')!
      .trigger('click')
    await flushPromises()

    expect(document.activeElement?.id).toBe('delete-workspace')
    expect(server.writes()).toEqual([])
  })

  it('says that the last one they own stays, and is not there for anyone else', async () => {
    await section({}, 'en', false)
    expect(part().text()).toContain('This is the only workspace you own. Make another one first.')
    expect(part().find('button').exists()).toBe(false)
    wrapper!.unmount()

    await section({ role: 'editor' })
    expect(wrapper!.find('[data-testid="delete-workspace"]').exists()).toBe(false)
  })

  it('speaks Dutch', async () => {
    await section({}, 'nl')
    await ask()
    expect(part().text()).toContain('“Private” definitief verwijderen?')
    expect(part().text()).toContain('6 pagina’s verdwijnen')
    expect(part().get('button[type="submit"]').text()).toBe('Definitief verwijderen')
  })
})
