import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, type Router } from 'vue-router'
import { createAppRouter, loginRoute, safeRedirect } from './router'
import { useAuthStore } from './stores/auth'
import { freshInstall, signedIn, signedOut, state, stubApi } from './testing/helpers'

afterEach(() => vi.unstubAllGlobals())

// Where a link goes is what is tested here: the guest view would load the whole editor.
vi.mock('./sharing/GuestView.vue', () => ({ default: { template: '<div />' } }))

describe('loginRoute', () => {
  it('remembers where to come back to', () => {
    expect(loginRoute('/p/abc?x=1')).toEqual({ name: 'login', query: { redirect: '/p/abc?x=1' } })
  })

  it.each([undefined, '', '/'])('has nothing to remember for %s', (from) => {
    expect(loginRoute(from)).toEqual({ name: 'login', query: {} })
  })
})

describe('safeRedirect', () => {
  it.each(['/', '/notes/123', '/notes/123?x=1#top', '/a/b/c'])('allows %s', (value) => {
    expect(safeRedirect(value)).toBe(value)
  })

  it.each([
    '//evil.example',
    '/\\evil.example',
    '/\\/evil.example',
    'https://evil.example',
    'http://evil.example/login',
    'javascript:alert(1)',
    'evil.example',
    '',
    '/login',
    '/login?redirect=/',
    '/setup',
    '/line\nbreak',
    '/tab\there',
    null,
    undefined,
    42,
    ['/a'],
  ])('refuses %j', (value) => {
    expect(safeRedirect(value)).toBeNull()
  })
})

describe('navigation guard', () => {
  let router: Router

  beforeEach(() => {
    setActivePinia(createPinia())
    router = createAppRouter(createMemoryHistory())
  })

  async function go(path: string) {
    await router.push(path)
    return router.currentRoute.value
  }

  it('sends everything to setup on a fresh install', async () => {
    stubApi([state(freshInstall)])

    expect((await go('/')).name).toBe('setup')
    expect((await go('/login')).name).toBe('setup')
    expect((await go('/some/page')).name).toBe('setup')
  })

  it('sends a visitor to the login page and remembers where they wanted to go', async () => {
    stubApi([state(signedOut)])

    const route = await go('/?tab=history')

    expect(route.name).toBe('login')
    expect(route.query.redirect).toBe('/?tab=history')
  })

  it('does not add a redirect for the home page', async () => {
    stubApi([state(signedOut)])

    expect((await go('/')).query).toEqual({})
  })

  it('closes the setup page once an account exists', async () => {
    stubApi([state(signedOut)])

    const route = await go('/setup')

    expect(route.name).toBe('login')
    expect(route.query).toEqual({})
  })

  it('lets a signed-in user in', async () => {
    stubApi([state(signedIn)])

    expect((await go('/')).name).toBe('home')
  })

  it('moves a signed-in user away from login and setup', async () => {
    stubApi([state(signedIn)])

    expect((await go('/login')).name).toBe('home')
    expect((await go('/setup')).name).toBe('home')
  })

  it('opens an invite link for someone signed out and for someone signed in', async () => {
    stubApi([state(signedOut)])
    expect((await go('/invite/a-token')).name).toBe('invite')

    setActivePinia(createPinia())
    router = createAppRouter(createMemoryHistory())
    stubApi([state(signedIn)])
    expect((await go('/invite/a-token')).name).toBe('invite')
  })

  it('opens a share link for everyone, signed out, signed in and even on a fresh install', async () => {
    const link = '/s/5b7e2c1a-0000-4000-8000-0000000000aa/0a1b2c3d-0000-4000-8000-000000000001'
    for (const who of [signedOut, signedIn, freshInstall]) {
      setActivePinia(createPinia())
      router = createAppRouter(createMemoryHistory())
      stubApi([state(who)])
      expect((await go('/s#a-token')).name).toBe('link')
      expect((await go(link)).name).toBe('linkPage')
    }
  })

  it('opens the links in a mail for everyone, and never puts their token in another address', async () => {
    for (const who of [signedOut, signedIn, freshInstall]) {
      setActivePinia(createPinia())
      router = createAppRouter(createMemoryHistory())
      stubApi([state(who)])
      expect((await go('/reset-password#a-token')).name).toBe('resetPassword')
      expect((await go('/confirm-email#a-token')).name).toBe('confirmEmail')
    }

    setActivePinia(createPinia())
    router = createAppRouter(createMemoryHistory())
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.reject(new TypeError('Failed to fetch'))),
    )
    expect((await go('/reset-password#a-token')).name).toBe('resetPassword')
    expect((await go('/confirm-email#a-token')).name).toBe('confirmEmail')
  })

  it('opens the page for a forgotten password for someone who is not signed in', async () => {
    stubApi([state(signedOut)])
    expect((await go('/forgot-password')).name).toBe('forgotPassword')
  })

  it('leaves a share link where it is when the server cannot be reached: it says so itself', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.reject(new TypeError('Failed to fetch'))),
    )
    expect((await go('/s#a-token')).name).toBe('link')
  })

  it.each([
    ['a proxy without its server (502)', () => new Response('Bad Gateway', { status: 502 })],
    [
      'a proxy that lost the route (404)',
      () => new Response('404 page not found', { status: 404 }),
    ],
    ['a server that fails (500)', () => new Response(null, { status: 500 })],
  ])('opens the saved pages behind %s', async (_, respond) => {
    stubApi([{ method: 'GET', path: '/api/auth/state', respond }])

    expect((await go('/p/some-page')).name).toBe('page')
    const elsewhere = await go('/settings')
    expect(elsewhere.name).toBe('offline')
    expect(elsewhere.query.redirect).toBe('/settings')
  })

  it.each([401, 403])('does not open the saved pages for a %i', async (status) => {
    stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => new Response(null, { status }),
      },
    ])

    await expect(go('/p/some-page')).rejects.toMatchObject({ status })
    expect(useAuthStore().offline).toBe(false)
  })

  it('comes back to the invite after signing in', async () => {
    stubApi([state(signedIn)])

    expect((await go('/login?redirect=/invite/a-token')).fullPath).toBe('/invite/a-token')
  })

  it('never follows a redirect to another site', async () => {
    stubApi([state(signedIn)])

    expect((await go('/login?redirect=//evil.example')).name).toBe('home')
    expect((await go('/login?redirect=https://evil.example')).name).toBe('home')
  })

  it('asks the server only once, until something changes', async () => {
    const fetchMock = stubApi([state(signedIn)])

    await go('/')
    await go('/login')
    await go('/')

    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('knows the import page, with and without the id of an import', async () => {
    stubApi([state(signedIn)])

    const bare = await go('/import/joplin')
    expect(bare.name).toBe('import')
    expect(bare.params.importId).toBeUndefined()

    const run = await go('/import/joplin/0198a2b4-7d3e-7c1a-9f00-5d6e7f8a9b0c')
    expect(run.name).toBe('import')
    expect(run.params.importId).toBe('0198a2b4-7d3e-7c1a-9f00-5d6e7f8a9b0c')
  })

  it('sends someone who is signed out to the login page and back to the import afterwards', async () => {
    stubApi([state(signedOut)])

    const route = await go('/import/joplin/abc')

    expect(route.name).toBe('login')
    expect(route.query.redirect).toBe('/import/joplin/abc')
  })

  it('sends an unknown address to the home page', async () => {
    stubApi([state(signedIn)])

    expect((await go('/no/such/page')).name).toBe('home')
  })
})
