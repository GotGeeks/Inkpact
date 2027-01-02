import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError, api, setCsrfToken } from '../api'
import { readOfflineIdentity, writeOfflineIdentity } from '../offline/identity'
import {
  freshInstall,
  jsonResponse,
  ok,
  refused,
  signedIn,
  signedOut,
  state,
  stubApi,
} from '../testing/helpers'
import { useAuthStore } from './auth'

beforeEach(() => setActivePinia(createPinia()))
afterEach(() => vi.unstubAllGlobals())

describe('auth store', () => {
  it('starts unloaded and signed out', () => {
    const auth = useAuthStore()

    expect(auth.loaded).toBe(false)
    expect(auth.user).toBeNull()
  })

  it('loads the state from the server', async () => {
    stubApi([state(signedIn)])
    const auth = useAuthStore()

    await auth.load()

    expect(auth.loaded).toBe(true)
    expect(auth.setupRequired).toBe(false)
    expect(auth.user?.displayName).toBe('Jos')
  })

  it('knows a fresh install needs setup', async () => {
    stubApi([state(freshInstall)])
    const auth = useAuthStore()

    await auth.load()

    expect(auth.setupRequired).toBe(true)
    expect(auth.user).toBeNull()
  })

  it('stays unloaded when the server cannot be reached', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))
    const auth = useAuthStore()

    await expect(auth.load()).rejects.toMatchObject({ code: 'network_error' })
    expect(auth.loaded).toBe(false)
  })

  it('uses the last verified id only as an offline cache partition, never as an authenticated user', () => {
    writeOfflineIdentity('previous-user')
    const auth = useAuthStore()
    auth.enterOffline()
    expect(auth.offline).toBe(true)
    expect(auth.offlineUserId).toBe('previous-user')
    expect(auth.user).toBeNull()
    writeOfflineIdentity(null)
  })

  it('clears the active offline identity when the server confirms the session ended', async () => {
    writeOfflineIdentity('previous-user')
    stubApi([state(signedOut)])
    const auth = useAuthStore()
    await auth.load()
    expect(readOfflineIdentity()).toBeNull()
    expect(auth.user).toBeNull()
  })

  it('logs in with the email and password, then reloads who is signed in', async () => {
    let signedInNow = false
    const fetchMock = stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () =>
          new Response(JSON.stringify(signedInNow ? signedIn : signedOut), { status: 200 }),
      },
      {
        method: 'POST',
        path: '/api/auth/login',
        respond: () => {
          signedInNow = true
          return new Response(null, { status: 204 })
        },
      },
    ])
    const auth = useAuthStore()
    await auth.load()

    await auth.login('jos@example.com', 'secret secret secret')

    expect(JSON.parse(fetchMock.mock.calls[1]![1].body)).toEqual({
      email: 'jos@example.com',
      password: 'secret secret secret',
    })
    expect(auth.user?.email).toBe('jos@example.com')
  })

  it('stays signed out when the login is refused', async () => {
    stubApi([state(signedOut), refused('POST', '/api/auth/login', 401, 'invalid_credentials')])
    const auth = useAuthStore()
    await auth.load()

    const error = await auth.login('jos@example.com', 'wrong').catch((e) => e)

    expect(error).toBeInstanceOf(ApiError)
    expect(error.code).toBe('invalid_credentials')
    expect(auth.user).toBeNull()
  })

  it('sends the whole setup form', async () => {
    const fetchMock = stubApi([state(freshInstall), ok('POST', '/api/auth/setup')])
    const auth = useAuthStore()
    const form = {
      setupCode: 'ABCD2345',
      email: 'jos@example.com',
      displayName: 'Jos',
      password: 'correct horse battery',
      workspaceName: 'Private',
    }

    await auth.setup(form)

    expect(JSON.parse(fetchMock.mock.calls[0]![1].body)).toEqual(form)
  })

  it.each([
    ['logout', '/api/auth/logout'],
    ['logoutEverywhere', '/api/auth/logout-everywhere'],
  ] as const)('%s calls the server and reloads the state', async (action, path) => {
    let signedInNow = true
    stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () =>
          new Response(JSON.stringify(signedInNow ? signedIn : signedOut), { status: 200 }),
      },
      {
        method: 'POST',
        path,
        respond: () => {
          signedInNow = false
          return new Response(null, { status: 204 })
        },
      },
    ])
    const auth = useAuthStore()
    await auth.load()
    expect(auth.user).not.toBeNull()

    await auth[action]()

    expect(auth.user).toBeNull()
  })

  it.each(['logout', 'logoutEverywhere'] as const)(
    '%s clears the local identity even if the follow-up state request fails',
    async (action) => {
      const auth = useAuthStore()
      auth.acceptState({ ...signedIn, csrfToken: null })
      expect(readOfflineIdentity()).toBe(signedIn.user!.id)
      vi.stubGlobal(
        'fetch',
        vi
          .fn()
          .mockResolvedValueOnce(new Response(null, { status: 204 }))
          .mockRejectedValueOnce(new TypeError('network unavailable')),
      )
      await expect(auth[action]()).rejects.toBeInstanceOf(ApiError)
      expect(auth.user).toBeNull()
      expect(readOfflineIdentity()).toBeNull()
    },
  )

  it.each([
    ['logout', (auth: ReturnType<typeof useAuthStore>) => auth.logout()],
    ['logoutEverywhere', (auth: ReturnType<typeof useAuthStore>) => auth.logoutEverywhere()],
    ['deleteAccount', (auth: ReturnType<typeof useAuthStore>) => auth.deleteAccount('secret')],
  ])('%s is signing out from the request on, until someone signs in again', async (_, leave) => {
    const auth = useAuthStore()
    auth.acceptState({ ...signedIn, csrfToken: null })
    let answer!: (response: Response) => void
    vi.stubGlobal(
      'fetch',
      vi
        .fn()
        .mockReturnValueOnce(new Promise<Response>((resolve) => (answer = resolve)))
        .mockImplementation(() => Promise.resolve(jsonResponse(200, signedOut))),
    )
    expect(auth.signingOut).toBe(false)

    const leaving = leave(auth)
    expect(auth.signingOut).toBe(true)
    // A state that was asked for before, and still names the person.
    auth.acceptState({ ...signedIn, csrfToken: null })
    expect(auth.signingOut).toBe(true)

    answer(new Response(null, { status: 204 }))
    await leaving
    expect(auth.signingOut).toBe(true)

    auth.acceptState({ ...signedIn, csrfToken: null })
    expect(auth.signingOut).toBe(false)
  })

  it('is not signing out any more when the server refused', async () => {
    const auth = useAuthStore()
    auth.acceptState({ ...signedIn, csrfToken: null })
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('offline')))

    await expect(auth.logout()).rejects.toMatchObject({ code: 'network_error' })

    expect(auth.user).not.toBeNull()
    expect(auth.signingOut).toBe(false)
  })

  it('leaves the login page to the app when the answer to deleting the account was lost', async () => {
    const auth = useAuthStore()
    auth.acceptState({ ...signedIn, csrfToken: null })
    let lose!: (error: Error) => void
    vi.stubGlobal(
      'fetch',
      vi.fn().mockReturnValue(new Promise<Response>((_, reject) => (lose = reject))),
    )

    const deleting = auth.deleteAccount('secret')
    // What the app hears once the server closed the socket: nobody is signed in any more.
    auth.acceptState({ ...signedOut, csrfToken: null })
    lose(new TypeError('offline'))

    await expect(deleting).rejects.toMatchObject({ code: 'network_error' })
    expect(auth.signingOut).toBe(false)
  })

  it('hands the token of every new state to the API calls', async () => {
    setCsrfToken(null)
    const fetchMock = stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => jsonResponse(200, { ...signedOut, csrfToken: 'fresh-token' }),
      },
      ok('POST', '/api/x'),
    ])
    const auth = useAuthStore()

    await auth.load()
    await api('POST', '/api/x', {})

    expect(fetchMock.mock.calls[1]![1].headers['X-CSRF-Token']).toBe('fresh-token')
  })

  it('replaces the token when the state changes, because it belongs to whoever is signed in', async () => {
    setCsrfToken(null)
    let token = 'token-before-login'
    const fetchMock = stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => jsonResponse(200, { ...signedOut, csrfToken: token }),
      },
      {
        method: 'POST',
        path: '/api/auth/login',
        respond: () => {
          token = 'token-after-login'
          return jsonResponse(204)
        },
      },
      ok('POST', '/api/x'),
    ])
    const auth = useAuthStore()
    await auth.load()

    await auth.login('jos@example.com', 'correct horse battery')
    await api('POST', '/api/x', {})

    const login = fetchMock.mock.calls.find(([path]) => path === '/api/auth/login')!
    expect(login[1].headers['X-CSRF-Token']).toBe('token-before-login')
    const later = fetchMock.mock.calls.find(([path]) => path === '/api/x')!
    expect(later[1].headers['X-CSRF-Token']).toBe('token-after-login')
  })
})
