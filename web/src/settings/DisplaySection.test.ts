import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'
import { followLocale } from '../push/devicePush'
import DisplaySection from './DisplaySection.vue'

// This device's reminders: the browser's subscription, which jsdom has none of.
vi.mock('../push/devicePush', async (original) => ({
  ...(await original<typeof import('../push/devicePush')>()),
  followLocale: vi.fn(),
}))

let wrapper: VueWrapper | null = null
beforeEach(() => {
  vi.mocked(followLocale).mockReset().mockResolvedValue(undefined)
  localStorage.clear()
  document.documentElement.removeAttribute('data-theme')
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.restoreAllMocks()
})

function open() {
  const i18n = createAppI18n('en')
  wrapper = mount(DisplaySection, { global: { plugins: [createPinia(), i18n] } })
  return i18n
}
/** The choices of a group with whether each is the one that is on. */
const choices = (group: number) =>
  wrapper!
    .findAll('fieldset')
    [group]!.findAll('label')
    .map((label) => [label.text(), (label.get('input').element as HTMLInputElement).checked])
async function choose(value: string) {
  await wrapper!.get(`input[value="${value}"]`).setValue()
  await flushPromises()
}

describe('DisplaySection', () => {
  it('offers both languages and three themes, with what is on now marked', () => {
    open()

    expect(wrapper!.findAll('legend').map((legend) => legend.text())).toEqual(['Language', 'Theme'])
    expect(choices(0)).toEqual([
      ['English', true],
      ['Nederlands', false],
    ])
    expect(choices(1)).toEqual([
      ['System', true],
      ['Light', false],
      ['Dark', false],
    ])
  })

  it('switches the language at once, remembers it, and has this device’s reminders follow', async () => {
    const i18n = open()

    await choose('nl')

    expect(i18n.global.locale.value).toBe('nl')
    expect(localStorage.getItem('inkpact.locale')).toBe('nl')
    expect(document.documentElement.lang).toBe('nl')
    expect(followLocale).toHaveBeenCalledExactlyOnceWith(expect.anything(), 'nl')
    expect(wrapper!.get('h2').text()).toBe('Taal en thema')
    expect(choices(0)).toEqual([
      ['English', false],
      ['Nederlands', true],
    ])
  })

  it('switches the language also when the reminders cannot follow', async () => {
    const logged = vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.mocked(followLocale).mockRejectedValue(new Error('no worker'))
    const i18n = open()

    await choose('nl')

    expect(i18n.global.locale.value).toBe('nl')
    expect(logged).toHaveBeenCalledWith(
      'The language of reminders could not be changed',
      expect.any(Error),
    )
  })

  it('switches the theme on the page and remembers it for this device', async () => {
    open()

    await choose('light')

    expect(document.documentElement.getAttribute('data-theme')).toBe('light')
    expect(localStorage.getItem('inkpact.theme')).toBe('light')
  })

  it('shows the theme chosen before, and System removes it again', async () => {
    localStorage.setItem('inkpact.theme', 'dark')
    document.documentElement.setAttribute('data-theme', 'dark')
    open()
    expect(choices(1)[2]).toEqual(['Dark', true])

    await choose('system')

    expect(document.documentElement.hasAttribute('data-theme')).toBe(false)
    expect(localStorage.getItem('inkpact.theme')).toBeNull()
  })
})
