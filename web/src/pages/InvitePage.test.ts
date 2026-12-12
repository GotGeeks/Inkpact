import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  jsonResponse,
  mountAt,
  refused,
  signedIn,
  signedOut,
  state,
  stubApi,
  type Route,
} from '../testing/helpers'
import InvitePage from './InvitePage.vue'

beforeEach(() => localStorage.clear())
afterEach(() => vi.unstubAllGlobals())

const token = 'tok-en_123'
const path = `/api/invites/${token}`

const open = {
  state: 'open',
  workspaceName: 'Household',
  invitedBy: 'Jos',
  role: 'editor',
  email: 'anna@example.com',
  hasAccount: false,
  expiresAt: '2026-12-19T10:00:00Z',
}
const closed = (which: 'expired' | 'used') => ({
  state: which,
  workspaceName: null,
  invitedBy: null,
  role: null,
  email: null,
  hasAccount: null,
  expiresAt: null,
})

const anna = {
  setupRequired: false,
  user: { id: 'u-anna', email: 'Anna@Example.com', displayName: 'Anna', isAdmin: false },
}
const household = {
  id: 'w-house',
  name: 'Household',
  role: 'editor',
  createdAt: '2026-01-01T00:00:00Z',
}
const own = { id: 'w-own', name: "Anna's notes", role: 'owner', createdAt: '2026-12-12T00:00:00Z' }

const details = (body: unknown): Route => ({
  method: 'GET',
  path,
  respond: () => jsonResponse(200, body),
})

/** What opening the shared workspace reads after joining. */
const workspaceReads: Route[] = [
  { method: 'GET', path: '/api/workspaces', respond: () => jsonResponse(200, [own, household]) },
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
]

type Wrapper = Awaited<ReturnType<typeof mountAt>>['wrapper']
const button = (wrapper: Wrapper, name: string) =>
  wrapper.findAll('button').find((b) => b.text() === name)

async function signUp(wrapper: Wrapper, password = 'a long new passphrase') {
  await wrapper.get('#display-name').setValue('Anna')
  await wrapper.get('#password').setValue(password)
  await wrapper.get('#workspace-name').setValue("Anna's notes")
  await wrapper.get('form').trigger('submit')
  await flushPromises()
}

