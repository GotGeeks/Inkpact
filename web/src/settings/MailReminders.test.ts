import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n, type Locale } from '../i18n'
import { useAccountMailStore, type AccountMail } from '../stores/accountMail'
import { useAuthStore } from '../stores/auth'
import { jsonResponse, refused, stubApi, type Route } from '../testing/helpers'
import MailReminders from './MailReminders.vue'

const off: AccountMail = { available: true, reminders: false, language: null, timeZone: null }
const on: AccountMail = {
  available: true,
  reminders: true,
  language: 'en',
  timeZone: 'Europe/Amsterdam',
}
const get = (mail: AccountMail): Route => ({
  method: 'GET',
  path: '/api/account/mail',
  respond: () => jsonResponse(200, mail),
})
const put = (mail: AccountMail): Route => ({
  method: 'PUT',
  path: '/api/account/mail/reminders',
  respond: () => jsonResponse(200, mail),
})

let wrapper: VueWrapper | null = null
beforeEach(() => {
  const real = Intl.DateTimeFormat.prototype.resolvedOptions
  vi.spyOn(Intl.DateTimeFormat.prototype, 'resolvedOptions').mockImplementation(function (
    this: Intl.DateTimeFormat,
  ) {
    return { ...real.call(this), timeZone: 'Europe/Amsterdam' }
  })
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

async function open(routes: Route[], locale: Locale = 'en') {
  const fetchMock = stubApi(routes)
  const pinia = createPinia()
  setActivePinia(pinia)
  useAuthStore().user = { id: '1', email: 'jos@example.com', displayName: 'Jos', isAdmin: false }
  wrapper = mount(MailReminders, { global: { plugins: [pinia, createAppI18n(locale)] } })
  await flushPromises()
  const section = wrapper
  const input = () => section.get<HTMLInputElement>('[data-testid="mail-reminders-switch"]')
  const flip = async (checked: boolean) => {
    input().element.checked = checked
    await input().trigger('change')
    await flushPromises()
  }
  const sent = () =>
    fetchMock.mock.calls
      .filter(([, init]) => (init as RequestInit).method !== 'GET')
      .map(([, init]) => `${(init as RequestInit).method} ${String((init as RequestInit).body)}`)
  return { section, input, flip, sent }
}

describe('MailReminders', () => {
  it('is not there on a server that sends no mail', async () => {
    const { section } = await open([get({ ...off, available: false })])
    expect(section.find('section').exists()).toBe(false)
  })

  it('stays away there when a later look fails', async () => {
    let there = true
    const { section } = await open([
      {
        method: 'GET',
        path: '/api/account/mail',
        respond: () =>
          there
            ? jsonResponse(200, { ...off, available: false })
            : jsonResponse(500, { code: 'server_error' }),
      },
    ])
    there = false
    await useAccountMailStore().load()
    await flushPromises()
    expect(useAccountMailStore().error).toBe('server_error')
    expect(section.find('section').exists()).toBe(false)
  })

  it('says that others can read the title before it is turned on, and sends the language and zone', async () => {
    const { section, input, flip, sent } = await open(
      [get(off), put({ ...on, language: 'nl' })],
      'nl',
    )
    expect(input().element.checked).toBe(false)
    expect(section.text()).toContain('kan elke mailserver onderweg die lezen')

    await flip(true)

    expect(sent()).toEqual(['PUT {"language":"nl","timeZone":"Europe/Amsterdam"}'])
    expect(input().element.checked).toBe(true)
    expect(section.get('[data-testid="mail-reminders-how"]').text()).toBe(
      'De mails zijn in deze taal en tijdzone: Nederlands, Europe/Amsterdam.',
    )
    expect(section.find('[data-testid="mail-reminders-here"]').exists()).toBe(false)
  })

  it('turns off', async () => {
    const { section, input, flip, sent } = await open([
      get(on),
      {
        method: 'DELETE',
        path: '/api/account/mail/reminders',
        respond: () => jsonResponse(204),
      },
    ])
    expect(input().element.checked).toBe(true)
    await flip(false)
    expect(sent()).toEqual(['DELETE {}'])
    expect(input().element.checked).toBe(false)
    expect(section.find('[data-testid="mail-reminders-how"]').exists()).toBe(false)
  })

  it('shows what is true when it could not be changed', async () => {
    const { section, input, flip } = await open([
      get(off),
      refused('PUT', '/api/account/mail/reminders', 409, 'mail_off'),
    ])
    await flip(true)
    expect(input().element.checked).toBe(false)
    expect(section.get('[role="alert"]').text()).toBe('This server sends no mail.')
  })

  it.each([
    [{ timeZone: 'Asia/Tokyo' }, 'Use those of this browser: English, Europe/Amsterdam'],
    [{ language: 'nl' }, 'Use those of this browser: English, Europe/Amsterdam'],
  ])('takes over this browser’s language and zone when asked (%o)', async (over, text) => {
    const { section, sent } = await open([get({ ...on, ...over }), put(on)])
    const button = section.get('[data-testid="mail-reminders-here"]')
    expect(button.text()).toBe(text)

    await button.trigger('click')
    await flushPromises()

    expect(sent()).toEqual(['PUT {"language":"en","timeZone":"Europe/Amsterdam"}'])
    expect(section.find('[data-testid="mail-reminders-here"]').exists()).toBe(false)
  })

  it('says when it could not be read, and reads it when asked again', async () => {
    let there = false
    const { section, input } = await open([
      {
        method: 'GET',
        path: '/api/account/mail',
        respond: () =>
          there ? jsonResponse(200, on) : jsonResponse(500, { code: 'server_error' }),
      },
    ])
    expect(section.get('[role="alert"]').text()).toContain('could not be read')
    there = true
    await section.get('button').trigger('click')
    await flushPromises()
    expect(input().element.checked).toBe(true)
  })
})
