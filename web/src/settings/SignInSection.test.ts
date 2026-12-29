import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { browser } from '../composables/useOidc'
import type { Locale } from '../i18n'
import {
  jsonResponse,
  mountAt,
  providerOnly,
  refused,
  signedIn,
  state,
  stubApi,
  withProvider,
  type Route,
} from '../testing/helpers'
import AccountSection from './AccountSection.vue'

/** The login at the identity provider under Settings (run 2.8), in the account section, which hides what does not apply. */
const goTo = vi.spyOn(browser, 'goTo').mockImplementation(() => {})
let mounted: Awaited<ReturnType<typeof mountAt>>['wrapper'] | null = null
beforeEach(() => goTo.mockClear())
afterEach(() => {
  mounted?.unmount()
  mounted = null
  vi.unstubAllGlobals()
})

const url = 'https://auth.example.org/authorize?state=abc'
const sessions: Route = {
  method: 'GET',
  path: '/api/account/sessions',
  respond: () => jsonResponse(200, { sessions: [], more: 0 }),
}
const link = '/api/account/oidc/link'
const unlink = '/api/account/oidc/unlink'

async function open(
  methods: { hasPassword: boolean; linked: boolean } | (() => Response),
  options: { routes?: Route[]; server?: object; query?: string; locale?: Locale } = {},
) {
  const fetchMock = stubApi([
    state({ ...signedIn, ...(options.server ?? withProvider) }),
    sessions,
    {
      method: 'GET',
      path: '/api/account/sign-in',
      respond: typeof methods === 'function' ? methods : () => jsonResponse(200, methods),
    },
    ...(options.routes ?? []),
  ])
  const page = await mountAt(
    AccountSection,
    `/settings/account${options.query ?? ''}`,
    options.locale ?? 'en',
    { attach: true },
  )
  mounted = page.wrapper
  const section = () => page.wrapper.find('[data-testid="sign-in-methods"]')
  const button = (name: string) =>
    section()
      .findAll('button')
      .find((b) => b.text() === name)
  return { ...page, fetchMock, section, button }
}

const hasPasswordForm = () => mounted!.find('[data-testid="password-form"]').exists()

