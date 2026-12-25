import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { useTreeStore } from '../stores/tree'
import { jsonResponse } from '../testing/helpers'
import { fakeTree, workspace } from '../testing/treeFixtures'
import type { OpenInvite } from './invites'
import WorkspaceSection from './WorkspaceSection.vue'

let wrapper: VueWrapper | null = null

beforeEach(() => localStorage.clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.unstubAllGlobals()
  Reflect.deleteProperty(navigator, 'clipboard')
})

const anna: OpenInvite = {
  id: 'i-anna',
  email: 'anna@example.com',
  role: 'viewer',
  createdAt: '2026-12-10T10:00:00Z',
  expiresAt: '2026-12-17T10:00:00Z',
  invitedBy: 'Jos',
  counts: true,
}

const base = `/api/workspaces/${workspace.id}/invites`

async function section(
  options: {
    role?: 'owner' | 'editor' | 'viewer'
    locale?: 'en' | 'nl'
    isAdmin?: boolean
    invites?: OpenInvite[]
  } = {},
) {
  const server = fakeTree({
    role: options.role ?? 'owner',
    isAdmin: options.isAdmin,
    invites: options.invites,
  })
  const pinia = createPinia()
  setActivePinia(pinia)
  await useAuthStore().load()
  await useTreeStore().init()
  wrapper = mount(WorkspaceSection, {
    global: { plugins: [pinia, createAppI18n(options.locale ?? 'en')] },
    attachTo: document.body,
  })
  await flushPromises()
  return { server, pinia }
}

async function invite(email: string, role: 'editor' | 'viewer' = 'editor') {
  await wrapper!.get('#invite-address').setValue(email)
  await wrapper!.get(`input[name="invite-role"][value="${role}"]`).setValue(true)
  await wrapper!.get('[data-testid="workspace-invites"] form').trigger('submit')
  await flushPromises()
}

const when = (iso: string, locale = 'en') =>
  new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(iso))

const rows = () => wrapper!.findAll('[data-testid="open-invite"]').map((row) => row.text())

