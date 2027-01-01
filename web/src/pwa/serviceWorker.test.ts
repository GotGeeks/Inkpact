import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { runInNewContext } from 'node:vm'
import { describe, expect, it, vi } from 'vitest'
import { createMemoryHistory } from 'vue-router'
import { pushTexts, workerSource } from '../../pwa/build'
import { createAppRouter } from '../router'

// The worker as the build writes it, without its list of files: run against a stand-in for its global scope.
const source = workerSource(
  readFileSync(resolve(import.meta.dirname, '../../pwa/service-worker.js'), 'utf8'),
  'test',
  [],
)

const appOrigin = 'https://notes.example'
const pageId = '0190a4c2-7b1e-7c3d-9e4f-5a6b7c8d9e0f'

/** Intl in one time zone, so a due time reads the same wherever the tests run. */
const amsterdamIntl = {
  ...Intl,
  DateTimeFormat: function (locale: string, options: Intl.DateTimeFormatOptions) {
    return new Intl.DateTimeFormat(locale, { ...options, timeZone: 'Europe/Amsterdam' })
  },
}

interface FakeWindow {
  id: string
  url: string
  focused?: boolean
  focus: ReturnType<typeof vi.fn>
  postMessage: ReturnType<typeof vi.fn>
}

function startWorker(
  windows: FakeWindow[] = [
    {
      id: 'tab',
      url: `${appOrigin}/`,
      focus: vi.fn().mockResolvedValue(undefined),
      postMessage: vi.fn(),
    },
  ],
) {
  const listeners = new Map<string, (event: unknown) => void>()
  const self = {
    location: { origin: appOrigin },
    addEventListener: (type: string, listener: (event: unknown) => void) =>
      listeners.set(type, listener),
    clients: {
      matchAll: vi.fn().mockResolvedValue(windows),
      openWindow: vi.fn().mockResolvedValue(null),
    },
    registration: { showNotification: vi.fn().mockResolvedValue(undefined) },
    skipWaiting: vi.fn().mockResolvedValue(undefined),
  }
  // The cache holds the app's page, and nothing else.
  const cache = { match: async (path: string) => (path === '/index.html' ? 'shell' : undefined) }
  const caches = { open: async () => cache }
  runInNewContext(source, { self, caches, Intl: amsterdamIntl, URL })

  async function dispatch(type: string, event: object) {
    const pending: Promise<unknown>[] = []
    listeners.get(type)!({
      ...event,
      waitUntil: (promise: Promise<unknown>) => pending.push(promise),
    })
    await Promise.all(pending)
  }

  async function send(origin: string) {
    await dispatch('message', {
      origin,
      data: { type: 'skip-waiting' },
      source: { id: 'tab', postMessage: vi.fn() },
    })
  }

  async function push(message: unknown) {
    await dispatch('push', {
      data: {
        json: () => (typeof message === 'string' ? JSON.parse(message) : message),
      },
    })
  }

  async function click(data: unknown) {
    const notification = { data, close: vi.fn() }
    await dispatch('notificationclick', { notification })
    return notification
  }

  /** What the worker answers when the browser opens this address; undefined when it leaves it to the network. */
  async function navigate(path: string) {
    const respondWith = vi.fn<(answer: Promise<unknown>) => void>()
    const request = { method: 'GET', mode: 'navigate', url: appOrigin + path }
    await dispatch('fetch', { request, respondWith })
    return respondWith.mock.calls[0]?.[0]
  }

  const shown = () =>
    self.registration.showNotification.mock.calls.map(
      ([title, options]) =>
        ({ title, ...(options as object) }) as { title: string } & NotificationOptions,
    )

  return { self, send, push, click, navigate, shown }
}

describe('service worker messages', () => {
  it('takes the update when a tab of the app asks', async () => {
    const { self, send } = startWorker()
    await send(appOrigin)
    expect(self.skipWaiting).toHaveBeenCalledOnce()
  })

  it('ignores a message from another origin', async () => {
    const { self, send } = startWorker()
    await send('https://elsewhere.example')
    expect(self.clients.matchAll).not.toHaveBeenCalled()
    expect(self.skipWaiting).not.toHaveBeenCalled()
  })
})

