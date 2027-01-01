import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { useAuthStore } from '../stores/auth'
import LoginPage from '../pages/LoginPage.vue'
import {
  jsonResponse,
  mountAt,
  refused,
  signedIn,
  signedOut,
  state,
  stubApi,
} from '../testing/helpers'

const demo = {
  ready: true,
  password: 'only for the demo',
  accounts: [
    { name: 'Noor Visser', email: 'noor@example.com' },
    { name: 'Sam de Wit', email: 'sam@example.com' },
  ],
}

let wrapper: VueWrapper | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

const button = (name: string) => wrapper!.findAll('button').find((item) => item.text() === name)

describe('the sign-in page of a demo', () => {
  it('signs in as the person of a button, without anything to type', async () => {
    let inside = false
    const fetchMock = stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => jsonResponse(200, { ...(inside ? signedIn : signedOut), demo }),
      },
      {
        method: 'POST',
        path: '/api/auth/login',
        respond: () => {
          inside = true
          return jsonResponse(204)
        },
      },
    ])
    const mounted = await mountAt(LoginPage, '/login')
    wrapper = mounted.wrapper
    expect(wrapper.text()).toContain('This is a demo with made-up notes.')
    expect(wrapper.find('#email').exists()).toBe(true)

    await button('Sign in as Sam de Wit')!.trigger('click')
    await flushPromises()

    const login = fetchMock.mock.calls.find(([path]) => path === '/api/auth/login')!
    expect(JSON.parse(login[1].body)).toEqual({
      email: 'sam@example.com',
      password: 'only for the demo',
    })
    await vi.waitFor(() => expect(mounted.router.currentRoute.value.name).toBe('home'))
  })

  it('waits for the notes, and asks again by itself', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    let ready = false
    const fetchMock = stubApi([
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => jsonResponse(200, { ...signedOut, demo: { ...demo, ready } }),
      },
    ])
    wrapper = (await mountAt(LoginPage, '/login')).wrapper
    expect(wrapper.get('[role="status"]').text()).toBe('The notes are being put in. One moment…')
    expect(wrapper.find('form').exists()).toBe(false)
    expect(button('Sign in as Noor Visser')).toBeUndefined()

    ready = true
    vi.advanceTimersByTime(2000)
    await flushPromises()
    expect(button('Sign in as Noor Visser')).toBeDefined()

    const asked = fetchMock.mock.calls.length
    vi.advanceTimersByTime(20_000)
    await flushPromises()
    expect(fetchMock.mock.calls.length).toBe(asked)
  })

  it('says it when someone changed the password of the demo', async () => {
    stubApi([
      state({ ...signedOut, demo }),
      refused('POST', '/api/auth/login', 401, 'invalid_credentials'),
    ])
    wrapper = (await mountAt(LoginPage, '/login')).wrapper

    await button('Sign in as Noor Visser')!.trigger('click')
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toBe('The email or password is not right.')
  })

  it('is in Dutch too', async () => {
    stubApi([state({ ...signedOut, demo })])
    wrapper = (await mountAt(LoginPage, '/login', 'nl')).wrapper

    expect(button('Inloggen als Noor Visser')).toBeDefined()
  })

  it('is not there on any other server', async () => {
    stubApi([state(signedOut)])
    wrapper = (await mountAt(LoginPage, '/login')).wrapper

    expect(useAuthStore().demo).toBeNull()
    expect(wrapper.find('[data-testid="demo-accounts"]').exists()).toBe(false)
  })
})
