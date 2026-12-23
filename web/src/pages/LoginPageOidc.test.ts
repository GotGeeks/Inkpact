import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { browser, STILL_HERE_MS } from '../composables/useOidc'
import type { Locale } from '../i18n'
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
import LoginPage from './LoginPage.vue'

/** The login page with an identity provider (run 2.8). */
const goTo = vi.spyOn(browser, 'goTo').mockImplementation(() => {})
beforeEach(() => goTo.mockClear())
afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

const url = 'https://auth.example.org/authorize?state=abc'
const starts: Route = {
  method: 'POST',
  path: '/api/auth/oidc/start',
  respond: () => jsonResponse(200, { url }),
}
const both = state({ ...signedOut, ...withProvider })
const only = state({ ...signedOut, ...providerOnly })

type Wrapper = Awaited<ReturnType<typeof mountAt>>['wrapper']
const button = (wrapper: Wrapper) => wrapper.find('[data-testid="oidc-sign-in"]')
const alert = (wrapper: Wrapper) => wrapper.find('[role="alert"]')

describe('LoginPage with an identity provider', () => {
  it.each([
    ['the server has none', signedOut, true, null],
    ['an older server says nothing of it', { setupRequired: false, user: null }, true, null],
    ['there are both', { ...signedOut, ...withProvider }, true, 'Continue with Authentik'],
    ['passwords are off', { ...signedOut, ...providerOnly }, false, 'Continue with Authentik'],
    [
      'it has no name',
      { ...signedOut, oidc: { name: null }, passwordLogin: true },
      true,
      'Continue with single sign-on',
    ],
  ])('shows the ways in there are when %s', async (_, body, form, label) => {
    stubApi([state(body)])
    const { wrapper } = await mountAt(LoginPage, '/login')

    expect(wrapper.find('form').exists()).toBe(form)
    expect(button(wrapper).exists() ? button(wrapper).text() : null).toBe(label)
    // "or" only stands between two.
    expect(wrapper.findAll('p').some((p) => p.text() === 'or')).toBe(form && label !== null)
  })

  it('goes to the address the server answers, with where the person was going', async () => {
    const fetchMock = stubApi([both, starts])
    const { wrapper } = await mountAt(LoginPage, '/login?redirect=/p/42?x=1')

    await button(wrapper).trigger('click')
    await button(wrapper).trigger('click')
    await flushPromises()

    const calls = fetchMock.mock.calls.filter(([path]) => path === starts.path)
    expect(calls).toHaveLength(1)
    expect(JSON.parse(calls[0]![1].body)).toEqual({ redirect: '/p/42?x=1' })
    expect(goTo).toHaveBeenCalledExactlyOnceWith(url)
    // Until the browser is gone, nothing else can be started here.
    expect(button(wrapper).attributes()).toMatchObject({ disabled: '', 'aria-busy': 'true' })
    await wrapper.get('form').trigger('submit')
    expect(fetchMock.mock.calls.some(([path]) => path === '/api/auth/login')).toBe(false)
  })

  it('does not send on an address of another site', async () => {
    const fetchMock = stubApi([both, starts])
    const { wrapper } = await mountAt(LoginPage, '/login?redirect=//evil.example')

    await button(wrapper).trigger('click')
    await flushPromises()

    const call = fetchMock.mock.calls.find(([path]) => path === starts.path)!
    expect(JSON.parse(call[1].body)).toEqual({ redirect: null })
  })

  it('can be used again when the browser comes back to the page as it was left', async () => {
    stubApi([both, starts])
    const { wrapper } = await mountAt(LoginPage, '/login')
    await button(wrapper).trigger('click')
    await flushPromises()

    window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }))
    await flushPromises()

    expect(button(wrapper).attributes('disabled')).toBeUndefined()
  })

  it('can be used again when the browser never left, as nothing tells the page so', async () => {
    stubApi([both, starts])
    const { wrapper } = await mountAt(LoginPage, '/login')
    vi.useFakeTimers()
    await button(wrapper).trigger('click')
    await vi.advanceTimersByTimeAsync(STILL_HERE_MS - 1)
    expect(button(wrapper).attributes('disabled')).toBe('')

    await vi.advanceTimersByTimeAsync(1)
    expect(button(wrapper).attributes('disabled')).toBeUndefined()

    await button(wrapper).trigger('click')
    await vi.advanceTimersByTimeAsync(0)
    expect(goTo).toHaveBeenCalledTimes(2)
  })

  it('says so when the provider cannot be reached, and can be tried again', async () => {
    stubApi([both, refused('POST', starts.path, 503, 'oidc_unavailable')])
    const { wrapper } = await mountAt(LoginPage, '/login')

    await button(wrapper).trigger('click')
    await flushPromises()

    expect(alert(wrapper).text()).toBe(
      'The sign-in provider cannot be reached now. Try again later.',
    )
    expect(goTo).not.toHaveBeenCalled()
    expect(button(wrapper).attributes('disabled')).toBeUndefined()
  })

  it.each<[string, Locale, string]>([
    ['oidc_unavailable', 'en', 'cannot be reached'],
    ['oidc_unavailable', 'nl', 'niet bereikbaar'],
    ['oidc_cancelled', 'en', 'was cancelled'],
    ['oidc_cancelled', 'nl', 'geannuleerd'],
    ['oidc_expired', 'en', 'open its link again'],
    ['oidc_expired', 'nl', 'open dan die link opnieuw'],
    ['oidc_failed', 'en', 'Signing in did not work'],
    ['oidc_failed', 'nl', 'niet gelukt'],
    ['account_blocked', 'en', 'This account is blocked.'],
    ['account_blocked', 'nl', 'Dit account is geblokkeerd.'],
    ['oidc_not_linked', 'en', 'link it under Settings'],
    ['oidc_not_linked', 'nl', 'koppel het bij Instellingen'],
    // Anyone can make an address: neither an unknown code nor a message of another place is shown.
    ['a_code_of_tomorrow', 'en', 'Signing in did not work'],
    ['login_locked', 'en', 'Signing in did not work'],
  ])('says why someone came back: %s in %s', async (code, locale, text) => {
    stubApi([both])
    const { wrapper, router } = await mountAt(
      LoginPage,
      `/login?oidc=${code}&redirect=/trash`,
      locale,
    )

    expect(alert(wrapper).text()).toContain(text)
    // Once: a reload does not say it again, and where the person was going stays.
    expect(router.currentRoute.value.fullPath).toBe('/login?redirect=/trash')
  })

  it('does not advise a password when passwords are off', async () => {
    stubApi([only])
    const { wrapper } = await mountAt(LoginPage, '/login?oidc=oidc_not_linked')

    expect(alert(wrapper).text()).toContain('Ask the administrator')
    expect(alert(wrapper).text()).not.toContain('password')
  })

  it('shows the way in that is left when passwords were turned off meanwhile', async () => {
    let off = false
    stubApi([
      {
        ...both,
        respond: () => jsonResponse(200, { ...signedOut, ...(off ? providerOnly : withProvider) }),
      },
      refused('POST', '/api/auth/login', 403, 'password_login_off'),
    ])
    const { wrapper } = await mountAt(LoginPage, '/login')
    off = true
    await wrapper.get('#email').setValue('jos@example.com')
    await wrapper.get('#password').setValue('correct horse battery')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(alert(wrapper).text()).toBe('Signing in with a password is turned off on this server.')
    expect(wrapper.find('form').exists()).toBe(false)
    expect(button(wrapper).exists()).toBe(true)
  })
})