describe('opening an address without the server', () => {
  // These pages can do nothing without the server, so they are left to the network.
  const onlineOnly = [
    '/invite',
    '/invite/:token',
    '/s',
    '/s/:linkId/:pageId?',
    '/forgot-password',
    '/reset-password',
    '/confirm-email',
  ]
  const addresses = createAppRouter(createMemoryHistory())
    .getRoutes()
    .map((route) => route.path)
    .filter((path) => !path.includes('pathMatch'))
  const filledIn = (path: string) => path.replace(/:\w+\??/g, pageId)

  it.each(addresses.filter((path) => !onlineOnly.includes(path)))(
    'answers %s with the app',
    async (path) => {
      const { navigate } = startWorker()
      expect(await navigate(filledIn(path))).toBe('shell')
    },
  )

  it.each([...onlineOnly, '/api/auth/state', '/unknown'])(
    'leaves %s to the network',
    async (path) => {
      const { navigate } = startWorker()
      expect(addresses).toEqual(expect.arrayContaining(onlineOnly))
      expect(await navigate(filledIn(path))).toBeUndefined()
    },
  )
})

describe('push', () => {
  const reminder = {
    type: 'reminder',
    pageId,
    title: 'Pay the rent',
    dueAt: '2027-03-01T08:30:00Z',
    locale: 'en',
  }

  it('shows a reminder with its title and when it is due, in the device time zone', async () => {
    const { push, shown } = startWorker()
    await push(reminder)

    const [notification] = shown()
    expect(notification).toMatchObject({
      title: 'Pay the rent',
      tag: pageId,
      icon: '/icons/icon-192.png',
      badge: '/icons/badge-96.png',
      lang: 'en',
      data: { pageId },
    })
    expect(notification!.body).toMatch(/^Due Mar 1, 2027, 9:30\sAM$/)
  })

  it('says it in Dutch for a device that subscribed in Dutch', async () => {
    const { push, shown } = startWorker()
    await push({ ...reminder, locale: 'nl' })
    expect(shown()[0]!.body).toMatch(/^Deadline 1 mrt\.? 2027(,| om) 09:30$/)
  })

  it('falls back to English for a language it does not have, and names an untitled page', async () => {
    const { push, shown } = startWorker()
    await push({ ...reminder, title: '  ', locale: 'fr' })
    expect(shown()[0]).toMatchObject({ title: 'Untitled' })
    expect(shown()[0]!.body).toMatch(/^Due /)
  })

  it('takes "Untitled" from the Dutch texts in Dutch', async () => {
    const { push, shown } = startWorker()
    await push({ ...reminder, title: '', locale: 'nl' })
    expect(shown()[0]).toMatchObject({ title: 'Zonder titel' })
  })

  it('leaves out a page id that is not one, so a tap cannot open an address the message made up', async () => {
    const { push, shown } = startWorker()
    await push({ ...reminder, pageId: '../../logout' })
    expect(shown()[0]).toMatchObject({ tag: 'inkpact-reminder', data: { pageId: null } })
  })

  it('shows the test notification from Settings', async () => {
    const { push, shown } = startWorker()
    await push({ type: 'test', locale: 'nl' })
    expect(shown()[0]).toMatchObject({
      title: 'Inkpact',
      body: 'Herinneringen komen aan op dit apparaat.',
      tag: 'inkpact-test',
    })
  })

  it('shows nothing for a message it does not know or cannot read', async () => {
    const { push, shown } = startWorker()
    await push({ type: 'something-else' })
    await push('not json')
    expect(shown()).toEqual([])
  })
})

