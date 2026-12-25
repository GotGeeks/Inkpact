import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { browser } from '../composables/useOidc'
import {
  jsonResponse,
  mountAt,
  providerOnly,
  refused,
  signedOut,
  state,
  stubApi,
  withProvider,
  type Route,
} from '../testing/helpers'
import InvitePage from './InvitePage.vue'

/** An invite taken with a login at the identity provider (run 2.8). */
const goTo = vi.spyOn(browser, 'goTo').mockImplementation(() => {})
beforeEach(() => {
  goTo.mockClear()
  localStorage.clear()
  sessionStorage.clear()
})
afterEach(() => vi.unstubAllGlobals())

const token = 'tok-en_123'.padEnd(43, 'x')
const path = '/api/invites'
const page = `/invite#${token}`
/** Back from the provider, in the tab that the invite was opened in: the address says nothing of its key. */
function back(query: string) {
  sessionStorage.setItem('inkpact.invite', token)
  return `/invite?${query}`
}
const url = 'https://auth.example.org/authorize?state=abc'
const open = {
  state: 'open',
  workspaceName: 'Household',
  invitedBy: 'Jos',
  role: 'editor',
  email: 'anna@example.com',
  hasAccount: false,
  expiresAt: '2026-12-30T10:00:00Z',
}
const details = (body: unknown): Route => ({
  method: 'POST',
  path: `${path}/open`,
  respond: () => jsonResponse(200, body),
})
const starts: Route = {
  method: 'POST',
  path: `${path}/oidc`,
  respond: () => jsonResponse(200, { url }),
}
const both = state({ ...signedOut, ...withProvider })
const only = state({ ...signedOut, ...providerOnly })
const anna = {
  setupRequired: false,
  user: { id: 'u-anna', email: 'anna@example.com', displayName: 'Anna', isAdmin: false },
  ...withProvider,
}
const household = { id: 'w-house', name: 'Household', role: 'editor', createdAt: '2026-01-01' }
const own = { id: 'w-own', name: 'Private', role: 'owner', createdAt: '2026-12-12' }

type Wrapper = Awaited<ReturnType<typeof mountAt>>['wrapper']
const button = (wrapper: Wrapper) => wrapper.find('[data-testid="oidc-sign-up"]')

