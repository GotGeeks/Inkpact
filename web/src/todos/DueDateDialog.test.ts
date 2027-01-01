import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'
import DueDateDialog from './DueDateDialog.vue'

let wrapper: VueWrapper | null = null

beforeEach(() => vi.useFakeTimers({ now: new Date(2027, 0, 31, 15, 20), toFake: ['Date'] }))
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.useRealTimers()
})

async function open(dueAt?: string, locale: 'en' | 'nl' = 'en') {
  const mounted = mount(DueDateDialog, {
    props: { open: true, dueAt },
    attachTo: document.body,
    global: { plugins: [createAppI18n(locale)] },
  })
  wrapper = mounted
  await flushPromises()
  return mounted
}

const dialog = () => document.body.querySelector<HTMLElement>('[data-testid="due-dialog"]')!
const month = () => dialog().querySelector('[data-testid="due-month"]')!.textContent!.trim()
const time = () => dialog().querySelector<HTMLInputElement>('#due-time')!
const day = (date: string) =>
  dialog().querySelector<HTMLElement>(`[data-value="${date}"]:not([data-outside-view])`)!
const selected = () =>
  [...dialog().querySelectorAll<HTMLElement>('[role="gridcell"] [data-selected]')].map(
    (el) => el.dataset.value,
  )

async function setTime(value: string) {
  time().value = value
  time().dispatchEvent(new Event('input', { bubbles: true }))
  await flushPromises()
}

async function save() {
  dialog()
    .querySelector('form')!
    .dispatchEvent(new Event('submit', { cancelable: true }))
  await flushPromises()
}

describe('DueDateDialog', () => {
  it('starts on tomorrow morning for a to-do without a due date, with the focus on that day', async () => {
    const mounted = await open()

    // Tomorrow is in the next month.
    expect(month()).toBe('February 2027')
    expect(selected()).toEqual(['2027-02-01'])
    expect(time().value).toBe('09:00')
    expect(document.activeElement).toBe(day('2027-02-01'))

    await save()
    expect(mounted.emitted('save')).toEqual([[new Date(2027, 1, 1, 9).toISOString()]])
  })

  it('shows the due date there is, and gives back the day and the time that are chosen', async () => {
    const mounted = await open(new Date(2099, 2, 5, 10, 30).toISOString())
    expect(month()).toBe('March 2099')
    expect(selected()).toEqual(['2099-03-05'])
    expect(time().value).toBe('10:30')

    dialog().querySelector<HTMLButtonElement>('button[aria-label="Next month"]')!.click()
    await flushPromises()
    expect(month()).toBe('April 2099')
    day('2099-04-02').click()
    await setTime('08:15')
    await save()

    expect(mounted.emitted('save')).toEqual([[new Date(2099, 3, 2, 8, 15).toISOString()]])
  })

  it('keeps the day when it is pressed again', async () => {
    await open(new Date(2099, 2, 5, 10, 30).toISOString())

    day('2099-03-05').click()
    await flushPromises()

    expect(selected()).toEqual(['2099-03-05'])
  })

  it('always shows six weeks, which start on a Monday, in the language of the app', async () => {
    await open(new Date(2027, 1, 10, 9).toISOString(), 'nl')

    expect(month()).toBe('februari 2027')
    expect([...dialog().querySelectorAll('th')].map((el) => el.textContent!.trim())).toEqual([
      'ma',
      'di',
      'wo',
      'do',
      'vr',
      'za',
      'zo',
    ])
    // February 2027 is exactly four weeks.
    expect(dialog().querySelectorAll('tbody tr')).toHaveLength(6)
    expect(day('2027-02-10').getAttribute('aria-label')).toBe('woensdag 10 februari 2027')
  })

  it('says so when the time is not whole, and saves nothing until it is', async () => {
    const mounted = await open()

    await setTime('')
    await save()
    expect(mounted.emitted('save')).toBeUndefined()
    const error = dialog().querySelector('[role="alert"]')!
    expect(error.textContent!.trim()).toBe('Choose a whole date and time.')
    expect(time().getAttribute('aria-describedby')).toBe(error.id)
    expect(document.activeElement).toBe(time())

    await setTime('12:00')
    expect(dialog().querySelector('[role="alert"]')).toBeNull()
    await save()
    expect(mounted.emitted('save')).toHaveLength(1)
  })

  it('forgets what was chosen and not saved when it opens again', async () => {
    const dueAt = new Date(2099, 2, 5, 10, 30).toISOString()
    const mounted = await open(dueAt)
    day('2099-03-20').click()
    await setTime('23:00')

    await mounted.setProps({ open: false })
    await mounted.setProps({ open: true })
    await flushPromises()

    expect(selected()).toEqual(['2099-03-05'])
    expect(time().value).toBe('10:30')
  })
})
