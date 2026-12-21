import { afterEach, describe, expect, it, vi } from 'vitest'
import { jsonResponse, ok, refused, stubApi, type Route } from '../testing/helpers'
import {
  followLocale,
  forgetDevice,
  pushSupport,
  remindersOn,
  sendTest,
  showsReminders,
  turnOff,
  turnOn,
  WORKER_WAIT_MS,
} from './devicePush'
import { endpoint, fakeBrowser, fakeSubscription, serverKey, serverKeyBytes } from './fakeBrowser'

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

const key: Route = {
  method: 'GET',
  path: '/api/push/key',
  respond: () => jsonResponse(200, { publicKey: serverKey }),
}
const stored: Route = {
  method: 'POST',
  path: '/api/push/subscriptions',
  respond: () => jsonResponse(200, { id: 's1', endpoint, locale: 'en' }),
}
const current = (locale = 'en', at = endpoint): Route => ({
  method: 'GET',
  path: '/api/push/subscriptions/current',
  respond: () => jsonResponse(200, { id: 's1', endpoint: at, locale }),
})
const noCurrent = refused(
  'GET',
  '/api/push/subscriptions/current',
  404,
  'push_subscription_not_found',
)

function bodyOf(fetchMock: ReturnType<typeof stubApi>, method: string, path: string) {
  const call = fetchMock.mock.calls.find(
    ([input, init]) => String(input) === path && (init?.method ?? 'GET') === method,
  )
  return JSON.parse(String(call![1]!.body)) as unknown
}

describe('pushSupport', () => {
  it('is ready with a worker, notifications and push', () => {
    expect(pushSupport(fakeBrowser().env)).toBe('ready')
  })

  it('says when notifications are blocked', () => {
    expect(pushSupport(fakeBrowser({ permission: 'denied' }).env)).toBe('blocked')
  })

  it('cannot without push, and on an iPhone in the browser asks for the home screen', () => {
    expect(pushSupport(fakeBrowser({ push: false }).env)).toBe('unsupported')
    expect(pushSupport(fakeBrowser({ worker: false }).env)).toBe('unsupported')
    expect(pushSupport(fakeBrowser({ push: false, appleMobile: true }).env)).toBe('homeScreen')
    expect(pushSupport(fakeBrowser({ push: false, appleMobile: true, standalone: true }).env)).toBe(
      'unsupported',
    )
  })
})

