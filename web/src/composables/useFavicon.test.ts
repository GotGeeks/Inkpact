import { mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import { BUSY_COLORS, LOGO_FILE, OFFLINE_COLORS, TILE_COLORS } from '../brand/mark'
import { useActivityStore } from '../stores/activity'
import { useAuthStore } from '../stores/auth'
import { useSyncStore } from '../stores/sync'
import { BUSY_AFTER_MS, MIN_VISIBLE_MS, OFFLINE_AFTER_MS, useFavicon } from './useFavicon'

type PageSync = ReturnType<typeof useSyncStore>['pages'][string]

let wrapper: VueWrapper | null = null
/** The pictures made, by their address. */
let pictures: Map<string, Blob>
let online: boolean

beforeEach(() => {
  setActivePinia(createPinia())
  vi.useFakeTimers()
  pictures = new Map()
  online = true
  vi.spyOn(navigator, 'onLine', 'get').mockImplementation(() => online)
  URL.createObjectURL = vi.fn((blob: Blob) => {
    const address = `blob:http://localhost/${pictures.size}`
    pictures.set(address, blob)
    return address
  })
  URL.revokeObjectURL = vi.fn((address: string) => void pictures.delete(address))
  document.head.innerHTML =
    '<link rel="icon" href="/favicon.ico" sizes="32x32">' +
    `<link rel="icon" type="image/svg+xml" href="${LOGO_FILE}">`
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.head.innerHTML = ''
  vi.useRealTimers()
  vi.restoreAllMocks()
})

const link = () => document.querySelector<HTMLLinkElement>('link[type="image/svg+xml"]')!
const status = () => link().dataset.status ?? 'idle'

const start = () =>
  (wrapper = mount({
    setup: () => useFavicon(),
    render: () => null,
  }))

/** A page that is open, in step with the server unless said otherwise. */
function openPage(page: Partial<PageSync> = {}) {
  const sync = useSyncStore()
  sync.pages = {
    a: {
      state: 'synced',
      readOnly: false,
      unsent: false,
      firstSyncBytes: null,
      hasContent: true,
      ...page,
    } as PageSync,
  }
  return sync
}

async function wait(ms: number) {
  await nextTick()
  await vi.advanceTimersByTimeAsync(ms)
}

describe('the icon in the tab', () => {
  it('stays the logo where no page is open, such as signing in', async () => {
    start()

    await wait(5000)

    expect(useSyncStore().display).toBe('connecting')
    expect(link().getAttribute('href')).toBe(LOGO_FILE)
  })

  it('shows at once that the app is connecting, long enough to see it', async () => {
    const sync = openPage({ state: 'syncing' })
    start()
    expect(status()).toBe('busy')
    expect(await pictures.get(link().href)!.text()).toContain(BUSY_COLORS.tile)

    openPage()
    sync.connection = 'open'
    await wait(MIN_VISIBLE_MS - 50)
    expect(status()).toBe('busy')

    await wait(50)
    expect(status()).toBe('idle')
    expect(await pictures.get(link().href)!.text()).toContain(TILE_COLORS.tile)
  })

  it('shows at once that the first page is opening, though the socket was open before it, and not for a later one', async () => {
    const sync = useSyncStore()
    sync.connection = 'open'
    start()
    await wait(0)
    expect(status()).toBe('idle')

    openPage({ state: 'syncing' })
    await wait(0)
    expect(status()).toBe('busy')
    openPage()
    await wait(MIN_VISIBLE_MS)
    expect(status()).toBe('idle')

    openPage({ state: 'syncing' })
    await wait(BUSY_AFTER_MS - 100)
    expect(status()).toBe('idle')
  })

  it('does not blink with every letter, and shows what takes longer', async () => {
    const sync = openPage()
    sync.connection = 'open'
    start()

    for (let letter = 0; letter < 5; letter++) {
      openPage({ unsent: true })
      await wait(BUSY_AFTER_MS - 100)
      openPage()
      await wait(20)
      expect(status()).toBe('idle')
    }

    openPage({ unsent: true })
    await wait(BUSY_AFTER_MS)
    expect(status()).toBe('busy')
  })

  it('shows an upload or an import until it is done', async () => {
    start()
    const activity = useActivityStore()

    activity.running++
    await wait(BUSY_AFTER_MS)
    expect(status()).toBe('busy')

    await wait(60_000)
    activity.running--
    await wait(0)
    expect(status()).toBe('idle')
  })

  it('goes grey without a connection, and stays so while the app tries again', async () => {
    const sync = openPage()
    sync.connection = 'open'
    start()

    openPage({ state: 'syncing', unsent: true })
    sync.connection = 'offline'
    await wait(OFFLINE_AFTER_MS)
    expect(status()).toBe('offline')
    expect(await pictures.get(link().href)!.text()).toContain(OFFLINE_COLORS.tile)

    for (let attempt = 0; attempt < 3; attempt++) {
      sync.connection = 'connecting'
      await wait(2000)
      expect(status()).toBe('offline')
      sync.connection = 'offline'
      await wait(2000)
      expect(status()).toBe('offline')
    }

    sync.connection = 'open'
    openPage()
    await wait(0)
    expect(status()).toBe('idle')
  })

  it('says nothing about a connection that is back in a moment', async () => {
    const sync = openPage()
    sync.connection = 'open'
    start()

    sync.connection = 'offline'
    await wait(OFFLINE_AFTER_MS - 100)
    sync.connection = 'open'
    await wait(5000)

    expect(link().getAttribute('href')).toBe(LOGO_FILE)
  })

  it('is grey without a page too, when the browser or the app has no connection', async () => {
    start()
    online = false
    window.dispatchEvent(new Event('offline'))
    await wait(OFFLINE_AFTER_MS)
    expect(status()).toBe('offline')

    online = true
    window.dispatchEvent(new Event('online'))
    await wait(MIN_VISIBLE_MS)
    expect(status()).toBe('idle')

    useAuthStore().offline = true
    await wait(OFFLINE_AFTER_MS)
    expect(status()).toBe('offline')
  })

  it('forgets a lost connection when the person signs out', async () => {
    const sync = openPage()
    sync.connection = 'offline'
    start()
    sync.connection = 'connecting'
    await wait(OFFLINE_AFTER_MS)
    expect(status()).toBe('offline')

    sync.pages = {}
    await wait(MIN_VISIBLE_MS)
    expect(status()).toBe('idle')

    openPage({ state: 'syncing' })
    await wait(0)
    expect(status()).toBe('busy')
  })

  it('puts the logo back and keeps no pictures when the app goes', async () => {
    openPage({ state: 'syncing' })
    start()
    expect(pictures.size).toBe(1)

    wrapper!.unmount()
    wrapper = null

    expect(link().getAttribute('href')).toContain(LOGO_FILE)
    expect(pictures.size).toBe(0)
  })

  it('does without the link', () => {
    document.head.innerHTML = ''

    expect(() => start()).not.toThrow()
  })
})
