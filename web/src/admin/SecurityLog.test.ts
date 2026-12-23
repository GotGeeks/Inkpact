import { flushPromises } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Locale } from '../i18n'
import { jsonResponse } from '../testing/helpers'
import SecurityLog from './SecurityLog.vue'
import { account, administrator, get, offline, openPart, robin, words } from './testing'
import type { AuditLine } from './types'

let wrapper: Awaited<ReturnType<typeof openPart>>['wrapper'] | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

const firefox = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:145.0) Gecko/20100101 Firefox/145.0'
const event = (id: number, over: Partial<AuditLine> = {}): AuditLine => ({
  id,
  at: '2026-12-01T10:00:05Z',
  type: 'login_succeeded',
  person: robin,
  email: null,
  ip: '192.0.2.7',
  userAgent: firefox,
  workspace: null,
  page: null,
  ...over,
})

type Answer = { events: AuditLine[]; next: number | null } | 'away'
const people = get('/api/admin/people', { people: [administrator, account()] })

/** A log that answers by its query (`''`, `?kind=sharing`); a promise holds an answer back. */
async function open(
  log: Record<string, Answer | Promise<Answer>>,
  options: { locale?: Locale; people?: typeof people } = {},
) {
  const part = await openPart(
    SecurityLog,
    [
      options.people ?? people,
      ...Object.entries(log).map(([query, answer]) => ({
        method: 'GET',
        path: `/api/admin/audit${query}`,
        respond: async () => {
          const given = await answer
          if (given === 'away') throw new TypeError('Failed')
          return jsonResponse(200, given)
        },
      })),
    ],
    options.locale,
  )
  wrapper = part.wrapper
  const lines = () => part.wrapper.findAll('[data-testid="event"]').map((row) => words(row.text()))
  const older = () => part.wrapper.findAll('button').find((b) => b.text() === 'Show older')
  const choose = async (filter: 'person' | 'kind', text: string) => {
    const trigger = part.wrapper.get(`[data-testid="log-${filter}"]`)
    ;(trigger.element as HTMLElement).focus()
    await trigger.trigger('keydown', { key: 'ArrowDown' })
    await flushPromises()
    const item = [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')].find(
      (el) => el.textContent?.trim() === text,
    )!
    item.click()
    await flushPromises()
  }
  return { ...part, lines, older, choose }
}

describe('SecurityLog', () => {
  it('says what happened, when, from where and on what', async () => {
    const { lines, wrapper } = await open({
      '': {
        events: [
          event(3),
          event(2, { userAgent: 'curl/8.9.1' }),
          event(1, { type: 'password_reset', ip: null, userAgent: null }),
        ],
        next: null,
      },
    })

    expect(lines()[0]).toMatch(
      /^Robin signed in ?Dec 1, 2026.+ · 192\.0\.2\.7 · Firefox on Windows$/,
    )
    // As it was stored, for whoever needs it.
    expect(wrapper.find(`[title="${firefox}"]`).exists()).toBe(true)
    // No browser with a name: its own words.
    expect(lines()[1]).toMatch(/192\.0\.2\.7 ?curl\/8\.9\.1$/)
    expect(lines()[2]).toMatch(/^The password of Robin was reset on the server ?Dec 1, 2026[^·]*$/)
  })

  it('shows older lines under the ones that are there, and moves the focus to them', async () => {
    const { lines, older, wrapper } = await open({
      '': { events: [event(9), event(8)], next: 8 },
      '?before=8': { events: [event(7, { type: 'logout' })], next: null },
    })

    await older()!.trigger('click')
    await flushPromises()

    expect(lines()).toHaveLength(3)
    expect(lines()[2]).toContain('Robin signed out')
    expect(document.activeElement).toBe(wrapper.findAll('[data-testid="event"]')[2]!.element)
    expect(older()).toBeUndefined()
  })

  it('filters by person and by kind, together, and pages within them', async () => {
    const { choose, lines, older, calls } = await open({
      '': { events: [event(9)], next: 9 },
      '?person=r': { events: [event(8)], next: null },
      '?person=r&kind=sharing': { events: [event(7, { type: 'link_created' })], next: 7 },
      '?before=7&person=r&kind=sharing': { events: [], next: null },
    })

    await choose('person', 'Robin')
    expect(calls().at(-1)).toBe('GET /api/admin/audit?person=r')
    await choose('kind', 'Sharing')
    expect(lines()).toHaveLength(1)
    expect(lines()[0]).toContain('made a share link')

    await older()!.trigger('click')
    await flushPromises()
    expect(calls().at(-1)).toBe('GET /api/admin/audit?before=7&person=r&kind=sharing')

    await choose('person', 'Everyone')
    expect(calls().at(-1)).toBe('GET /api/admin/audit?kind=sharing')
  })

  it('never shows the answer of a filter that was left', async () => {
    let answer!: (value: Answer) => void
    const slow = new Promise<Answer>((resolve) => (answer = resolve))
    const { choose, lines } = await open({
      '': { events: [event(9)], next: null },
      '?kind=sharing': slow,
      '?kind=accounts': { events: [event(5, { type: 'password_changed' })], next: null },
    })

    await choose('kind', 'Sharing')
    await choose('kind', 'Accounts')
    answer({ events: [event(4, { type: 'link_created' })], next: 4 })
    await flushPromises()

    expect(lines()).toHaveLength(1)
    expect(lines()[0]).toContain('Robin changed their password')
  })

  it('says that there is nothing, in Dutch too', async () => {
    const { wrapper } = await open({ '': { events: [], next: null } }, { locale: 'nl' })

    expect(wrapper.text()).toContain('Hier is niets.')
  })

  it('keeps what is there when older lines cannot be read, and tries those again', async () => {
    const answers: Record<string, Answer> = {
      '': { events: [event(9)], next: 9 },
      '?before=9': 'away',
    }
    const { lines, older, wrapper, calls } = await open(answers)

    await older()!.trigger('click')
    await flushPromises()
    expect(lines()).toHaveLength(1)
    expect(wrapper.get('[role="alert"]').text()).toContain('Could not reach the server.')

    await wrapper.get('[role="alert"] button').trigger('click')
    await flushPromises()
    expect(calls().slice(-2)).toEqual([
      'GET /api/admin/audit?before=9',
      'GET /api/admin/audit?before=9',
    ])
  })

  it('says so when the log cannot be read', async () => {
    const { wrapper } = await open({ '': 'away' })

    expect(wrapper.get('[role="alert"]').text()).toContain('Could not reach the server.')
    expect(wrapper.text()).not.toContain('Nothing here.')
  })

  it('works without the list of people, only without that filter', async () => {
    const { lines } = await open(
      { '': { events: [event(9)], next: null } },
      { people: offline('GET', '/api/admin/people') },
    )

    expect(lines()).toHaveLength(1)
  })
})