describe('remindersOn', () => {
  it('is on when the browser and the server have the same subscription', async () => {
    stubApi([current()])
    expect(await remindersOn(fakeBrowser({ subscription: fakeSubscription() }).env)).toBe(true)
  })

  it('is off without a subscription in the browser, asking the server nothing', async () => {
    const fetchMock = stubApi([])
    expect(await remindersOn(fakeBrowser().env)).toBe(false)
    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('is off when the server lost it (the session that made it ended) or has another', async () => {
    stubApi([noCurrent])
    expect(await remindersOn(fakeBrowser({ subscription: fakeSubscription() }).env)).toBe(false)
    stubApi([current('en', 'https://fcm.googleapis.com/fcm/send/other')])
    expect(await remindersOn(fakeBrowser({ subscription: fakeSubscription() }).env)).toBe(false)
  })

  it('passes on any other failure', async () => {
    stubApi([refused('GET', '/api/push/subscriptions/current', 500, 'server_error')])
    await expect(
      remindersOn(fakeBrowser({ subscription: fakeSubscription() }).env),
    ).rejects.toMatchObject({ code: 'server_error' })
  })
})

describe('showsReminders (run 2.6)', () => {
  it('shows them when this device can and they are on', async () => {
    stubApi([current()])
    expect(await showsReminders(fakeBrowser({ subscription: fakeSubscription() }).env)).toBe(true)
  })

  it('does not when they are off', async () => {
    stubApi([noCurrent])
    expect(await showsReminders(fakeBrowser({ subscription: fakeSubscription() }).env)).toBe(false)
  })

  it('does not, asking nothing, without push, on an iPhone in the browser, or when they are blocked', async () => {
    const fetchMock = stubApi([])
    for (const env of [
      fakeBrowser({ push: false }).env,
      fakeBrowser({ push: false, appleMobile: true }).env,
      fakeBrowser({ permission: 'denied', subscription: fakeSubscription() }).env,
    ])
      expect(await showsReminders(env)).toBe(false)
    expect(fetchMock).not.toHaveBeenCalled()
  })
})

describe('turnOn', () => {
  it('asks for permission, subscribes with the server key and stores the subscription', async () => {
    const fetchMock = stubApi([key, stored])
    const { env, pushManager, notification } = fakeBrowser()

    expect(await turnOn(env, 'nl')).toBe('on')

    expect(notification.requestPermission).toHaveBeenCalledOnce()
    expect(pushManager.subscribe).toHaveBeenCalledWith({
      userVisibleOnly: true,
      applicationServerKey: serverKeyBytes,
    })
    expect(bodyOf(fetchMock, 'POST', '/api/push/subscriptions')).toEqual({
      endpoint,
      keys: { p256dh: 'p256dh-key', auth: 'auth-secret' },
      locale: 'nl',
    })
  })

  it('asks for permission before anything else, as browsers allow it only in the click', async () => {
    const fetchMock = stubApi([key, stored])
    const { env, notification } = fakeBrowser()
    notification.requestPermission.mockImplementation(async () => {
      expect(fetchMock).not.toHaveBeenCalled()
      notification.permission = 'granted'
      return 'granted'
    })
    expect(await turnOn(env, 'en')).toBe('on')
  })

  it('does not ask again when permission was given', async () => {
    stubApi([key, stored])
    const { env, notification } = fakeBrowser({ permission: 'granted' })
    await turnOn(env, 'en')
    expect(notification.requestPermission).not.toHaveBeenCalled()
  })

  it('keeps a subscription the browser has for the same key', async () => {
    stubApi([key, stored])
    const kept = fakeSubscription()
    const { env, pushManager } = fakeBrowser({ permission: 'granted', subscription: kept })
    await turnOn(env, 'en')
    expect(pushManager.subscribe).not.toHaveBeenCalled()
    expect(kept.unsubscribe).not.toHaveBeenCalled()
  })

  it('replaces one the browser kept for another key', async () => {
    stubApi([key, stored])
    const old = fakeSubscription(new Uint8Array([4, 9, 9, 9, 9]))
    const { env, pushManager } = fakeBrowser({ permission: 'granted', subscription: old })
    await turnOn(env, 'en')
    expect(old.unsubscribe).toHaveBeenCalledOnce()
    expect(pushManager.subscribe).toHaveBeenCalledOnce()
  })

  it('says when permission was refused, or only not given, and subscribes nothing', async () => {
    const fetchMock = stubApi([])
    const denied = fakeBrowser({ asked: 'denied' })
    expect(await turnOn(denied.env, 'en')).toBe('blocked')
    const dismissed = fakeBrowser({ asked: 'default' })
    expect(await turnOn(dismissed.env, 'en')).toBe('dismissed')
    expect(denied.pushManager.subscribe).not.toHaveBeenCalled()
    expect(dismissed.pushManager.subscribe).not.toHaveBeenCalled()
    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('waits for a worker that is still starting, and says to try again when it does not run in time', async () => {
    vi.useFakeTimers()
    const fetchMock = stubApi([])
    const { env, pushManager } = fakeBrowser({ permission: 'granted', running: false })

    const result = turnOn(env, 'en')
    await vi.advanceTimersByTimeAsync(WORKER_WAIT_MS)

    expect(await result).toBe('notReady')
    expect(pushManager.subscribe).not.toHaveBeenCalled()
    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('cannot without a service worker at all', async () => {
    expect(await turnOn(fakeBrowser({ permission: 'granted', worker: false }).env, 'en')).toBe(
      'unsupported',
    )
  })

  it('unsubscribes the browser again when the server refuses the subscription', async () => {
    stubApi([
      key,
      refused('POST', '/api/push/subscriptions', 400, 'push_endpoint_not_allowed', 'endpoint'),
    ])
    const { env, browser } = fakeBrowser({ permission: 'granted' })
    await expect(turnOn(env, 'en')).rejects.toMatchObject({ code: 'push_endpoint_not_allowed' })
    expect(browser.subscription!.unsubscribe).toHaveBeenCalledOnce()
  })
})

describe('turning off', () => {
  it('deletes the server copy, then the browser one', async () => {
    const fetchMock = stubApi([ok('DELETE', '/api/push/subscriptions/current')])
    const subscription = fakeSubscription()
    await turnOff(fakeBrowser({ subscription }).env)
    expect(fetchMock).toHaveBeenCalledOnce()
    expect(subscription.unsubscribe).toHaveBeenCalledOnce()
  })

  it('takes a server that had none as off already', async () => {
    stubApi([
      refused('DELETE', '/api/push/subscriptions/current', 404, 'push_subscription_not_found'),
    ])
    const subscription = fakeSubscription()
    await turnOff(fakeBrowser({ subscription }).env)
    expect(subscription.unsubscribe).toHaveBeenCalledOnce()
  })

  it('keeps the browser subscription when the server could not be told', async () => {
    stubApi([refused('DELETE', '/api/push/subscriptions/current', 500, 'server_error')])
    const subscription = fakeSubscription()
    await expect(turnOff(fakeBrowser({ subscription }).env)).rejects.toMatchObject({
      code: 'server_error',
    })
    expect(subscription.unsubscribe).not.toHaveBeenCalled()
  })

  it('forgets the device after signing out, without asking the server', async () => {
    const fetchMock = stubApi([])
    const subscription = fakeSubscription()
    await forgetDevice(fakeBrowser({ subscription }).env)
    await forgetDevice(fakeBrowser({ worker: false }).env)
    expect(subscription.unsubscribe).toHaveBeenCalledOnce()
    expect(fetchMock).not.toHaveBeenCalled()
  })
})

describe('sendTest', () => {
  it('asks the server to send the test notification', async () => {
    const fetchMock = stubApi([ok('POST', '/api/push/test')])
    await sendTest()
    expect(fetchMock).toHaveBeenCalledOnce()
  })
})

describe('followLocale', () => {
  it('stores the subscription again in the new language', async () => {
    const fetchMock = stubApi([current('en'), stored])
    await followLocale(fakeBrowser({ subscription: fakeSubscription() }).env, 'nl')
    expect(bodyOf(fetchMock, 'POST', '/api/push/subscriptions')).toMatchObject({ locale: 'nl' })
  })

  it('turns nothing on: not without a subscription the server has, nor when the language is the same', async () => {
    const posts = (fetchMock: ReturnType<typeof stubApi>) =>
      fetchMock.mock.calls.filter(([, init]) => init?.method === 'POST')
    const withoutServer = stubApi([noCurrent])
    await followLocale(fakeBrowser().env, 'nl')
    await followLocale(fakeBrowser({ subscription: fakeSubscription() }).env, 'nl')
    expect(posts(withoutServer)).toEqual([])
    const sameLanguage = stubApi([current('nl')])
    await followLocale(fakeBrowser({ subscription: fakeSubscription() }).env, 'nl')
    expect(sameLanguage).toHaveBeenCalledOnce()
    expect(posts(sameLanguage)).toEqual([])
  })
})
