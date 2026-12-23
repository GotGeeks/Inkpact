import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { locales, type Locale } from '../i18n'
import { jsonResponse } from '../testing/helpers'
import BackupsSection from './BackupsSection.vue'
import { openPart, status, words } from './testing'
import type { BackupState } from './types'

let wrapper: Awaited<ReturnType<typeof openPart>>['wrapper'] | null = null
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

const dump = (kind: string, at: string) => ({
  name: `inkpact-${at.replace(/\D/g, '')}-${kind}.dump`,
  at,
  kind,
  bytes: 1_500_000,
})
const daily = dump('daily', '2026-12-22T03:00:00Z')
const madeNow = dump('manual', '2026-12-23T12:00:00Z')
const calm: BackupState = { daily: true, keep: 7, running: false, failure: null, dumps: [daily] }

/** A server that answers these in turn, and the last one from then on; `post` is what a press of the button answers. */
async function open(
  answers: (BackupState | 'away')[],
  options: { post?: () => Response | Promise<Response>; locale?: Locale } = {},
) {
  let turn = 0
  const part = await openPart(
    BackupsSection,
    [
      {
        method: 'GET',
        path: '/api/admin/backups',
        respond: () => {
          const answer = answers[Math.min(turn++, answers.length - 1)]!
          return answer === 'away'
            ? Promise.reject(new TypeError('Failed'))
            : jsonResponse(200, answer)
        },
      },
      {
        method: 'POST',
        path: '/api/admin/backups',
        respond: options.post ?? (() => jsonResponse(202, { ...calm, running: true })),
      },
      { method: 'GET', path: '/api/admin/status', respond: () => jsonResponse(200, status()) },
    ],
    options.locale,
  )
  wrapper = part.wrapper
  const button = () =>
    part.wrapper
      .findAll('button')
      .find((b) => /^(Back up now|Nu een back-up maken)$/.test(b.text()))!
  const press = async () => {
    await button().trigger('click')
    await flushPromises()
  }
  const progress = () => part.wrapper.get('[data-testid="backup-progress"]').text()
  const later = async () => {
    await vi.advanceTimersByTimeAsync(2000)
    await flushPromises()
  }
  const failure = () => part.wrapper.find('[data-testid="backup-failure"]')
  return { ...part, button, press, progress, later, failure }
}

