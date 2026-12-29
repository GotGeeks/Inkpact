import { flushPromises } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Router } from 'vue-router'
import type { Locale } from '../i18n'
import { useAccountMailStore } from '../stores/accountMail'
import { useAuthStore } from '../stores/auth'
import {
  jsonResponse,
  mountAt,
  ok,
  refused,
  signedIn,
  signedOut,
  state,
  stubApi,
  type Route,
} from '../testing/helpers'
import ConfirmEmailPage from './ConfirmEmailPage.vue'
import ForgotPasswordPage from './ForgotPasswordPage.vue'
import ResetPasswordPage from './ResetPasswordPage.vue'

const token = 'A'.repeat(43)
const other = 'B'.repeat(43)
const withMail = { ...signedOut, passwordReset: true }

let mounted: Awaited<ReturnType<typeof mountAt>>['wrapper'] | null = null
afterEach(() => {
  mounted?.unmount()
  mounted = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function open(
  page: Parameters<typeof mountAt>[0],
  path: string,
  routes: Route[],
  locale: Locale = 'en',
) {
  const fetchMock = stubApi(routes)
  const { wrapper, router, i18n } = await mountAt(page, path, locale, { attach: true })
  mounted = wrapper
  const bodies = (path: string) =>
    fetchMock.mock.calls
      .filter(([input]) => String(input) === path)
      .map(([, init]) => JSON.parse(String((init as RequestInit).body)) as unknown)
  const press = async (text: string) => {
    await wrapper
      .findAll('button')
      .find((b) => b.text() === text)!
      .trigger('click')
    await flushPromises()
  }
  const submit = async () => {
    await wrapper.get('form').trigger('submit')
    await flushPromises()
  }
  return { wrapper, router, i18n, bodies, press, submit }
}

/** The router only changes the address once the code of the login page has loaded, which takes longer than a flush. */
const atLogin = (router: Router) =>
  vi.waitFor(
    () => expect(router.currentRoute.value.fullPath).toBe('/login?redirect=/confirm-email'),
    { timeout: 5_000 },
  )

describe('ForgotPasswordPage', () => {
  const path = '/api/auth/password-reset'

  it('asks for a link, and says the same whether or not there is an account', async () => {
    const { wrapper, bodies, submit, press } = await open(
      ForgotPasswordPage,
      '/forgot-password',
      [state(withMail), ok('POST', path)],
      'nl',
    )
    await wrapper.get('#email').setValue(' robin@example.com ')
    await submit()

    expect(bodies(path)).toEqual([{ email: 'robin@example.com', language: 'nl' }])
    const asked = wrapper.get('[data-testid="forgot-asked"] p')
    expect(asked.text()).toContain('Heeft robin@example.com hier een account')
    expect(document.activeElement).toBe(asked.element)

    await press('Opnieuw vragen')
    expect(document.activeElement).toBe(wrapper.get('#email').element)
  })

  it('says under the field that it is no address, and above the form what else is wrong', async () => {
    const bad = await open(ForgotPasswordPage, '/forgot-password', [
      state(withMail),
      refused('POST', path, 400, 'email_invalid', 'email'),
    ])
    await bad.submit()
    expect(bad.wrapper.get('#email-error').text()).not.toBe('')
    expect(document.activeElement).toBe(bad.wrapper.get('#email').element)
    mounted!.unmount()

    const busy = await open(ForgotPasswordPage, '/forgot-password', [
      state(withMail),
      refused('POST', path, 429, 'too_many_requests'),
    ])
    await busy.submit()
    expect(busy.wrapper.get('[role="alert"]').text()).toContain('Too many')
    expect(busy.wrapper.find('[data-testid="forgot-asked"]').exists()).toBe(false)
  })

  it.each([
    [{}, 'This server sends no mail. Ask whoever runs it for a new password.'],
    [{ passwordLogin: false, oidc: { name: 'Authentik' } }, 'password'],
  ])('says whom to ask where there is no such mail', async (over, text) => {
    const { wrapper } = await open(ForgotPasswordPage, '/forgot-password', [
      state({ ...signedOut, ...over }),
    ])
    expect(wrapper.get('[data-testid="forgot-unavailable"]').text()).toContain(text)
    expect(wrapper.find('form').exists()).toBe(false)
  })
})

describe('ResetPasswordPage', () => {
  const path = '/api/auth/password-reset/complete'

  it('takes the token out of the address, and changes the password with it', async () => {
    const { wrapper, router, bodies, submit } = await open(
      ResetPasswordPage,
      `/reset-password#${token}`,
      [state(withMail), ok('POST', path)],
    )
    expect(router.currentRoute.value.fullPath).toBe('/reset-password')

    await wrapper.get('#new-password').setValue('a whole new passphrase')
    await submit()

    expect(bodies(path)).toEqual([{ token, password: 'a whole new passphrase', language: 'en' }])
    const done = wrapper.get('[data-testid="reset-done"]')
    expect(done.text()).toBe('Your password is changed. You are signed out on every device.')
    expect(document.activeElement).toBe(done.element)
    expect(wrapper.get('a').attributes('href')).toBe('/login')
  })

  it('reads again who is signed in, as that session may be over', async () => {
    let answer: object = signedIn
    const { wrapper, submit } = await open(ResetPasswordPage, `/reset-password#${token}`, [
      { method: 'GET', path: '/api/auth/state', respond: () => jsonResponse(200, answer) },
      ok('POST', path),
    ])
    expect(useAuthStore().user).not.toBeNull()
    answer = signedOut
    await wrapper.get('#new-password').setValue('a whole new passphrase')
    await submit()
    expect(useAuthStore().user).toBeNull()
  })

  it('keeps the link for another try when the password is not good enough', async () => {
    const { wrapper, submit, bodies } = await open(ResetPasswordPage, `/reset-password#${token}`, [
      state(withMail),
      refused('POST', path, 400, 'password_too_short', 'password'),
    ])
    await submit()
    expect(wrapper.find('#new-password-error').exists()).toBe(true)
    expect(document.activeElement).toBe(wrapper.get('#new-password').element)
    await submit()
    expect(bodies(path)).toHaveLength(2)
  })

  it('says when the link does not work, and works with another one in the same tab', async () => {
    const { wrapper, submit, router } = await open(ResetPasswordPage, `/reset-password#${token}`, [
      state(withMail),
      refused('POST', path, 404, 'password_reset_not_found'),
    ])
    await submit()
    expect(wrapper.get('[data-testid="reset-notFound"]').text()).toContain('does not work any more')
    expect(wrapper.get('a').attributes('href')).toBe('/forgot-password')

    await router.push(`/reset-password#${other}`)
    await flushPromises()
    expect(wrapper.find('form').exists()).toBe(true)
    expect(router.currentRoute.value.hash).toBe('')
  })

  it.each(['', '#', '#short', `#${token}%20`])(
    'says that there is no link in "%s"',
    async (hash) => {
      const { wrapper } = await open(ResetPasswordPage, `/reset-password${hash}`, [state(withMail)])
      expect(wrapper.find('[data-testid="reset-noToken"]').exists()).toBe(true)
      expect(wrapper.find('form').exists()).toBe(false)
    },
  )
})

describe('ConfirmEmailPage', () => {
  const path = '/api/account/email/confirm'
  const moved = { ...signedIn.user, email: 'new@example.net' }
  const confirmed: Route = {
    method: 'POST',
    path,
    respond: () => jsonResponse(200, moved),
  }

  it('says which account is open, and changes its address when asked to', async () => {
    const { wrapper, router, bodies, press } = await open(
      ConfirmEmailPage,
      `/confirm-email#${token}`,
      [state(signedIn), confirmed],
    )
    expect(router.currentRoute.value.fullPath).toBe('/confirm-email')
    expect(wrapper.get('[data-testid="confirm-who"]').text()).toContain('Jos, with jos@example.com')
    expect(bodies(path)).toEqual([])

    await press('Use the new address')

    expect(bodies(path)).toEqual([{ token, language: 'en' }])
    const done = wrapper.get('[data-testid="confirm-done"]')
    expect(done.text()).toContain('Your address is new@example.net now.')
    expect(document.activeElement).toBe(done.element)
    expect(useAuthStore().user?.email).toBe('new@example.net')
    expect(useAccountMailStore().confirmToken).toBeNull()
  })

  it('sends someone who is not signed in to the login page, without the token in the address', async () => {
    const { wrapper, router, press } = await open(ConfirmEmailPage, `/confirm-email#${token}`, [
      state(signedOut),
    ])
    expect(wrapper.find('[data-testid="confirm-sign-in"]').exists()).toBe(true)

    await press('Sign in')

    await atLogin(router)
    // Back from there, in the same tab.
    expect(useAccountMailStore().confirmToken).toBe(token)
  })

  it('says that the link is not for this account, and lets them sign in with another', async () => {
    let user: object | null = signedIn.user
    const { wrapper, router, press } = await open(ConfirmEmailPage, `/confirm-email#${token}`, [
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () => jsonResponse(200, { setupRequired: false, user }),
      },
      refused('POST', path, 404, 'email_change_not_found'),
      {
        method: 'POST',
        path: '/api/auth/logout',
        respond: () => {
          user = null
          return jsonResponse(204)
        },
      },
    ])
    await press('Use the new address')
    expect(wrapper.get('[data-testid="confirm-notFound"]').text()).toContain(
      'This link does not work for Jos (jos@example.com).',
    )

    await press('Sign in with another account')
    await atLogin(router)
    expect(useAccountMailStore().confirmToken).toBe(token)
  })

  it('says what else is wrong, and keeps the link', async () => {
    const { wrapper, press } = await open(ConfirmEmailPage, `/confirm-email#${token}`, [
      state(signedIn),
      refused('POST', path, 409, 'email_taken', 'newEmail'),
    ])
    await press('Use the new address')
    expect(wrapper.get('[role="alert"]').text()).toBe(
      'There is already an account with this address.',
    )
    expect(wrapper.find('[data-testid="confirm-who"]').exists()).toBe(true)
  })

  it('says when the server cannot be reached, and goes on when it can', async () => {
    let there = false
    const { wrapper, press } = await open(ConfirmEmailPage, `/confirm-email#${token}`, [
      {
        method: 'GET',
        path: '/api/auth/state',
        respond: () =>
          there ? jsonResponse(200, signedIn) : Promise.reject(new TypeError('Failed to fetch')),
      },
    ])
    expect(wrapper.find('[role="alert"]').exists()).toBe(true)
    there = true
    await press('Try again')
    expect(wrapper.find('[data-testid="confirm-who"]').exists()).toBe(true)
  })

  it('says that there is no link without one', async () => {
    const { wrapper } = await open(ConfirmEmailPage, '/confirm-email', [state(signedIn)])
    expect(wrapper.find('[data-testid="confirm-noToken"]').exists()).toBe(true)
  })
})