describe('Inviting people from the settings', () => {
  it('shows the owner the form and the open invites, never a link', async () => {
    await section({ invites: [anna] })

    expect(wrapper!.get('#invite-someone').text()).toBe('Invite someone')
    expect(rows()).toEqual([expect.stringContaining('anna@example.com')])
    expect(rows()[0]).toContain(`Viewer · expires ${when(anna.expiresAt)} · invited by Jos`)
    expect(wrapper!.find('[data-testid="invite-link"]').exists()).toBe(false)
  })

  it.each(['editor', 'viewer'] as const)('shows a %s no invites', async (role) => {
    const { server } = await section({ role, invites: [anna] })

    expect(wrapper!.find('[data-testid="workspace-invites"]').exists()).toBe(false)
    expect(server.fetch.mock.calls.some(([path]) => String(path) === base)).toBe(false)
  })

  it('says when there are no open invites', async () => {
    await section()

    expect(wrapper!.get('[data-testid="open-invites"]').text()).toContain('No open invites.')
  })

  it('makes an invite link and shows it once, with the address and the date it ends', async () => {
    const { server } = await section()

    await invite('  Anna@Example.com ', 'viewer')

    expect(server.writes()).toEqual([
      { method: 'POST', path: base, body: { email: 'Anna@Example.com', role: 'viewer' } },
    ])
    const link = wrapper!.get('[data-testid="invite-link"]')
    expect((link.get('#invite-link').element as HTMLInputElement).value).toBe(
      `${window.location.origin}/invite#token-i1`,
    )
    expect(link.get('#invite-link').attributes('readonly')).toBeDefined()
    expect(link.text()).toContain('Invite link for Anna@Example.com')
    expect(link.text()).toContain(
      `It works once, for that address only, until ${when('2026-12-19T10:00:00Z')}.`,
    )
    expect(document.activeElement).toBe(link.get('#invite-link').element)
    expect((wrapper!.get('#invite-address').element as HTMLInputElement).value).toBe('')
    expect(rows()).toEqual([expect.stringContaining('anna@example.com')])
  })

  it('puts the link on the address this browser uses, not the one the server saw behind a proxy', async () => {
    await section()

    await invite('anna@example.com')

    const value = (wrapper!.get('#invite-link').element as HTMLInputElement).value
    expect(value).toBe(`${window.location.origin}/invite#token-i1`)
    expect(value).not.toContain('inkpact:8080')
  })

  it('keeps the link it showed when the next invite is refused', async () => {
    const { server } = await section()
    await invite('anna@example.com')

    server.failNext(400, 'email_invalid', 'email')
    await invite('not an address')

    expect((wrapper!.get('#invite-link').element as HTMLInputElement).value).toBe(
      `${window.location.origin}/invite#token-i1`,
    )
    expect(wrapper!.get('#invite-address-error').text()).not.toBe('')
  })

  it('invites as an editor unless the owner picks viewer', async () => {
    const { server } = await section()

    await wrapper!.get('#invite-address').setValue('anna@example.com')
    await wrapper!.get('[data-testid="workspace-invites"] form').trigger('submit')
    await flushPromises()

    expect(server.writes()[0]!.body).toEqual({ email: 'anna@example.com', role: 'editor' })
  })

  it('copies the link', async () => {
    const writeText = vi.fn(() => Promise.resolve())
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    await section()
    await invite('anna@example.com')

    await wrapper!.get('[data-testid="invite-link"] button').trigger('click')
    await flushPromises()

    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/invite#token-i1`)
    expect(wrapper!.get('[data-testid="invite-copied"]').text()).toBe('Copied.')
  })

  it('says to copy the link by hand when the clipboard says no', async () => {
    const writeText = vi.fn(() => Promise.reject(new Error('not allowed')))
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    await section()
    await invite('anna@example.com')

    await wrapper!.get('[data-testid="invite-link"] button').trigger('click')
    await flushPromises()

    expect(wrapper!.get('[data-testid="invite-copied"]').text()).toContain('copy it from there')
  })

  it('tells an owner who is not the administrator who can invite someone new, and says it again under the field', async () => {
    const { server } = await section({ isAdmin: false })
    expect(wrapper!.text()).toContain('needs an invite from the administrator')

    server.failNext(403, 'invite_needs_admin', 'email')
    await invite('new@example.com')

    expect(wrapper!.get('#invite-address-error').text()).toBe(
      'Only the administrator can invite someone who has no account yet.',
    )
    expect(wrapper!.get('#invite-address').attributes('aria-invalid')).toBe('true')
    expect(wrapper!.find('[data-testid="invite-link"]').exists()).toBe(false)
  })

  it('does not tell the administrator about the administrator', async () => {
    await section({ isAdmin: true })

    expect(wrapper!.text()).not.toContain('needs an invite from the administrator')
  })

  it.each([
    ['already_member', 'That person is already in this workspace.'],
    ['invite_self', 'That is your own address: you are already in this workspace.'],
    ['email_invalid', undefined],
  ])('says under the address why %s', async (code, text) => {
    const { server } = await section()
    server.failNext(code === 'email_invalid' ? 400 : 409, code, 'email')

    await invite('anna@example.com')

    const error = wrapper!.get('#invite-address-error').text()
    if (text) expect(error).toBe(text)
    else expect(error).not.toBe('')
  })

  it('says how many invites can be open, as a number in the language', async () => {
    const { server } = await section()
    server.failNext(409, 'too_many_invites')

    await invite('anna@example.com')

    expect(wrapper!.get('[data-testid="workspace-invites"] [role="alert"]').text()).toBe(
      'A workspace can have at most 50 open invites. Revoke one first.',
    )
  })

  it('revokes an invite, says so and puts the focus on the list', async () => {
    const { server } = await section({ invites: [anna] })

    await wrapper!.get('[data-testid="open-invite"] button').trigger('click')
    await flushPromises()

    expect(server.writes()).toEqual([{ method: 'DELETE', path: `${base}/i-anna`, body: {} }])
    expect(rows()).toEqual([])
    expect(wrapper!.get('[data-testid="invites-done"]').text()).toBe(
      'The invite for anna@example.com is revoked: its link no longer works.',
    )
    expect(document.activeElement?.textContent?.trim()).toBe('Open invites')
  })

  it('names the invite on its revoke button for a screen reader', async () => {
    await section({ invites: [anna] })

    expect(wrapper!.get('[data-testid="open-invite"] button').attributes('aria-label')).toBe(
      'Revoke the invite for anna@example.com',
    )
  })

  it('takes the shown link away when its invite is revoked', async () => {
    await section()
    await invite('anna@example.com')

    await wrapper!.get('[data-testid="open-invite"] button').trigger('click')
    await flushPromises()

    expect(wrapper!.find('[data-testid="invite-link"]').exists()).toBe(false)
  })

  it('says so when an invite was used or revoked meanwhile', async () => {
    const { server } = await section({ invites: [anna] })
    server.failNext(404, 'invite_not_found')

    await wrapper!.get('[data-testid="open-invite"] button').trigger('click')
    await flushPromises()

    expect(wrapper!.get('[data-testid="invites-done"]').text()).toBe(
      'That invite was already used or revoked.',
    )
  })

  it('offers to read the open invites again when they could not be read', async () => {
    const { server, pinia } = await section()
    server.setInvites(jsonResponse(500, { code: 'server_error' }))
    wrapper!.unmount()
    wrapper = mount(WorkspaceSection, { global: { plugins: [pinia, createAppI18n('en')] } })
    await flushPromises()
    expect(wrapper.text()).toContain('The open invites could not be loaded.')

    server.setInvites([anna])
    await wrapper.get('[data-testid="open-invites"] button').trigger('click')
    await flushPromises()

    expect(rows()).toEqual([expect.stringContaining('anna@example.com')])
  })

  it('speaks Dutch', async () => {
    await section({ locale: 'nl', invites: [anna], isAdmin: false })

    expect(wrapper!.get('#invite-someone').text()).toBe('Iemand uitnodigen')
    expect(wrapper!.text()).toContain('Lezer: leest pagina')
    expect(rows()[0]).toContain(`Lezer · verloopt ${when(anna.expiresAt, 'nl')}`)
    expect(wrapper!.get('[data-testid="open-invite"] button').text()).toBe('Intrekken')
    expect(wrapper!.text()).toContain('uitnodiging van de beheerder nodig')
  })

  it.each([
    ['en', 'Not active', 'The link opens nothing now'],
    ['nl', 'Niet actief', 'De link opent nu niets'],
  ] as const)('says of an invite that it does not count now, in %s', async (locale, badge, why) => {
    await section({
      locale,
      invites: [anna, { ...anna, id: 'i-bram', email: 'bram@example.com', counts: false }],
    })

    const [first, second] = wrapper!.findAll('[data-testid="open-invite"]')
    expect(first!.find('[data-testid="invite-inactive"]').exists()).toBe(false)
    expect(second!.get('[data-testid="invite-inactive"]').text()).toBe(badge)
    expect(second!.text()).toContain(why)
  })
})
