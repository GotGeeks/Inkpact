import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../api'
import { createAppI18n, type Locale } from '../i18n'
import {
  pushSupport,
  remindersOn,
  sendTest,
  turnOff,
  turnOn,
  type PushSupport,
} from '../push/devicePush'
import RemindersSection from './RemindersSection.vue'

// The browser and the server stand behind these; devicePush.test.ts tests them with a fake browser.
vi.mock('../push/devicePush', () => ({
  browserEnvironment: () => ({}),
  pushSupport: vi.fn(),
  remindersOn: vi.fn(),
  turnOn: vi.fn(),
  turnOff: vi.fn(),
  sendTest: vi.fn(),
}))

let wrapper: VueWrapper | null = null

beforeEach(() => {
  vi.mocked(pushSupport).mockReset().mockReturnValue('ready')
  vi.mocked(remindersOn).mockReset().mockResolvedValue(false)
  vi.mocked(turnOn).mockReset().mockResolvedValue('on')
  vi.mocked(turnOff).mockReset().mockResolvedValue(undefined)
  vi.mocked(sendTest).mockReset().mockResolvedValue(undefined)
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.restoreAllMocks()
})

async function open(locale: Locale = 'en') {
  wrapper = mount(RemindersSection, { global: { plugins: [createAppI18n(locale)] } })
  await flushPromises()
  const switchInput = () => wrapper!.find<HTMLInputElement>('[data-testid="reminders-switch"]')
  const testButton = () => wrapper!.find('[data-testid="reminders-test"]')
  const flip = async (checked: boolean) => {
    switchInput().element.checked = checked
    await switchInput().trigger('change')
    await flushPromises()
  }
  return { section: wrapper, switchInput, testButton, flip }
}

describe('RemindersSection', () => {
  it.each<[PushSupport, string, string]>([
    ['unsupported', 'reminders-unsupported', 'This browser cannot show reminders.'],
    ['homeScreen', 'reminders-home-screen', 'Add to Home Screen'],
    ['blocked', 'reminders-blocked', 'Notifications are blocked for Inkpact.'],
  ])('says why when the device cannot take reminders (%s)', async (support, testId, text) => {
    vi.mocked(pushSupport).mockReturnValue(support)
    const { section, switchInput } = await open()

    expect(section.get(`[data-testid="${testId}"]`).text()).toContain(text)
    expect(switchInput().exists()).toBe(false)
    expect(remindersOn).not.toHaveBeenCalled()
  })

  it('shows reminders off, with nothing to test', async () => {
    const { switchInput, testButton } = await open()
    expect(switchInput().attributes('role')).toBe('switch')
    expect(switchInput().element.checked).toBe(false)
    expect(testButton().exists()).toBe(false)
  })

  it('shows reminders on, with the test', async () => {
    vi.mocked(remindersOn).mockResolvedValue(true)
    const { switchInput, testButton } = await open()
    expect(switchInput().element.checked).toBe(true)
    expect(testButton().text()).toBe('Send a test notification')
  })

  it('says when it could not read whether reminders are on, and tries again', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.mocked(remindersOn).mockRejectedValueOnce(new ApiError(500, 'server_error'))
    const { section, switchInput } = await open()
    expect(section.get('[role="alert"]').text()).toContain(
      'Whether reminders are on could not be read.',
    )

    await section.get('[role="alert"] button').trigger('click')
    await flushPromises()
    expect(switchInput().exists()).toBe(true)
  })

  it('turns reminders on in the language of the page', async () => {
    const { switchInput, testButton, flip } = await open('nl')
    await flip(true)

    expect(turnOn).toHaveBeenCalledExactlyOnceWith(expect.anything(), 'nl')
    expect(switchInput().element.checked).toBe(true)
    expect(testButton().text()).toBe('Stuur een testmelding')
  })

  it('stays off and says so when permission was not given', async () => {
    vi.mocked(turnOn).mockResolvedValue('dismissed')
    const { section, switchInput, flip } = await open()
    await flip(true)

    expect(switchInput().element.checked).toBe(false)
    expect(section.text()).toContain('did not get permission')
  })

  it('stays off and says to try again while the device is still being set up', async () => {
    vi.mocked(turnOn).mockResolvedValue('notReady')
    const { section, switchInput, flip } = await open()
    await flip(true)

    expect(switchInput().element.checked).toBe(false)
    expect(section.get('[role="status"]').text()).toBe(
      'Inkpact is still being set up on this device. Try again in a moment.',
    )
  })

  it('says they are blocked once the person refused permission', async () => {
    vi.mocked(turnOn).mockResolvedValue('blocked')
    const { section, switchInput, flip } = await open()
    await flip(true)

    expect(switchInput().exists()).toBe(false)
    expect(section.find('[data-testid="reminders-blocked"]').exists()).toBe(true)
  })

  it('stays off and says why when the server refuses the subscription', async () => {
    vi.mocked(turnOn).mockRejectedValue(new ApiError(400, 'push_endpoint_not_allowed', 'endpoint'))
    const { section, switchInput, flip } = await open()
    await flip(true)

    expect(switchInput().element.checked).toBe(false)
    expect(section.get('[data-testid="reminders-error"]').text()).toContain(
      'not one the server sends to',
    )
  })

  it('turns reminders off', async () => {
    vi.mocked(remindersOn).mockResolvedValue(true)
    const { switchInput, testButton, flip } = await open()
    await flip(false)

    expect(turnOff).toHaveBeenCalledOnce()
    expect(switchInput().element.checked).toBe(false)
    expect(testButton().exists()).toBe(false)
  })

  it('stays on when they could not be turned off', async () => {
    vi.mocked(remindersOn).mockResolvedValue(true)
    vi.mocked(turnOff).mockRejectedValue(new ApiError(0, 'network_error'))
    const { section, switchInput, flip } = await open()
    await flip(false)

    expect(switchInput().element.checked).toBe(true)
    expect(section.find('[data-testid="reminders-error"]').exists()).toBe(true)
  })

  it('sends a test notification and says so', async () => {
    vi.mocked(remindersOn).mockResolvedValue(true)
    const { section, testButton } = await open()
    await testButton().trigger('click')
    await flushPromises()

    expect(sendTest).toHaveBeenCalledOnce()
    expect(section.text()).toContain('Sent. It should appear in a moment.')
  })

  it('shows reminders off when the test finds the server no longer has this device', async () => {
    vi.mocked(remindersOn).mockResolvedValue(true)
    vi.mocked(sendTest).mockRejectedValue(new ApiError(404, 'push_subscription_not_found'))
    const { section, switchInput, testButton } = await open()
    await testButton().trigger('click')
    await flushPromises()

    expect(switchInput().element.checked).toBe(false)
    expect(section.get('[data-testid="reminders-error"]').text()).toContain(
      'Reminders are off on this device now.',
    )
  })

  it('says when the push service did not take the test', async () => {
    vi.mocked(remindersOn).mockResolvedValue(true)
    vi.mocked(sendTest).mockRejectedValue(new ApiError(502, 'push_failed'))
    const { section, switchInput, testButton } = await open('nl')
    await testButton().trigger('click')
    await flushPromises()

    expect(switchInput().element.checked).toBe(true)
    expect(section.get('[data-testid="reminders-error"]').text()).toBe(
      'De pushdienst nam de melding niet aan. Probeer het later nog eens.',
    )
  })
})
