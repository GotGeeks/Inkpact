import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { createAppI18n } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { useTreeStore } from '../stores/tree'
import { fakeTree, workspace, type OtherWorkspace } from '../testing/treeFixtures'
import WorkspaceSection from './WorkspaceSection.vue'

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
})

async function section(
  role: 'owner' | 'editor' | 'viewer' = 'owner',
  locale: 'en' | 'nl' = 'en',
  otherWorkspaces: OtherWorkspace[] = [],
) {
  const server = fakeTree({ role, otherWorkspaces })
  const pinia = createPinia()
  setActivePinia(pinia)
  await useAuthStore().load()
  await useTreeStore().init()
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/', name: 'home', component: { template: '<div />' } }],
  })
  wrapper = mount(WorkspaceSection, {
    global: { plugins: [pinia, router, createAppI18n(locale)] },
  })
  await flushPromises()
  return { server }
}

async function rename(to: string) {
  await wrapper!.get('#workspace-name').setValue(to)
  await wrapper!.get('form').trigger('submit')
  await flushPromises()
}

describe('WorkspaceSection', () => {
  it('lets the owner rename the workspace, and says it is saved', async () => {
    const { server } = await section()
    expect((wrapper!.get('#workspace-name').element as HTMLInputElement).value).toBe('Private')

    await rename('Home')

    expect(server.writes()).toEqual([
      { method: 'PATCH', path: `/api/workspaces/${workspace.id}`, body: { name: 'Home' } },
    ])
    expect(useTreeStore().workspace?.name).toBe('Home')
    expect(wrapper!.get('[role="status"]').text()).toBe('Saved.')
  })

  it('takes the "Saved." away once the name is changed again', async () => {
    await section()
    await rename('Home')

    await wrapper!.get('#workspace-name').setValue('Home sweet home')

    expect(wrapper!.find('[role="status"]').exists()).toBe(false)
  })

  it('follows a rename made elsewhere, also after a save, but not over what the person is typing', async () => {
    await section()
    await rename('Home')
    const tree = useTreeStore()

    tree.updateWorkspaces([{ ...tree.workspace!, name: 'House' }])
    await flushPromises()
    expect((wrapper!.get('#workspace-name').element as HTMLInputElement).value).toBe('House')

    await wrapper!.get('#workspace-name').setValue('Typing')
    tree.updateWorkspaces([{ ...tree.workspace!, name: 'Cottage' }])
    await flushPromises()
    expect((wrapper!.get('#workspace-name').element as HTMLInputElement).value).toBe('Typing')
  })

  it('says why a name is refused, under the field', async () => {
    const { server } = await section()
    server.failNext(400, 'workspace_name_invalid')

    await rename(' ')

    expect(wrapper!.get('#workspace-name-error').text()).toBe(
      'Enter a name for the workspace, up to 200 characters.',
    )
    expect(useTreeStore().workspace?.name).toBe('Private')
  })

  it.each([
    ['editor', 'You can read and change the pages here. Only the owner can rename the workspace.'],
    ['viewer', 'You can read the pages here. Only the owner can rename the workspace.'],
  ] as const)('shows an %s the name without a form', async (role, text) => {
    await section(role)

    expect(wrapper!.find('form').exists()).toBe(false)
    expect(wrapper!.get('[data-testid="workspace-settings-name"]').text()).toBe('Private')
    expect(wrapper!.text()).toContain(text)
  })

  it('shows the workspace that is open now, after a switch', async () => {
    await section('owner', 'en', [
      {
        summary: { id: 'w2', name: 'Club', role: 'owner', createdAt: '2026-03-01T00:00:00Z' },
      },
    ])

    await useTreeStore().select('w2')
    await flushPromises()

    expect((wrapper!.get('#workspace-name').element as HTMLInputElement).value).toBe('Club')
  })

  it('speaks Dutch', async () => {
    await section('viewer', 'nl')

    expect(wrapper!.get('h2').text()).toBe('Deze werkruimte')
    expect(wrapper!.text()).toContain('Je kunt de pagina')
  })
})
