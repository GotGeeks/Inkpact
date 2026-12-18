import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  jsonResponse,
  mountAt,
  signedIn,
  signedOut,
  state,
  stubApi,
  type Route,
} from '../testing/helpers'
import LinkOpenPage from './LinkOpenPage.vue'

// Where an opened link goes is what is tested here, not what those pages show: they would load the whole editor.
vi.mock('./GuestView.vue', () => ({ default: { template: '<div />' } }))
vi.mock('../layout/AppShell.vue', () => ({ default: { template: '<div />' } }))
vi.mock('../pages/PageView.vue', () => ({ default: { template: '<div />' } }))

beforeEach(() => localStorage.clear())
afterEach(() => vi.unstubAllGlobals())

const TOKEN = 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJ0123-_6'
const LINK = '5b7e2c1a-0000-4000-8000-0000000000aa'
const PAGE = '0a1b2c3d-0000-4000-8000-000000000001'
const opened = { linkId: LINK, pageId: PAGE, role: 'editor' }

/** `POST /api/links/open`, answered in turn by each of `answers`. */
function opening(...answers: (() => Response)[]) {
  const route: Route = {
    method: 'POST',
    path: '/api/links/open',
    respond: () => answers.shift()!(),
  }
  return { route }
}

function stub(routes: Route[]) {
  const fetchMock = stubApi(routes)
  const posted = () =>
    fetchMock.mock.calls
      .filter(([path]) => String(path) === '/api/links/open')
      .map(([, init]) => JSON.parse(String((init as RequestInit).body)) as Record<string, unknown>)
  return { fetchMock, posted }
}

const answer = (status: number, body?: unknown) => () => jsonResponse(status, body)

async function typePassword(
  wrapper: Awaited<ReturnType<typeof mountAt>>['wrapper'],
  value: string,
) {
  await wrapper.find('#link-password').setValue(value)
  await wrapper.find('form').trigger('submit')
  await flushPromises()
}

describe('Opening a share link', () => {
  it('takes the token out of the address, opens the link with it, and shows the guest view', async () => {
    const { route } = opening(answer(200, opened))
    const { posted } = stub([state(signedOut), route])

    const { router } = await mountAt(LinkOpenPage, `/s#${TOKEN}`)

    expect(posted()).toEqual([{ token: TOKEN, password: null }])
    expect(router.currentRoute.value.hash).toBe('')
    expect(router.currentRoute.value.fullPath).toBe(`/s/${LINK}/${PAGE}`)
  })

  it('sends someone who has the page through their own account to it, as themselves', async () => {
    const { route } = opening(answer(200, opened))
    stub([
      state(signedIn),
      route,
      { method: 'GET', path: `/api/pages/${PAGE}`, respond: answer(200, { page: { id: PAGE } }) },
    ])

    const { router } = await mountAt(LinkOpenPage, `/s#${TOKEN}`)

    expect(router.currentRoute.value.fullPath).toBe(`/p/${PAGE}`)
  })

  it('shows someone signed in who does not have the page what the link shows', async () => {
    const { route } = opening(answer(200, opened))
    stub([
      state(signedIn),
      route,
      { method: 'GET', path: `/api/pages/${PAGE}`, respond: answer(404, { code: 'not_found' }) },
    ])

    const { router } = await mountAt(LinkOpenPage, `/s#${TOKEN}`)

    expect(router.currentRoute.value.fullPath).toBe(`/s/${LINK}/${PAGE}`)
  })

  it('asks for the password, says when it is wrong, and opens with the right one', async () => {
    const { route } = opening(
      answer(401, { code: 'link_password_required', field: 'password' }),
      answer(401, { code: 'link_password_invalid', field: 'password' }),
      answer(200, opened),
    )
    const { posted } = stub([state(signedOut), route])

    const { wrapper, router } = await mountAt(LinkOpenPage, `/s#${TOKEN}`, 'en', { attach: true })
    expect(wrapper.find('h1').text()).toBe('This link has a password')
    expect(wrapper.find('#link-password-error').exists()).toBe(false)

    await typePassword(wrapper, 'not it')
    expect(wrapper.find('#link-password-error').text()).toBe(
      'That is not the password. Check it and try again.',
    )
    expect(document.activeElement?.id).toBe('link-password')

    await typePassword(wrapper, 'the right one')
    expect(posted()).toEqual([
      { token: TOKEN, password: null },
      { token: TOKEN, password: 'not it' },
      { token: TOKEN, password: 'the right one' },
    ])
    expect(router.currentRoute.value.name).toBe('linkPage')
    wrapper.unmount()
  })

  it('says how long to wait after too many wrong passwords', async () => {
    const { route } = opening(
      answer(401, { code: 'link_password_required', field: 'password' }),
      () =>
        new Response(JSON.stringify({ code: 'link_locked' }), {
          status: 429,
          headers: { 'Content-Type': 'application/json', 'Retry-After': '120' },
        }),
    )
    stub([state(signedOut), route])

    const { wrapper } = await mountAt(LinkOpenPage, `/s#${TOKEN}`)
    await typePassword(wrapper, 'guess')

    expect(wrapper.find('[role="alert"]').text()).toBe(
      'Too many wrong passwords. Try again in 2 minutes.',
    )
    expect(wrapper.find('#link-password').exists()).toBe(true)
  })

  it.each([
    [404, 'link_not_found', 'This link does not work', 'Ask whoever sent it for a new one.'],
    [410, 'link_expired', 'This link has ended', 'It was made to work until a certain day.'],
  ])('says so when the server answers %s %s', async (status, code, heading, text) => {
    const { route } = opening(answer(status, { code }))
    stub([state(signedOut), route])

    const { wrapper } = await mountAt(LinkOpenPage, `/s#${TOKEN}`)

    expect(wrapper.find('h1').text()).toBe(heading)
    expect(wrapper.text()).toContain(text)
    expect(wrapper.find('form').exists()).toBe(false)
  })

  it('opens nothing without a token in the address, and sends nothing', async () => {
    const { posted } = stub([state(signedOut)])

    const { wrapper } = await mountAt(LinkOpenPage, '/s#not-a-token')

    expect(posted()).toEqual([])
    expect(wrapper.find('h1').text()).toBe('This link does not work')
    expect(wrapper.text()).toContain('this address alone opens nothing')
  })

  it('offers to try again when the server could not be reached', async () => {
    const { route } = opening(answer(500, { code: 'server_error' }), answer(200, opened))
    stub([state(signedOut), route])

    const { wrapper, router } = await mountAt(LinkOpenPage, `/s#${TOKEN}`)
    expect(wrapper.find('[data-testid="link-failure"]').exists()).toBe(true)

    await wrapper.find('[data-testid="link-failure"] button').trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.name).toBe('linkPage')
  })

  it('speaks Dutch', async () => {
    const { route } = opening(answer(401, { code: 'link_password_required', field: 'password' }))
    stub([state(signedOut), route])

    const { wrapper } = await mountAt(LinkOpenPage, `/s#${TOKEN}`, 'nl')

    expect(wrapper.find('h1').text()).toBe('Deze link heeft een wachtwoord')
  })
})
