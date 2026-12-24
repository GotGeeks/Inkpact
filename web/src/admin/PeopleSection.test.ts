import { flushPromises } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Locale } from '../i18n'
import { useAdminStatusStore } from '../stores/adminStatus'
import { jsonResponse, ok, refused, type Route } from '../testing/helpers'
import PeopleSection from './PeopleSection.vue'
import { account, administrator, get, offline, openPart, status, words } from './testing'
import type { Account } from './types'

let wrapper: Awaited<ReturnType<typeof openPart>>['wrapper'] | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

const listed = (...people: Account[]) => get('/api/admin/people', { people, quotaPerPerson: 0 })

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
          quotaPerPerson: 0,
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

  it('offers nothing to do with your own account but its limit', async () => {
    const { person } = await open([listed(administrator, account())])

    expect(
      person('Jos')
        .findAll('button')
        .map((b) => b.text()),
    ).toEqual(['Limit on files'])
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

describe('the limit on someone’s files', () => {
  /** A server that keeps Robin's limit. */
  function limits(quotaPerPerson: number, first: number | null = null) {
    let quotaBytes = first
    const asked: unknown[] = []
    const routes: Route[] = [
      {
        method: 'GET',
        path: '/api/admin/people',
        respond: () =>
          jsonResponse(200, { people: [administrator, account({ quotaBytes })], quotaPerPerson }),
      },
    ]
    return { routes, asked, keep: (bytes: number | null) => (quotaBytes = bytes) }
  }
  async function form(quotaPerPerson: number, first: number | null = null, locale: Locale = 'en') {
    const server = limits(quotaPerPerson, first)
    const page = await open(server.routes, locale)
    const inner = globalThis.fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method !== 'PUT') return inner(input, init)
      const { bytes } = JSON.parse(String(init.body)) as { bytes: number | null }
      server.asked.push([String(input), bytes])
      server.keep(bytes)
      return jsonResponse(204)
    })
    await page.press('Robin', locale === 'en' ? 'Limit on files' : 'Limiet voor bestanden')
    const quota = () => page.wrapper.find('[data-testid="person-quota"]')
    const choose = (value: string) => quota().get(`input[value="${value}"]`).setValue(true)
    const submit = async () => {
      await quota().trigger('submit')
      await flushPromises()
    }
    return { ...page, asked: server.asked, quota, choose, submit }
  }
  const limitOf = (row: { find: (s: string) => { exists: () => boolean; text: () => string } }) => {
    const line = row.find('[data-testid="person-limit"]')
    return line.exists() ? line.text() : null
  }

  it.each([
    [0, null, null],
    [0, 0, null],
    [5e9, null, 'Files: at most 5 GB'],
    [5e9, 0, 'Files: no limit, set for this person'],
    [0, 2.5e9, 'Files: at most 2.5 GB, set for this person'],
  ])('with %s for everyone and %s for them it says: %s', async (everyone, own, text) => {
    const { person } = await open(limits(everyone, own).routes)
    expect(limitOf(person('Robin'))).toBe(text)
  })

  it.each([
    ['5', 5e9],
    ['0,5', 5e8],
    [' 1.25 ', 1.25e9],
  ])('takes %s as gigabytes', async (typed, bytes) => {
    const { asked, quota, choose, submit, done, person } = await form(0)
    expect(document.activeElement?.textContent).toContain('may the files of Robin take?')
    await choose('own')
    await quota().get('#quota-amount-r').setValue(typed)
    await submit()

    expect(asked).toEqual([['/api/admin/people/r/quota', bytes]])
    expect(done().text()).toBe('The limit for Robin is saved.')
    expect(limitOf(person('Robin'))).toContain('set for this person')
  })

  it.each(['', '0', '-1', 'five', '1e3', '1.000,5', '99999999999'])(
    'does not send “%s”',
    async (typed) => {
      const { asked, quota, choose, submit } = await form(0)
      await choose('own')
      await quota().get('#quota-amount-r').setValue(typed)
      await submit()

      expect(asked).toEqual([])
      expect(quota().get('#quota-amount-r-error').text()).toContain('Enter a number above 0')
      expect(document.activeElement?.id).toBe('quota-amount-r')
    },
  )

  it.each([
    ['en', '1,000', null],
    ['en', '1.234', 1.234e9],
    ['nl', '1.000', null],
    ['nl', '1,234', 1.234e9],
    ['nl', '1.5', 1.5e9],
  ] as [Locale, string, number | null][])(
    'in %s takes %s for thousands or for decimals as the language does',
    async (locale, typed, bytes) => {
      const { asked, quota, choose, submit } = await form(0, null, locale)
      await choose('own')
      await quota().get('#quota-amount-r').setValue(typed)
      await submit()

      expect(asked).toEqual(bytes === null ? [] : [['/api/admin/people/r/quota', bytes]])
      // The form closes when it is saved.
      expect(quota().exists()).toBe(bytes === null)
    },
  )

  it('starts from what it is, and goes back to everyone’s limit or to none', async () => {
    const { asked, quota, choose, submit, press } = await form(5e9, 2.5e9, 'nl')
    expect((quota().get('#quota-amount-r').element as HTMLInputElement).value).toBe('2,5')
    expect(quota().text()).toContain('Zoals voor iedereen: 5 GB')
    await choose('none')
    await submit()
    await press('Robin', 'Limiet voor bestanden')
    await choose('everyone')
    await submit()

    expect(asked.map((one) => (one as unknown[])[1])).toEqual([0, null])
  })

  it('is there for the administrator too, who cannot be blocked or deleted', async () => {
    const { button } = await open(limits(0).routes)
    expect(button('Jos', 'Limit on files')).toBeDefined()
    expect(button('Jos', 'Delete')).toBeUndefined()
    expect(button('Jos', 'Block')).toBeUndefined()
  })
})

