import { flushPromises } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Locale } from '../i18n'
import { jsonResponse, ok, refused, type Route } from '../testing/helpers'
import PeopleSection from './PeopleSection.vue'
import { account, administrator, get, offline, openPart, words } from './testing'
import type { Account } from './types'

let wrapper: Awaited<ReturnType<typeof openPart>>['wrapper'] | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

const listed = (...people: Account[]) => get('/api/admin/people', { people })

async function open(routes: Route[], locale: Locale = 'en') {
  const part = await openPart(PeopleSection, routes, locale)
  wrapper = part.wrapper
  const person = (name: string) =>
    part.wrapper.findAll('[data-testid="person"]').find((row) => row.text().includes(name))!
  const button = (name: string, text: string) =>
    person(name)
      .findAll('button')
      .find((b) => b.text() === text)
  const press = async (name: string, text: string) => {
    await button(name, text)!.trigger('click')
    await flushPromises()
  }
  const done = () => part.wrapper.find('[data-testid="people-done"]')
  return { ...part, person, button, press, done }
}

/** A server that keeps whether Robin is blocked. */
function blocking(): Route[] {
  let blockedAt: string | null = null
  const set = (action: string, to: string | null): Route => ({
    method: 'POST',
    path: `/api/admin/people/r/${action}`,
    respond: () => {
      blockedAt = to
      return jsonResponse(204)
    },
  })
  return [
    {
      method: 'GET',
      path: '/api/admin/people',
      respond: () =>
        jsonResponse(200, {
          people: [administrator, account({ blockedAt, devices: blockedAt ? 0 : 2 })],
        }),
    },
    set('block', '2026-12-20T10:00:00Z'),
    set('unblock', null),
  ]
}

describe('PeopleSection', () => {
  it('lists everyone, with how they sign in and what they have', async () => {
    const { person } = await open([
      listed(
        administrator,
        account(),
        account({
          id: 'k',
          displayName: 'Kim',
          hasPassword: false,
          linked: true,
          lastSeenAt: null,
          devices: 0,
          workspaces: 1200,
        }),
        account({ id: 'b', displayName: 'Bo', linked: true, devices: 1, workspaces: 0 }),
        account({ id: 's', displayName: 'Sam', hasPassword: false }),
      ),
    ])

    const robin = words(person('Robin').text())
    expect(robin).toContain('robin@example.com')
    expect(robin).toMatch(/Since Nov 1, 2026 · last seen .+ ago/)
    expect(robin).toContain('Signs in with a password')
    expect(robin).toContain('2 devices signed in · 1 workspace')
    const kim = words(person('Kim').text())
    expect(kim).toContain('Since Nov 1, 2026 · not seen since')
    expect(kim).toContain('Signs in with the sign-in provider')
    expect(kim).toContain('No devices signed in · 1,200 workspaces')
    const bo = words(person('Bo').text())
    expect(bo).toContain('Signs in with a password or the sign-in provider')
    expect(bo).toContain('1 device signed in · no workspaces')
    expect(words(person('Sam').text())).toContain('Has no way to sign in')
  })

  it('is in Dutch too', async () => {
    const { person } = await open([listed(administrator, account())], 'nl')

    expect(words(person('Robin').text())).toContain('Op 2 apparaten ingelogd · 1 werkruimte')
    expect(words(person('Jos').text())).toContain('jijbeheerder')
  })

  it('offers nothing to do with your own account', async () => {
    const { person } = await open([listed(administrator, account())])

    expect(person('Jos').findAll('button')).toHaveLength(0)
    expect(person('Jos').text()).toContain('administrator')
  })

  it('does not offer to block an administrator', async () => {
    const { button } = await open([
      listed(administrator, account({ id: 'k', displayName: 'Kim', isAdmin: true }), account()),
    ])

    expect(button('Kim', 'Sign out everywhere')).toBeDefined()
    expect(button('Kim', 'Block')).toBeUndefined()
    expect(button('Robin', 'Block')).toBeDefined()
  })

  it('says how to invite people while nobody else has an account', async () => {
    const alone = await open([listed(administrator)])
    expect(alone.wrapper.text()).toContain('Nobody else has an account.')
    alone.wrapper.unmount()

    const { wrapper } = await open([listed(administrator, account())])
    expect(wrapper.text()).not.toContain('Nobody else has an account.')
  })

  it('blocks someone after asking, and lets them in again at once', async () => {
    const { press, person, button, done, calls } = await open(blocking())

    await press('Robin', 'Block')
    const question = document.activeElement
    expect(question?.textContent).toContain('Block Robin? They are signed out everywhere')
    expect(calls()).toEqual(['GET /api/admin/people'])

    await press('Robin', 'Block')
    expect(calls().slice(1)).toEqual(['POST /api/admin/people/r/block', 'GET /api/admin/people'])
    expect(done().text()).toBe('Robin is blocked.')
    expect(person('Robin').get('[data-testid="blocked"]').text()).toBe('blocked since Dec 20, 2026')
    expect(document.activeElement?.id).toBe('admin-people')
    // Signed out everywhere already.
    expect(button('Robin', 'Sign out everywhere')).toBeUndefined()

    await press('Robin', 'Unblock')
    expect(done().text()).toBe('Robin can sign in again.')
    expect(person('Robin').find('[data-testid="blocked"]').exists()).toBe(false)
    expect(calls()).toContain('POST /api/admin/people/r/unblock')
  })

  it('signs someone out on every device after asking', async () => {
    const { press, done, calls } = await open([
      listed(administrator, account()),
      ok('POST', '/api/admin/people/r/sign-out'),
    ])

    await press('Robin', 'Sign out everywhere')
    expect(document.activeElement?.textContent).toContain('Sign Robin out on every device?')
    await press('Robin', 'Sign out everywhere')

    expect(calls()).toContain('POST /api/admin/people/r/sign-out')
    expect(done().text()).toBe('Robin is signed out on every device.')
  })

  it('does nothing after Cancel, and gives the button its focus back', async () => {
    const { press, calls } = await open([listed(administrator, account())])

    await press('Robin', 'Block')
    await press('Robin', 'Cancel')

    expect(document.activeElement?.id).toBe('block-r')
    expect(calls()).toEqual(['GET /api/admin/people'])
  })

  it('says why it did not work', async () => {
    const { press, wrapper, done } = await open([
      listed(administrator, account()),
      refused('POST', '/api/admin/people/r/block', 404, 'account_not_found'),
    ])

    await press('Robin', 'Block')
    await press('Robin', 'Block')

    expect(wrapper.get('[role="alert"]').text()).toBe('That account is not there any more.')
    expect(done().exists()).toBe(false)
  })

  it('says so when the server cannot be reached, or no longer answers this person', async () => {
    const away = await open([offline('GET', '/api/admin/people')])
    expect(away.wrapper.get('[role="alert"]').text()).toContain('Could not reach the server.')
    away.wrapper.unmount()

    const { wrapper } = await open([refused('GET', '/api/admin/people', 403, 'forbidden')])
    expect(wrapper.get('[role="alert"]').text()).toContain('You are not allowed to do that.')
  })

  it('reads the list again after a failure', async () => {
    let away = true
    const { wrapper, person } = await open([
      {
        method: 'GET',
        path: '/api/admin/people',
        respond: () =>
          away
            ? Promise.reject(new TypeError('Failed'))
            : jsonResponse(200, { people: [administrator] }),
      },
    ])

    away = false
    await wrapper.get('[role="alert"] button').trigger('click')
    await flushPromises()
    expect(person('Jos').exists()).toBe(true)
    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
  })
})