describe('SignInSection', () => {
  it('is not there without a provider, and asks nothing', async () => {
    const { section, fetchMock } = await open(
      { hasPassword: true, linked: false },
      { server: { oidc: null, passwordLogin: true } },
    )

    expect(section().exists()).toBe(false)
    expect(hasPasswordForm()).toBe(true)
    expect(fetchMock.mock.calls.some(([path]) => path === '/api/account/sign-in')).toBe(false)
  })

  it('links with the password, by going to the provider', async () => {
    const { section, button, fetchMock } = await open(
      { hasPassword: true, linked: false },
      { routes: [{ method: 'POST', path: link, respond: () => jsonResponse(200, { url }) }] },
    )
    expect(section().get('h3').text()).toBe('Signing in with Authentik')
    expect(section().find('#link-password').exists()).toBe(false)

    await button('Link with Authentik')!.trigger('click')
    await flushPromises()
    expect(document.activeElement?.id).toBe('link-password')
    await section().get('#link-password').setValue('correct horse battery')
    await section().get('form').trigger('submit')
    await flushPromises()

    const call = fetchMock.mock.calls.find(([path]) => path === link)!
    expect(JSON.parse(call[1].body)).toEqual({ currentPassword: 'correct horse battery' })
    expect(goTo).toHaveBeenCalledExactlyOnceWith(url)
  })

  it('says under the field that the password is wrong, and stays', async () => {
    const { section, button } = await open(
      { hasPassword: true, linked: false },
      { routes: [refused('POST', link, 400, 'current_password_invalid', 'currentPassword')] },
    )
    await button('Link with Authentik')!.trigger('click')
    await section().get('#link-password').setValue('a guess')
    await section().get('form').trigger('submit')
    await flushPromises()

    expect(section().get('#link-password-error').text()).toBe('That is not your current password.')
    expect(document.activeElement?.id).toBe('link-password')
    expect(goTo).not.toHaveBeenCalled()

    await button('Cancel')!.trigger('click')
    await flushPromises()
    expect(section().find('#link-password').exists()).toBe(false)
    expect(document.activeElement?.id).toBe('change-link')
  })

  it('removes the link with the password, and says so', async () => {
    let linked = true
    const { section, button } = await open(() => jsonResponse(200, { hasPassword: true, linked }), {
      routes: [
        {
          method: 'POST',
          path: unlink,
          respond: () => {
            linked = false
            return jsonResponse(204)
          },
        },
      ],
    })
    expect(section().text()).toContain('Your account is linked: you can sign in with Authentik.')

    await button('Remove the link')!.trigger('click')
    await section().get('#link-password').setValue('correct horse battery')
    await section().get('form').trigger('submit')
    await flushPromises()

    expect(section().get('[data-testid="link-done"]').text()).toBe(
      'The link is removed. You sign in with your password again.',
    )
    expect(button('Link with Authentik')).toBeDefined()
    expect(section().element.contains(document.activeElement)).toBe(true)
  })

  it.each([
    ['the account has no password', { hasPassword: false, linked: true }, withProvider, false],
    ['passwords are off', { hasPassword: true, linked: true }, providerOnly, true],
  ])('keeps the link when it is the only way in: %s', async (_, methods, server, form) => {
    const { section, button } = await open(methods, { server })

    expect(section().text()).toContain('It is the only way into your account')
    expect(button('Remove the link')).toBeUndefined()
    expect(hasPasswordForm()).toBe(form)
  })

  it.each<[Locale, object, string]>([
    ['en', withProvider, 'you can sign in with Authentik as well'],
    ['nl', withProvider, 'kun je ook inloggen met Authentik'],
    // Not "as well": whoever signs out without a link cannot come back.
    ['en', providerOnly, 'Link your account before you sign out'],
    ['nl', providerOnly, 'Koppel je account voordat je uitlogt'],
  ])('says in %s what linking is for with %o', async (locale, server, text) => {
    const { section } = await open({ hasPassword: true, linked: false }, { server, locale })

    expect(section().text()).toContain(text)
  })

  it('sends someone without a link and without a password to whoever runs the server', async () => {
    const { section } = await open({ hasPassword: false, linked: false })

    expect(section().text()).toContain('before you sign out')
    expect(section().findAll('button')).toHaveLength(0)
    expect(hasPasswordForm()).toBe(false)
  })

  it.each<[string, Locale, string, string]>([
    ['linked', 'en', 'link-done', 'Your account is linked now.'],
    ['linked', 'nl', 'link-done', 'Je account is nu gekoppeld.'],
    ['oidc_in_use', 'en', 'link-error', 'This login belongs to another Inkpact account.'],
    ['oidc_in_use', 'nl', 'link-error', 'Deze login hoort bij een ander Inkpact-account.'],
    ['oidc_already_linked', 'en', 'link-error', 'Your account is linked to another login.'],
    ['oidc_already_linked', 'nl', 'link-error', 'Je account is gekoppeld aan een andere login.'],
    ['oidc_session_changed', 'en', 'link-error', 'Nothing was linked.'],
    ['oidc_session_changed', 'nl', 'link-error', 'Er is niets gekoppeld.'],
    ['oidc_cancelled', 'en', 'link-error', 'Signing in was cancelled'],
    ['oidc_expired', 'en', 'link-error', 'That took too long'],
    ['of_tomorrow', 'en', 'link-error', 'Signing in did not work.'],
  ])('says how it went: %s in %s', async (code, locale, testId, text) => {
    const { section, router } = await open(
      { hasPassword: true, linked: code === 'linked' },
      { query: `?oidc=${code}`, locale },
    )

    const outcome = section().get(`[data-testid="${testId}"]`)
    expect(outcome.text()).toContain(text)
    expect(document.activeElement).toBe(outcome.element.parentElement)
    expect(router.currentRoute.value.fullPath).toBe('/settings/account')
  })

  it('can be read again when it could not be loaded, and leaves the password form', async () => {
    let broken = true
    const { section, button } = await open(() =>
      broken
        ? jsonResponse(500, { code: 'server_error' })
        : jsonResponse(200, { hasPassword: true, linked: true }),
    )
    expect(section().text()).toContain('could not be loaded')
    expect(hasPasswordForm()).toBe(true)

    broken = false
    await button('Try again')!.trigger('click')
    await flushPromises()

    expect(section().text()).toContain('Your account is linked')
  })
})