describe('InvitePage with an identity provider', () => {
  it('offers it next to a password, and sends the names without one', async () => {
    const fetchMock = stubApi([both, details(open), starts])
    const { wrapper } = await mountAt(InvitePage, page)
    expect(wrapper.text()).toContain('No password needed')

    await wrapper.get('#display-name').setValue('Anna')
    await wrapper.get('#password').setValue('typed before she saw the button')
    await wrapper.get('#workspace-name').setValue("Anna's notes")
    expect(button(wrapper).text()).toBe('Continue with Authentik')
    await button(wrapper).trigger('click')
    await flushPromises()

    const call = fetchMock.mock.calls.find(([to]) => to === starts.path)!
    expect(JSON.parse(call[1].body)).toEqual({
      token,
      displayName: 'Anna',
      workspaceName: "Anna's notes",
    })
    expect(goTo).toHaveBeenCalledExactlyOnceWith(url)
  })

  it('has one button and no password when passwords are off', async () => {
    const fetchMock = stubApi([only, details(open), starts])
    const { wrapper } = await mountAt(InvitePage, page)

    expect(wrapper.find('#password').exists()).toBe(false)
    expect(button(wrapper).exists()).toBe(false)
    expect(wrapper.get('button[type="submit"]').text()).toBe('Continue with Authentik')
    await wrapper.get('#display-name').setValue('Anna')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(fetchMock.mock.calls.some(([to]) => to === `${path}/sign-up`)).toBe(false)
    expect(goTo).toHaveBeenCalledExactlyOnceWith(url)
  })

  it('shows nothing of it without a provider', async () => {
    stubApi([state(signedOut), details(open)])
    const { wrapper } = await mountAt(InvitePage, page)

    expect(button(wrapper).exists()).toBe(false)
    expect(wrapper.text()).not.toContain('No password needed')
  })

  it('says under the field what is wrong with a name', async () => {
    stubApi([
      both,
      details(open),
      refused('POST', starts.path, 400, 'display_name_invalid', 'displayName'),
    ])
    const { wrapper } = await mountAt(InvitePage, page)

    await button(wrapper).trigger('click')
    await flushPromises()

    expect(wrapper.get('#display-name').attributes('aria-invalid')).toBe('true')
    expect(goTo).not.toHaveBeenCalled()
    expect(button(wrapper).attributes('disabled')).toBeUndefined()
  })

  it('opens the shared workspace for whoever comes back with an account', async () => {
    const fetchMock = stubApi([
      state(anna),
      {
        method: 'GET',
        path: '/api/workspaces',
        respond: () => jsonResponse(200, [own, household]),
      },
      {
        method: 'GET',
        path: `/api/workspaces/${household.id}/pages`,
        respond: () => jsonResponse(200, { treeVersion: 1, pages: [] }),
      },
      {
        method: 'GET',
        path: `/api/workspaces/${household.id}/trash`,
        respond: () => jsonResponse(200, []),
      },
    ])
    const { router } = await mountAt(InvitePage, back(`oidc=joined&workspace=${household.id}`))

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(localStorage.getItem('inkpact.workspace.u-anna')).toBe(household.id)
    // The used invite is not read: "has been used" would flash by.
    expect(fetchMock.mock.calls.some(([to]) => to === `${path}/open`)).toBe(false)
    expect(sessionStorage.getItem('inkpact.invite')).toBeNull()
  })

  it.each([true, false])(
    'still opens it when the server was away as they came back (key kept: %s)',
    async (kept) => {
      let away = true
      const fetchMock = stubApi([
        {
          method: 'GET',
          path: '/api/auth/state',
          respond: () =>
            away ? jsonResponse(503, { code: 'server_error' }) : jsonResponse(200, anna),
        },
        {
          method: 'GET',
          path: '/api/workspaces',
          respond: () => jsonResponse(200, [own, household]),
        },
        {
          method: 'GET',
          path: `/api/workspaces/${household.id}/pages`,
          respond: () => jsonResponse(200, { treeVersion: 1, pages: [] }),
        },
        {
          method: 'GET',
          path: `/api/workspaces/${household.id}/trash`,
          respond: () => jsonResponse(200, []),
        },
      ])
      const address = back(`oidc=joined&workspace=${household.id}`)
      if (!kept) sessionStorage.clear()
      const { wrapper, router } = await mountAt(InvitePage, address)
      const retry = wrapper.findAll('button').find((b) => b.text() === 'Try again')

      away = false
      await retry!.trigger('click')

      await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
      expect(localStorage.getItem('inkpact.workspace.u-anna')).toBe(household.id)
      expect(fetchMock.mock.calls.some(([to]) => to === `${path}/open`)).toBe(false)
    },
  )

  it('opens nothing for an address that names a workspace the person is not in', async () => {
    stubApi([
      state(anna),
      { method: 'GET', path: '/api/workspaces', respond: () => jsonResponse(200, [own]) },
    ])
    const { router } = await mountAt(InvitePage, back('oidc=joined&workspace=w-other'))

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(localStorage.getItem('inkpact.workspace.u-anna')).toBeNull()
  })

  it('takes "joined" from nobody who is not signed in', async () => {
    stubApi([both, details(open)])
    const { wrapper, router } = await mountAt(InvitePage, back('oidc=joined&workspace=w-house'))

    expect(wrapper.find('[data-testid="invite-sign-up"]').exists()).toBe(true)
    expect(router.currentRoute.value.fullPath).toBe('/invite')
  })

  it.each([
    ['oidc_in_use', 'This login already has an Inkpact account.'],
    ['oidc_cancelled', 'Signing in was cancelled'],
    ['oidc_failed', 'Signing in did not work.'],
    ['oidc_unavailable', 'cannot be reached'],
    ['invite_not_open', 'This invite can no longer be used this way.'],
    ['nonsense', 'Signing in did not work.'],
  ])('says why someone came back without an account: %s', async (code, text) => {
    stubApi([both, details(open)])
    const { wrapper, router } = await mountAt(InvitePage, back(`oidc=${code}`))

    expect(wrapper.get('[data-testid="invite-error"]').text()).toContain(text)
    expect(wrapper.find('[data-testid="invite-sign-up"]').exists()).toBe(true)
    expect(router.currentRoute.value.fullPath).toBe('/invite')
  })

  it.each([
    ['oidc_in_use', 'This login already has an Inkpact account.'],
    ['invite_not_open', 'This invite can no longer be used this way.'],
  ])('says why also when the browser did not keep the key: %s', async (code, text) => {
    stubApi([both])
    const { wrapper } = await mountAt(InvitePage, `/invite?oidc=${code}`)

    expect(wrapper.get('h1').text()).toBe('There is no invite here')
    expect(wrapper.get('[data-testid="invite-error"]').text()).toContain(text)
  })

  it('leaves it to the invite to say that it was used, or that there is an account now', async () => {
    stubApi([both, details({ ...open, hasAccount: true })])
    const account = await mountAt(InvitePage, back('oidc=invite_not_open'))
    expect(account.wrapper.text()).toContain('There is an account for anna@example.com')
    expect(account.wrapper.find('[data-testid="invite-error"]').exists()).toBe(false)

    stubApi([both, details({ ...open, state: 'used' })])
    const used = await mountAt(InvitePage, back('oidc=invite_not_open'))
    expect(used.wrapper.get('h1').text()).toBe('This invite has been used')
  })
})