describe('a tap on a notification', () => {
  it('brings an open Inkpact window forward and asks it to open the page', async () => {
    const tab = {
      id: 'tab',
      url: `${appOrigin}/todos`,
      focus: vi.fn().mockResolvedValue(undefined),
      postMessage: vi.fn(),
    }
    const { self, click } = startWorker([tab])

    const notification = await click({ pageId })

    expect(notification.close).toHaveBeenCalledOnce()
    expect(tab.focus).toHaveBeenCalledOnce()
    expect(tab.postMessage).toHaveBeenCalledWith({ type: 'open-page', pageId })
    expect(self.clients.openWindow).not.toHaveBeenCalled()
  })

  it('takes the focused window of several', async () => {
    const other = {
      id: 'a',
      url: `${appOrigin}/trash`,
      focus: vi.fn().mockResolvedValue(undefined),
      postMessage: vi.fn(),
    }
    const focused = {
      id: 'b',
      url: `${appOrigin}/todos`,
      focused: true,
      focus: vi.fn().mockResolvedValue(undefined),
      postMessage: vi.fn(),
    }
    const { click } = startWorker([other, focused])
    await click({ pageId })
    expect(focused.postMessage).toHaveBeenCalledOnce()
    expect(other.postMessage).not.toHaveBeenCalled()
  })

  it('opens the page in the window when the browser refuses to focus it', async () => {
    const tab = {
      id: 'tab',
      url: `${appOrigin}/`,
      focus: vi.fn().mockRejectedValue(new Error('InvalidAccessError')),
      postMessage: vi.fn(),
    }
    const { click } = startWorker([tab])
    await click({ pageId })
    expect(tab.postMessage).toHaveBeenCalledWith({ type: 'open-page', pageId })
  })

  it('passes over a tab that is not the app, such as an attachment, and opens a new window', async () => {
    const attachment = {
      id: 'file',
      url: `${appOrigin}/api/attachments/0190a4c2-0000-7000-8000-000000000000`,
      focus: vi.fn().mockResolvedValue(undefined),
      postMessage: vi.fn(),
    }
    const elsewhere = {
      id: 'x',
      url: 'https://elsewhere.example/',
      focus: vi.fn().mockResolvedValue(undefined),
      postMessage: vi.fn(),
    }
    const { self, click } = startWorker([attachment, elsewhere])
    await click({ pageId })
    expect(attachment.focus).not.toHaveBeenCalled()
    expect(elsewhere.focus).not.toHaveBeenCalled()
    expect(self.clients.openWindow).toHaveBeenCalledWith(`/p/${pageId}`)
  })

  it('opens a new window on the page when none is open', async () => {
    const { self, click } = startWorker([])
    await click({ pageId })
    expect(self.clients.openWindow).toHaveBeenCalledWith(`/p/${pageId}`)
  })

  it('brings the window forward and opens nothing for the test notification', async () => {
    const tab = {
      id: 'tab',
      url: `${appOrigin}/settings`,
      focus: vi.fn().mockResolvedValue(undefined),
      postMessage: vi.fn(),
    }
    const { self, click } = startWorker([tab])
    await click(undefined)
    expect(tab.focus).toHaveBeenCalledOnce()
    expect(tab.postMessage).not.toHaveBeenCalled()
    expect(self.clients.openWindow).not.toHaveBeenCalled()
  })
})

describe('the build', () => {
  it('puts the push texts of every language into the worker', () => {
    expect(pushTexts()).toEqual({
      en: {
        untitled: 'Untitled',
        due: 'Due {time}',
        testTitle: 'Inkpact',
        testBody: 'Reminders reach this device.',
      },
      nl: {
        untitled: 'Zonder titel',
        due: 'Deadline {time}',
        testTitle: 'Inkpact',
        testBody: 'Herinneringen komen aan op dit apparaat.',
      },
    })
    const built = workerSource('const t = __INKPACT_PUSH_TEXTS__', 'v', [], {
      en: { untitled: '$&', due: '$1 {time}', testTitle: 'a', testBody: 'b' },
    })
    expect(built).toBe(
      'const t = {"en":{"untitled":"$&","due":"$1 {time}","testTitle":"a","testBody":"b"}}',
    )
  })
})