describe('deleting someone’s account', () => {
  const preview = { workspaces: 1, pages: 40, sharedPages: 2, handedOver: 1 }

  it('says in numbers what goes with it, and deletes it', async () => {
    let gone = false
    const { press, person, wrapper, done, calls } = await open([
      {
        method: 'GET',
        path: '/api/admin/people',
        respond: () =>
          jsonResponse(200, {
            people: gone ? [administrator] : [administrator, account()],
            quotaPerPerson: 0,
          }),
      },
      get('/api/admin/people/r/deletion', preview),
      {
        method: 'DELETE',
        path: '/api/admin/people/r',
        respond: () => {
          gone = true
          return jsonResponse(204)
        },
      },
    ])

    await press('Robin', 'Delete')
    expect(document.activeElement?.textContent).toContain('Delete the account of Robin for good?')
    const text = words(person('Robin').text())
    expect(text).toContain('1 workspace that nobody else uses goes with it: 40 pages.')
    expect(text).toContain('2 of those pages are shared with others')
    expect(text).toContain('1 workspace that others use stays')
    expect(text).toContain('To only keep them out, block them')
    expect(calls().filter((call) => call.startsWith('DELETE'))).toEqual([])
    await press('Robin', 'Delete for good')

    expect(done().text()).toBe('The account of Robin is deleted.')
    expect(wrapper.findAll('[data-testid="person"]')).toHaveLength(1)
    expect(document.activeElement?.textContent?.trim()).toBe('People')
  })

  it('says why it did not work, and keeps the question', async () => {
    const { press, person } = await open([
      listed(administrator, account({ blockedAt: '2026-12-20T10:00:00Z' })),
      get('/api/admin/people/r/deletion', preview),
      refused('DELETE', '/api/admin/people/r', 409, 'import_in_progress'),
    ])
    await press('Robin', 'Delete')
    expect(person('Robin').text()).not.toContain('To only keep them out')
    await press('Robin', 'Delete for good')

    expect(person('Robin').get('[role="alert"]').text()).toContain('An import is already running')
    await press('Robin', 'Cancel')
    expect(document.activeElement?.id).toBe('delete-r')
  })

  it('cannot be confirmed when what goes could not be read', async () => {
    const { press, button } = await open([
      listed(administrator, account()),
      refused('GET', '/api/admin/people/r/deletion', 500, 'server_error'),
    ])
    await press('Robin', 'Delete')
    expect(button('Robin', 'Delete for good')).toBeUndefined()
    expect(button('Robin', 'Cancel')).toBeDefined()
  })

  describe('a link for a new password', () => {
    const path = '/api/admin/people/r/password-reset'
    const text = 'Mail a link for a new password'

    async function withMail(mail: boolean | undefined, people: Account[], ...routes: Route[]) {
      const part = await open([
        listed(...people),
        get('/api/admin/status', status({ mail })),
        ...routes,
      ])
      await useAdminStatusStore().load(true)
      await flushPromises()
      return part
    }

    it('goes to their own mailbox, and the page says so', async () => {
      const { press, done, calls } = await withMail(
        true,
        [administrator, account()],
        ok('POST', path),
      )
      await press('Robin', text)
      expect(calls()).toContain(`POST ${path}`)
      expect(done().text()).toBe(
        'A link for a new password is on its way to Robin, at robin@example.com.',
      )
      expect(document.activeElement?.textContent?.trim()).toBe('People')
    })

    it('says why it did not go', async () => {
      const { press, wrapper } = await withMail(
        true,
        [administrator, account()],
        refused('POST', path, 409, 'account_is_blocked'),
      )
      await press('Robin', text)
      expect(wrapper.get('[role="alert"]').text()).toContain('This person is blocked.')
    })

    it('is not there for someone who is blocked, or on a server without mail', async () => {
      const blocked = await withMail(true, [
        administrator,
        account({ blockedAt: '2026-12-20T10:00:00Z' }),
      ])
      expect(blocked.button('Robin', text)).toBeUndefined()
      expect(blocked.button('Jos', text)).toBeDefined()
      wrapper!.unmount()

      const without = await withMail(false, [administrator, account()])
      expect(without.button('Robin', text)).toBeUndefined()
    })
  })
})
