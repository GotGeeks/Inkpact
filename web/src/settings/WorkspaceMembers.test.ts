import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { createAppI18n } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { useTreeStore } from '../stores/tree'
import { jsonResponse } from '../testing/helpers'
import {
  fakeTree,
  memberJos,
  workspace,
  type FakeTree,
  type OtherWorkspace,
} from '../testing/treeFixtures'
import type { Member } from './members'
import WorkspaceSection from './WorkspaceSection.vue'

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
  document.body.innerHTML = ''
})

const anna: Member = {
  userId: 'u2',
  displayName: 'Anna',
  email: 'anna@example.com',
  role: 'editor',
  joinedAt: '2026-11-20T09:00:00Z',
  you: false,
}
const bram: Member = {
  userId: 'u3',
  displayName: 'Bram',
  email: 'bram@example.com',
  role: 'viewer',
  joinedAt: '2026-11-21T09:00:00Z',
  you: false,
}

async function section(
  options: {
    role?: 'owner' | 'editor' | 'viewer'
    members?: Member[]
    locale?: 'en' | 'nl'
    otherWorkspaces?: OtherWorkspace[]
    /** What reading the members answers instead of the list. */
    membersAnswer?: Response
  } = {},
): Promise<{ server: FakeTree; router: Router }> {
  const role = options.role ?? 'owner'
  const server = fakeTree({
    role,
    members: options.members ?? [memberJos(role), anna, bram],
    otherWorkspaces: options.otherWorkspaces,
  })
  if (options.membersAnswer) server.setMembers(options.membersAnswer)
  const pinia = createPinia()
  setActivePinia(pinia)
  await useAuthStore().load()
  await useTreeStore().init()
  // Its own workspace opens first when the person has one; these tests are about the shared one.
  await useTreeStore().select(workspace.id)
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/settings', name: 'settings', component: { template: '<div />' } },
    ],
  })
  await router.push('/settings')
  wrapper = mount(WorkspaceSection, {
    global: { plugins: [pinia, router, createAppI18n(options.locale ?? 'en')] },
    attachTo: document.body,
  })
  await flushPromises()
  return { server, router }
}

const rows = () => wrapper!.findAll('[data-testid="member"]')
const rowOf = (name: string) => rows().find((row) => row.text().startsWith(name))!
const status = () => wrapper!.get('[data-testid="members-done"]').text()
const roleButton = (name: string) => rowOf(name).get('[data-testid="member-role"]')
const removeButton = (name: string) => rowOf(name).get(`button[aria-label="Remove ${name}"]`)

/** Opens a member's role menu from the keyboard, as the switcher's tests do, and picks a role. */
async function chooseRole(name: string, role: 'Editor' | 'Viewer') {
  const trigger = roleButton(name)
  ;(trigger.element as HTMLElement).focus()
  await trigger.trigger('keydown', { key: 'ArrowDown' })
  await flushPromises()
  const items = [...document.body.querySelectorAll<HTMLElement>('[role="menuitemradio"]')]
  items.find((item) => item.textContent?.trim() === role)!.click()
  await flushPromises()
}