describe('BackupsSection', () => {
  it('lists the backups with when, why and how large', async () => {
    const { wrapper } = await open([
      {
        ...calm,
        dumps: [
          daily,
          dump('manual', '2026-12-21T12:00:00Z'),
          dump('migration', '2026-12-20T12:00:00Z'),
          dump('weekly', '2026-12-19T12:00:00Z'),
        ],
      },
    ])

    expect(wrapper.text()).toContain('backed up every day, and the newest 7 are kept')
    const rows = wrapper.findAll('[data-testid="dump"]').map((row) => words(row.text()))
    expect(rows[0]).toMatch(/Dec 22, 2026/)
    expect(rows[0]).toContain('Daily · 1.5 MB')
    expect(rows[0]).toContain(daily.name)
    expect(rows[1]).toContain('Made by hand')
    expect(rows[2]).toContain('Before an update')
    // One this page does not know yet.
    expect(rows[3]).toContain('weekly')
  })

  it.each<[Partial<BackupState>, string]>([
    [{ keep: 0 }, 'every backup is kept'],
    [{ keep: 1 }, 'the newest one is kept'],
    [{ daily: false }, 'The daily backup is off (Backup__Daily).'],
    [{ dumps: [] }, 'There are no backups yet.'],
    [{ dumps: null }, 'The folder with the backups cannot be read.'],
  ])('says so for %o', async (over, text) => {
    const { wrapper } = await open([{ ...calm, ...over }])

    expect(wrapper.text()).toContain(text)
  })

  it.each([...locales])('says why the last one was not made, in %s', async (locale) => {
    const failure = { reason: 'no_room', at: '2026-12-23T03:00:00Z' }
    const { failure: shown } = await open([{ ...calm, failure }], { locale })

    expect(shown().text()).toContain('2026')
    expect(shown().text()).toContain(
      locale === 'en' ? 'not enough room on the disk' : 'niet genoeg ruimte op de schijf',
    )
  })

  it('makes one, follows it until it is there, and reads how the server is doing again', async () => {
    const { press, progress, later, button, wrapper, calls } = await open([
      calm,
      { ...calm, running: true },
      { ...calm, dumps: [madeNow, daily] },
    ])
    expect(progress()).toBe('')

    await press()
    expect(progress()).toBe('Making a backup…')
    expect(button().attributes('aria-disabled')).toBe('true')
    // Pressing it again does not ask for a second one.
    await press()
    expect(calls().filter((call) => call.startsWith('POST'))).toHaveLength(1)

    await later()
    expect(progress()).toBe('Making a backup…')
    expect(calls()).not.toContain('GET /api/admin/status')
    await later()
    expect(progress()).toBe('The backup is made.')
    expect(wrapper.findAll('[data-testid="dump"]')).toHaveLength(2)
    expect(calls()).toContain('GET /api/admin/status')

    // And it stops looking.
    const asked = calls().length
    await later()
    expect(calls()).toHaveLength(asked)
  })

  it('says why it was not made, and not that it was', async () => {
    const failure = { reason: 'tool_missing', at: '2026-12-23T12:00:00Z' }
    const { press, progress, later, failure: shown } = await open([calm, { ...calm, failure }])

    await press()
    await later()

    expect(progress()).toBe('')
    expect(shown().text()).toContain('pg_dump')
  })

  it('follows the one that is being made already', async () => {
    const { press, progress, later, wrapper } = await open(
      [calm, { ...calm, running: true }, { ...calm, dumps: [madeNow, daily] }],
      { post: () => jsonResponse(409, { code: 'backup_running' }) },
    )

    await press()
    expect(progress()).toBe('Making a backup…')
    await later()
    expect(progress()).toBe('The backup is made.')
    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
  })

  it('asks again when the server was only looking whether one is due', async () => {
    const posts = [
      jsonResponse(409, { code: 'backup_running' }),
      jsonResponse(202, { ...calm, running: true }),
    ]
    const { press, progress, later, calls } = await open(
      [calm, calm, { ...calm, dumps: [madeNow, daily] }],
      { post: () => posts.shift()! },
    )

    await press()
    expect(calls().filter((call) => call.startsWith('POST'))).toHaveLength(2)
    expect(progress()).toBe('Making a backup…')
    await later()
    expect(progress()).toBe('The backup is made.')
  })

  it('does not say that one was made when none was', async () => {
    const { later, progress } = await open([{ ...calm, running: true }, calm])
    expect(progress()).toBe('Making a backup…')

    await later()
    expect(progress()).toBe('')
  })

  it('says so when the server keeps refusing', async () => {
    const { press, progress, wrapper } = await open([calm], {
      post: () => jsonResponse(409, { code: 'backup_running' }),
    })

    await press()
    expect(wrapper.get('[role="alert"]').text()).toBe('A backup is being made already.')
    expect(progress()).toBe('')
  })

  it('keeps looking at one that runs when the page opens, and stops when it is left', async () => {
    const { later, wrapper, calls } = await open([{ ...calm, running: true }])
    await later()
    expect(calls()).toHaveLength(2)

    wrapper.unmount()
    await later()
    expect(calls()).toHaveLength(2)
  })

  it('does not start looking again when an answer comes after the page was left', async () => {
    let answer!: (response: Response) => void
    const slow = new Promise<Response>((resolve) => (answer = resolve))
    const { button, later, wrapper, calls } = await open([calm], { post: () => slow })
    await button().trigger('click')
    const asked = calls().length

    wrapper.unmount()
    answer(jsonResponse(202, { ...calm, running: true }))
    await flushPromises()
    await later()

    expect(calls()).toHaveLength(asked)
  })

  it('goes on following one after an answer that did not come', async () => {
    const { press, later, wrapper, progress } = await open([
      calm,
      'away',
      'away',
      { ...calm, dumps: [madeNow, daily] },
    ])

    await press()
    await later()
    expect(wrapper.get('[role="alert"]').text()).toContain('Could not reach the server.')

    await later()
    await later()
    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
    expect(progress()).toBe('The backup is made.')
  })

  it('says so when the first look fails, and tries again', async () => {
    const { wrapper } = await open(['away', calm])

    expect(wrapper.get('[role="alert"]').text()).toContain('Could not reach the server.')
    expect(wrapper.find('[data-testid="backup-progress"]').exists()).toBe(false)

    await wrapper.get('[role="alert"] button').trigger('click')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
    expect(wrapper.findAll('[data-testid="dump"]')).toHaveLength(1)
  })
})