describe('InvitePage', () => {
  it('says who invites the person where, and offers an account for the invited address', async () => {
    stubApi([state(signedOut), details(open)])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)

    expect(wrapper.get('h1').text()).toBe('You are invited')
    expect(wrapper.text()).toContain(
      'Jos invites you to Household as an editor: you can read and change its pages.',
    )
    const email = wrapper.get('#invite-email')
    expect((email.element as HTMLInputElement).value).toBe('anna@example.com')
    expect(email.attributes('readonly')).toBeDefined()
    expect(email.attributes('autocomplete')).toBe('username')
    expect(wrapper.get('#password').attributes('autocomplete')).toBe('new-password')
    expect(wrapper.text()).toContain('At least 12 characters')
    expect((wrapper.get('#workspace-name').element as HTMLInputElement).value).toBe('Private')
  })

  it('makes the account, signs in and opens the shared workspace', async () => {
    let joined = false
    const fetchMock = stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => jsonResponse(200, joined ? anna : signedOut),
      },
      details(open),
      {
        method: 'POST',
        path: `${path}/sign-up`,
        respond: () => {
          joined = true
          return jsonResponse(200, { workspaceId: household.id })
        },
      },
      ...workspaceReads,
    ])
    const { wrapper, router } = await mountAt(InvitePage, `/invite/${token}`)

    await signUp(wrapper)

    const request = fetchMock.mock.calls.find(([url]) => url === `${path}/sign-up`)!
    expect(JSON.parse(request[1].body)).toEqual({
      displayName: 'Anna',
      password: 'a long new passphrase',
      workspaceName: "Anna's notes",
    })
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(localStorage.getItem('inkpact.workspace.u-anna')).toBe(household.id)
  })

  it('says under the field what is wrong with it, and empties the password', async () => {
    stubApi([
      state(signedOut),
      details(open),
      refused('POST', `${path}/sign-up`, 400, 'password_too_short', 'password'),
    ])
    const { wrapper, router } = await mountAt(InvitePage, `/invite/${token}`)

    await signUp(wrapper, 'short')

    expect(wrapper.get('#password-error').text()).toBe('The password needs at least 12 characters.')
    expect((wrapper.get('#password').element as HTMLInputElement).value).toBe('')
    expect(router.currentRoute.value.name).toBe('invite')
  })

  it('reads the invite again when it was used meanwhile, and says so', async () => {
    let used = false
    stubApi([
      state(signedOut),
      { method: 'GET', path, respond: () => jsonResponse(200, used ? closed('used') : open) },
      {
        method: 'POST',
        path: `${path}/sign-up`,
        respond: () => {
          used = true
          return jsonResponse(409, { code: 'invite_not_open' })
        },
      },
    ])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)

    await signUp(wrapper)

    expect(wrapper.get('h1').text()).toBe('This invite has been used')
    expect(wrapper.find('form').exists()).toBe(false)
  })

  it('offers to sign in, without an error, when the address got an account meanwhile', async () => {
    let taken = false
    stubApi([
      state(signedOut),
      {
        method: 'GET',
        path,
        respond: () => jsonResponse(200, { ...open, hasAccount: taken }),
      },
      {
        method: 'POST',
        path: `${path}/sign-up`,
        respond: () => {
          taken = true
          return jsonResponse(409, { code: 'invite_not_open' })
        },
      },
    ])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)

    await signUp(wrapper)

    expect(button(wrapper, 'Sign in to accept')).toBeDefined()
    expect(wrapper.find('[data-testid="invite-error"]').exists()).toBe(false)
  })

  it('says why an invite that is still open cannot be taken', async () => {
    stubApi([
      state(signedOut),
      details(open),
      refused('POST', `${path}/sign-up`, 409, 'invite_not_open'),
    ])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)

    await signUp(wrapper)

    expect(wrapper.get('[data-testid="invite-error"]').text()).toContain(
      'This invite can no longer be used this way.',
    )
  })

  it('sends someone with an account to sign in, and back to the invite', async () => {
    stubApi([state(signedOut), details({ ...open, hasAccount: true })])
    const { wrapper, router } = await mountAt(InvitePage, `/invite/${token}`)

    expect(wrapper.text()).toContain('There is an account for anna@example.com.')
    expect(wrapper.find('form').exists()).toBe(false)
    await button(wrapper, 'Sign in to accept')!.trigger('click')
    await flushPromises()

    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'))
    expect(router.currentRoute.value.query.redirect).toBe(`/invite/${token}`)
  })

  it('lets the invited account join, whatever case its address is in', async () => {
    const fetchMock = stubApi([
      state(anna),
      details({ ...open, hasAccount: true }),
      {
        method: 'POST',
        path: `${path}/accept`,
        respond: () => jsonResponse(200, { workspaceId: household.id }),
      },
      ...workspaceReads,
    ])
    const { wrapper, router } = await mountAt(InvitePage, `/invite/${token}`)

    expect(wrapper.text()).toContain('You are signed in as Anna@Example.com.')
    await button(wrapper, 'Join Household')!.trigger('click')
    await flushPromises()

    expect(fetchMock.mock.calls.some(([url]) => url === `${path}/accept`)).toBe(true)
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('home'))
    expect(localStorage.getItem('inkpact.workspace.u-anna')).toBe(household.id)
  })

  it('says what went wrong when joining is refused', async () => {
    stubApi([
      state(anna),
      details({ ...open, hasAccount: true }),
      refused('POST', `${path}/accept`, 403, 'invite_other_account'),
    ])
    const { wrapper, router } = await mountAt(InvitePage, `/invite/${token}`)

    await button(wrapper, 'Join Household')!.trigger('click')
    await flushPromises()

    expect(wrapper.get('[data-testid="invite-error"]').text()).toBe(
      'This invite is for another email address.',
    )
    expect(router.currentRoute.value.name).toBe('invite')
  })

  it('tells someone signed in as another account which address it is for, and signs them out to go on', async () => {
    let out = false
    const fetchMock = stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => jsonResponse(200, out ? signedOut : signedIn),
      },
      details(open),
      {
        method: 'POST',
        path: '/api/auth/logout',
        respond: () => {
          out = true
          return jsonResponse(204)
        },
      },
    ])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)

    expect(wrapper.get('[data-testid="invite-other-account"]').text()).toContain(
      'This invite is for anna@example.com, and you are signed in as jos@example.com.',
    )
    expect(button(wrapper, 'Join Household')).toBeUndefined()
    await button(wrapper, 'Sign out')!.trigger('click')
    await flushPromises()

    expect(fetchMock.mock.calls.some(([url]) => url === '/api/auth/logout')).toBe(true)
    expect(wrapper.find('#invite-email').exists()).toBe(true)
  })

  it.each([
    ['expired', 'This invite has expired', 'works for seven days'],
    ['used', 'This invite has been used', 'works once'],
  ] as const)('says an invite is %s and to ask for a new one', async (which, title, text) => {
    stubApi([state(signedOut), details(closed(which))])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)

    expect(wrapper.get('h1').text()).toBe(title)
    expect(wrapper.text()).toContain(text)
    expect(wrapper.text()).toMatch(/ask the person who invited you/i)
    expect(wrapper.find('form').exists()).toBe(false)
    expect(wrapper.get('[data-testid="invite-to-app"]').text()).toBe('Go to Inkpact')
  })

  it('says a link that does not work does not, the same for every reason', async () => {
    stubApi([state(signedIn), refused('GET', path, 404, 'invite_not_found')])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)

    expect(wrapper.get('h1').text()).toBe('This invite link does not work')
    expect(wrapper.text()).toContain('withdrawn')
    expect(button(wrapper, 'Sign out')).toBeUndefined()
  })

  it('offers to try again when the invite could not be read', async () => {
    let fail = true
    stubApi([
      state(signedOut),
      {
        method: 'GET',
        path,
        respond: () =>
          fail ? jsonResponse(500, { code: 'server_error' }) : jsonResponse(200, open),
      },
    ])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`)
    expect(wrapper.get('[role="alert"]').text()).not.toBe('')

    fail = false
    await button(wrapper, 'Try again')!.trigger('click')
    await flushPromises()

    expect(wrapper.find('#invite-email').exists()).toBe(true)
  })

  it('speaks Dutch', async () => {
    stubApi([state(signedOut), details({ ...open, role: 'viewer' })])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`, 'nl')

    expect(wrapper.get('h1').text()).toBe('Je bent uitgenodigd')
    expect(wrapper.text()).toContain(
      'Jos nodigt je uit voor Household als lezer: je kunt de pagina',
    )
    expect(wrapper.get('button[type="submit"]').text()).toBe('Account aanmaken en meedoen')
  })

  it('says in Dutch that an invite has expired', async () => {
    stubApi([state(signedOut), details(closed('expired'))])
    const { wrapper } = await mountAt(InvitePage, `/invite/${token}`, 'nl')

    expect(wrapper.get('h1').text()).toBe('Deze uitnodiging is verlopen')
    expect(wrapper.get('[data-testid="invite-to-app"]').text()).toBe('Naar Inkpact')
  })
})