describe('WorkspaceMembers', () => {
  it('lists the members with their address, role and when they joined, and which one is you', async () => {
    await section()

    expect(rows().map((row) => row.get('p').text())).toEqual(['Jos you', 'Anna', 'Bram'])
    expect(rowOf('Anna').text()).toContain('anna@example.com')
    expect(rowOf('Anna').text()).toContain('Editor · joined Nov 20, 2026')
    expect(rowOf('Jos').text()).toContain('Owner · joined')
  })

  it('gives the owner a role menu and "Remove" for everyone but themselves', async () => {
    await section()

    expect(rowOf('Jos').find('button').exists()).toBe(false)
    expect(roleButton('Anna').text()).toBe('Role of Anna Editor')
    expect(roleButton('Anna').attributes('aria-haspopup')).toBe('menu')
    expect(roleButton('Bram').text()).toBe('Role of Bram Viewer')
    expect(removeButton('Anna').text()).toBe('Remove')
    expect(wrapper!.find('#leave-workspace').exists()).toBe(false)
  })

  it('changes a role and says what the member may do now', async () => {
    const { server } = await section()

    await chooseRole('Anna', 'Viewer')

    expect(server.writes()).toEqual([
      {
        method: 'PATCH',
        path: `/api/workspaces/${workspace.id}/members/u2`,
        body: { role: 'viewer' },
      },
    ])
    expect(status()).toBe('Anna can now only read the pages.')
    expect(roleButton('Anna').text()).toBe('Role of Anna Viewer')

    await chooseRole('Bram', 'Editor')
    expect(status()).toBe('Bram can now read and change the pages.')
  })

  it('changes nothing when the role chosen is the one the member has', async () => {
    const { server } = await section()

    await chooseRole('Anna', 'Editor')

    expect(server.writes()).toEqual([])
  })

  it('puts the menu back on the role the member has when the change is refused', async () => {
    const { server } = await section()
    server.failNext(400, 'member_role_invalid', 'role')

    await chooseRole('Anna', 'Viewer')

    expect(wrapper!.get('[role="alert"]').text()).toBe('Choose editor or viewer.')
    expect(roleButton('Anna').text()).toBe('Role of Anna Editor')
  })

  it('asks before removing, and takes the focus back on cancel', async () => {
    const { server } = await section()

    await removeButton('Anna').trigger('click')
    await flushPromises()

    const question = rowOf('Anna').get('[role="group"]')
    expect(question.text()).toContain('Remove Anna from this workspace?')
    expect(document.activeElement?.id).toBe('confirm-remove-u2')

    await question.findAll('button')[1]!.trigger('click')
    await flushPromises()

    expect(rowOf('Anna').find('[role="group"]').exists()).toBe(false)
    expect(document.activeElement?.id).toBe('remove-u2')
    expect(server.writes()).toEqual([])
  })

  it('removes a member after the confirmation, and puts the focus on the list', async () => {
    const { server } = await section()

    await removeButton('Anna').trigger('click')
    await flushPromises()
    await rowOf('Anna').get('[role="group"] button').trigger('click')
    await flushPromises()

    expect(server.writes()).toEqual([
      { method: 'DELETE', path: `/api/workspaces/${workspace.id}/members/u2`, body: {} },
    ])
    expect(status()).toBe('Anna is no longer in this workspace.')
    expect(rows().map((row) => row.get('p').text())).toEqual(['Jos you', 'Bram'])
    expect(document.activeElement?.textContent?.trim()).toBe('Members')
  })

  it('says so when the member had gone already', async () => {
    const { server } = await section()
    server.failNext(404, 'member_not_found')

    await removeButton('Anna').trigger('click')
    await flushPromises()
    await rowOf('Anna').get('[role="group"] button').trigger('click')
    await flushPromises()

    expect(status()).toBe('That person had left the workspace already.')
  })

  it.each(['editor', 'viewer'] as const)(
    'shows an %s the members without menus or "Remove"',
    async (role) => {
      await section({ role })

      expect(rows()).toHaveLength(3)
      expect(wrapper!.find('[data-testid="member"] button').exists()).toBe(false)
      expect(wrapper!.get('#leave-workspace').text()).toBe('Leave this workspace')
    },
  )

  it('lets a member leave after a confirmation, and then opens their own workspace', async () => {
    const own = {
      id: 'w2',
      name: 'Mine',
      role: 'owner' as const,
      createdAt: '2026-03-01T00:00:00Z',
    }
    const { server, router } = await section({
      role: 'editor',
      otherWorkspaces: [{ summary: own }],
    })

    await wrapper!.get('#leave-workspace').trigger('click')
    await flushPromises()
    expect(wrapper!.get('[role="group"]').text()).toContain('Leave Private?')
    expect(document.activeElement?.id).toBe('confirm-leave')
    await wrapper!.get('[role="group"] button').trigger('click')
    await flushPromises()

    expect(server.writes()).toEqual([
      { method: 'DELETE', path: `/api/workspaces/${workspace.id}/members/u1`, body: {} },
    ])
    expect(useTreeStore().workspaces.map((item) => item.id)).toEqual(['w2'])
    expect(useTreeStore().workspace?.id).toBe('w2')
    expect(router.currentRoute.value.name).toBe('home')
  })

  it('goes on as if it worked when the person had left already, in another tab or by removal', async () => {
    const { server, router } = await section({ role: 'editor' })
    // The server answers a workspace the person is not in like any other: 404, before it looks for the member.
    server.failNext(404, 'not_found')

    await wrapper!.get('#leave-workspace').trigger('click')
    await flushPromises()
    await wrapper!.get('[role="group"] button').trigger('click')
    await flushPromises()

    expect(wrapper!.find('[role="alert"]').exists()).toBe(false)
    expect(router.currentRoute.value.name).toBe('home')
  })

  it('stays in the workspace and says why when leaving is refused', async () => {
    const { server, router } = await section({ role: 'editor' })
    server.failNext(409, 'owner_cannot_leave')

    await wrapper!.get('#leave-workspace').trigger('click')
    await flushPromises()
    await wrapper!.get('[role="group"] button').trigger('click')
    await flushPromises()

    expect(wrapper!.get('[role="alert"]').text()).toBe('The owner cannot leave the workspace.')
    expect(useTreeStore().workspace?.id).toBe(workspace.id)
    expect(router.currentRoute.value.name).toBe('settings')
  })

  const handOverButton = (name: string) =>
    rowOf(name).get(`button[aria-label="Hand over to ${name}"]`)

  it('hands the workspace over after a confirmation: the owner is an editor from then on', async () => {
    const { server } = await section()

    await handOverButton('Bram').trigger('click')
    await flushPromises()
    expect(document.activeElement?.id).toBe('confirm-hand-over-u3')
    expect(document.activeElement?.textContent).toContain('Hand “Private” over to Bram?')
    // Only one question at a time, and removing is still the other button.
    expect(removeButton('Bram').text()).toBe('Remove')
    await rowOf('Bram').get('[role="group"] button').trigger('click')
    await flushPromises()

    expect(server.writes()).toEqual([
      { method: 'POST', path: `/api/workspaces/${workspace.id}/owner`, body: { userId: 'u3' } },
    ])
    expect(status()).toBe('Bram is the owner now, and you are an editor.')
    expect(document.activeElement?.textContent?.trim()).toBe('Members')
    expect(rowOf('Bram').text()).toContain('Owner · joined')
    expect(useTreeStore().workspace?.role).toBe('editor')
    expect(wrapper!.find('[data-testid="member-role"]').exists()).toBe(false)
    expect(wrapper!.get('#leave-workspace').text()).toBe('Leave this workspace')
    expect(wrapper!.find('[data-testid="delete-workspace"]').exists()).toBe(false)
  })

  it('gives the focus back when it is not handed over', async () => {
    const { server } = await section()

    await handOverButton('Anna').trigger('click')
    await flushPromises()
    await rowOf('Anna').findAll('[role="group"] button')[1]!.trigger('click')
    await flushPromises()

    expect(document.activeElement?.id).toBe('hand-over-u2')
    expect(server.writes()).toEqual([])
  })

  it.each([
    ['last_workspace', 'This is the only workspace you own. Make another one first.'],
    ['member_blocked', "This person's account is blocked, so they cannot own a workspace."],
  ])('says why a handover is refused: %s', async (code, text) => {
    const { server } = await section()
    server.failNext(409, code)

    await handOverButton('Anna').trigger('click')
    await flushPromises()
    await rowOf('Anna').get('[role="group"] button').trigger('click')
    await flushPromises()

    expect(wrapper!.get('[role="alert"]').text()).toBe(text)
    expect(useTreeStore().workspace?.role).toBe('owner')
  })

  it('offers to read the list again when it could not be read', async () => {
    const { server } = await section({ membersAnswer: jsonResponse(500, { code: 'server_error' }) })
    const alert = () => wrapper!.get('[data-testid="workspace-members"] [role="alert"]')
    expect(alert().text()).toContain('The members could not be read.')

    server.setMembers([memberJos()])
    await alert().get('button').trigger('click')
    await flushPromises()

    expect(rows()).toHaveLength(1)
  })

  it('speaks Dutch', async () => {
    await section({ locale: 'nl', role: 'viewer' })

    expect(wrapper!.get('[data-testid="workspace-members"] h3').text()).toBe('Leden')
    expect(rowOf('Anna').text()).toContain('Bewerker · lid sinds')
    expect(rowOf('Jos').text()).toContain('jij')
    expect(wrapper!.get('#leave-workspace').text()).toBe('Deze werkruimte verlaten')
  })
})
