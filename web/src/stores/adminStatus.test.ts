import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { status } from '../admin/testing'
import { jsonResponse } from '../testing/helpers'
import { useAdminStatusStore } from './adminStatus'
import { useAuthStore } from './auth'

function signIn(id: string, isAdmin = true) {
  useAuthStore().user = { id, email: `${id}@example.com`, displayName: id, isAdmin }
}
function server(answer: () => Response | Promise<Response>) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
    if (String(input) !== '/api/admin/status') throw new Error(`Unexpected: ${String(input)}`)
    return answer()
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}
const trouble = status({ attention: [{ code: 'backup_overdue' }] })

beforeEach(() => setActivePinia(createPinia()))
afterEach(() => vi.unstubAllGlobals())

describe('useAdminStatusStore', () => {
  it('asks once per person, and again when told to', async () => {
    signIn('a')
    const answers = [trouble, status()]
    const fetchMock = server(() => jsonResponse(200, answers.shift()))
    const store = useAdminStatusStore()

    await Promise.all([store.load(), store.load()])
    await store.load()
    expect(fetchMock).toHaveBeenCalledOnce()
    expect(store.needsAttention).toBe(true)

    await store.load(true)
    expect(fetchMock).toHaveBeenCalledTimes(2)
    expect(store.needsAttention).toBe(false)
  })

  it('asks nothing for someone who is not the administrator', async () => {
    signIn('a', false)
    const fetchMock = server(() => jsonResponse(200, trouble))

    await useAdminStatusStore().load(true)

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it.each([true, false])(
    'shows nobody what was answered to someone else (administrator: %s)',
    async (isAdmin) => {
      signIn('a')
      let answer!: (response: Response) => void
      server(() => new Promise((resolve) => (answer = resolve)))
      const store = useAdminStatusStore()
      const loading = store.load()
      await vi.waitFor(() => expect(answer).toBeDefined())

      signIn('b', isAdmin)
      answer(jsonResponse(200, trouble))
      await loading

      expect(store.info).toBeNull()
      expect(store.needsAttention).toBe(false)
    },
  )

  it('keeps the newest answer when an older one comes later', async () => {
    signIn('a')
    const waiting: ((response: Response) => void)[] = []
    server(() => new Promise((resolve) => waiting.push(resolve)))
    const store = useAdminStatusStore()
    const both = [store.load(), store.load(true)]
    await vi.waitFor(() => expect(waiting).toHaveLength(2))

    waiting[1]!(jsonResponse(200, status()))
    waiting[0]!(jsonResponse(200, trouble))
    await Promise.all(both)

    expect(store.info?.attention).toEqual([])
  })

  it('has no dot for a server it could not ask, and asks again the next time', async () => {
    signIn('a')
    let away = true
    server(() => (away ? Promise.reject(new TypeError('Failed')) : jsonResponse(200, trouble)))
    const store = useAdminStatusStore()

    await store.load()
    expect(store.error).toBe('network_error')
    expect(store.needsAttention).toBe(false)

    away = false
    await store.load()
    expect(store.error).toBeNull()
    expect(store.needsAttention).toBe(true)
  })
})
