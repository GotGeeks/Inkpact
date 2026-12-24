import { config, flushPromises } from '@vue/test-utils'
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import type { Locale } from '../i18n'
import { jsonResponse, refused, type Route } from '../testing/helpers'
import AdminPage from './AdminPage.vue'
import { get, openPart, status, words } from './testing'

beforeAll(() => (config.global.stubs = { RouterView: true }))
afterAll(() => (config.global.stubs = {}))

let wrapper: Awaited<ReturnType<typeof openPart>>['wrapper'] | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

const path = '/api/admin/mail/test'
const answering = (body: object): Route => ({
  method: 'POST',
  path,
  respond: () => jsonResponse(200, body),
})

async function send(route: Route, locale: Locale = 'en') {
  const page = await openPart(
    AdminPage,
    [get('/api/admin/status', status({ mail: true })), route],
    locale,
  )
  wrapper = page.wrapper
  const test = page.wrapper.get('[data-testid="mail-test"]')
  await test.get('button').trigger('click')
  await flushPromises()
  return { ...page, test }
}

describe('the test mail', () => {
  it('says where it went, and looks again how the server is doing', async () => {
    const { test, calls } = await send(answering({ sent: true, reason: null, code: null }))
    expect(test.get('[role="status"]').text()).toBe(
      'The mail server took it. Look whether it arrives at jos@example.com.',
    )
    expect(calls().filter((call) => call === 'GET /api/admin/status')).toHaveLength(2)
  })

  it('says what is wrong, with the mail server’s code', async () => {
    const { test } = await send(answering({ sent: false, reason: 'credentials', code: 535 }))
    expect(words(test.get('[role="alert"]').text())).toBe(
      'The test mail did not go out. The mail server refused the login. Check Mail__Username and Mail__Password. The mail server’s code: 535.',
    )
  })

  it('has no code to show where nobody answered', async () => {
    const { test } = await send(answering({ sent: false, reason: 'timeout', code: null }), 'nl')
    expect(test.get('[role="alert"]').text()).toContain('De mailserver antwoordde niet op tijd.')
    expect(test.text()).not.toContain('De code van de mailserver')
  })

  it('says when it was not tried', async () => {
    const { test } = await send(refused('POST', path, 409, 'mail_off'))
    expect(test.get('[role="alert"]').text()).toBe('This server sends no mail.')
  })

  it.each([
    [false, true],
    [undefined, false],
  ])('is not there without a mail server (%s)', async (mail, said) => {
    const page = await openPart(AdminPage, [get('/api/admin/status', status({ mail }))])
    wrapper = page.wrapper
    expect(page.wrapper.find('[data-testid="mail-test"]').exists()).toBe(false)
    expect(page.wrapper.find('[data-testid="no-mail"]').exists()).toBe(said)
  })
})
