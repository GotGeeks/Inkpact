import { flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { jsonResponse } from '../testing/helpers'
import { useAccountMailStore, type AccountMail } from './accountMail'
import { useAuthStore } from './auth'

const off: AccountMail = { available: true, reminders: false, language: null, timeZone: null }
const on: AccountMail = {
  available: true,
  reminders: true,
  language: 'en',
  timeZone: 'Asia/Tokyo',
}

const jos = { id: '1', email: 'jos@example.com', displayName: 'Jos', isAdmin: false }
const robin = { ...jos, id: 'r', displayName: 'Robin' }

/** A server that keeps the switch; `calls` has what changed it. */
function server(stored: AccountMail) {
  const calls: string[] = []
  const state = { stored, reads: 0 }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const method = init?.method ?? 'GET'
      if (method === 'GET') {
        state.reads++
        return jsonResponse(200, state.stored)
      }
      calls.push(`${method} ${String(input)} ${String(init?.body)}`)
      if (method === 'DELETE') {
        state.stored = off
        return jsonResponse(204)
      }
      state.stored = { ...on, ...(JSON.parse(String(init!.body)) as Partial<AccountMail>) }
      return jsonResponse(200, state.stored)
    }),
  )
  return { calls, state }
}

beforeEach(() => {
  setActivePinia(createPinia())
  useAuthStore().user = jos
})
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('the mails of an account', () => {
  it('are read once for two who ask at the same time, and again after that', async () => {
    const { state } = server(on)
    const mail = useAccountMailStore()

    await Promise.all([mail.load(), mail.load()])
    expect(mail.current).toEqual(on)
    expect(state.reads).toBe(1)
    await mail.load()
    expect(state.reads).toBe(2)
  })

  it('are of nobody else after another person signed in', async () => {
    server(on)
    const mail = useAccountMailStore()
    await mail.load()

    useAuthStore().user = robin
    expect(mail.current).toBeNull()
    useAuthStore().user = null
    expect(mail.current).toBeNull()
    await mail.load()
    expect(mail.current).toBeNull()
  })

  it('say when they could not be read', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))
    const mail = useAccountMailStore()
    await mail.load()
    expect(mail.error).toBe('network_error')
  })

  it('follow the language of the app, in the zone they had', async () => {
    const { calls } = server(on)
    const mail = useAccountMailStore()

    await mail.followLanguage('nl')

    expect(calls).toEqual([
      'PUT /api/account/mail/reminders {"language":"nl","timeZone":"Asia/Tokyo"}',
    ])
    expect(mail.current?.language).toBe('nl')
    await mail.followLanguage('nl')
    expect(calls).toHaveLength(1)
  })

  it('are not turned on by another language', async () => {
    const { calls } = server(off)
    await useAccountMailStore().followLanguage('nl')
    expect(calls).toEqual([])
  })

  it('end in the last language of two quick changes', async () => {
    const { state } = server(on)
    const mail = useAccountMailStore()

    void mail.followLanguage('nl')
    void mail.followLanguage('en')
    await flushPromises()

    expect(state.stored.language).toBe('en')
    expect(mail.current?.language).toBe('en')
  })

  it('show the last change, also when an older answer was still on its way', async () => {
    let answerSlow!: (response: Response) => void
    const slow = new Promise<Response>((resolve) => (answerSlow = resolve))
    let reads = 0
    vi.stubGlobal(
      'fetch',
      vi.fn(async (_: RequestInfo | URL, init?: RequestInit) => {
        if (init?.method === 'PUT') return jsonResponse(200, on)
        return ++reads === 1 ? jsonResponse(200, off) : slow
      }),
    )
    const mail = useAccountMailStore()
    await mail.load()

    const reading = mail.load()
    const turning = mail.turnOn('en', 'Asia/Tokyo')
    await flushPromises()
    answerSlow(jsonResponse(200, off))
    await Promise.all([reading, turning])

    expect(mail.current?.reminders).toBe(true)
  })

  it('do not stop the app when the language cannot be stored', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')))
    const logged = vi.spyOn(console, 'error').mockImplementation(() => undefined)
    await useAccountMailStore().followLanguage('nl')
    expect(logged).toHaveBeenCalledOnce()
  })
})
