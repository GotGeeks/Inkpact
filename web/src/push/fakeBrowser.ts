import { vi } from 'vitest'
import type { PushEnvironment } from './devicePush'

/** The server's public key in the tests, base64url, and its bytes. */
export const serverKey = 'BAECAwQ'
export const serverKeyBytes = new Uint8Array([4, 1, 2, 3, 4])

export const endpoint = 'https://fcm.googleapis.com/fcm/send/device'

/** A browser's push subscription, as far as Inkpact uses it. */
export function fakeSubscription(key: Uint8Array = serverKeyBytes, at = endpoint) {
  return {
    endpoint: at,
    options: { applicationServerKey: key.slice().buffer, userVisibleOnly: true },
    toJSON: () => ({ endpoint: at, keys: { p256dh: 'p256dh-key', auth: 'auth-secret' } }),
    unsubscribe: vi.fn().mockResolvedValue(true),
  }
}

export type FakeSubscription = ReturnType<typeof fakeSubscription>

/**
 * A browser with push: its permission, its worker's subscription (none, or one given), and what asking for permission
 * answers. `subscribe` makes a new subscription for the key it is given.
 */
export function fakeBrowser(
  options: {
    permission?: NotificationPermission
    asked?: NotificationPermission
    subscription?: FakeSubscription | null
    worker?: boolean
    /** Whether the worker runs; false is a first visit, while it is still storing the app. */
    running?: boolean
    push?: boolean
    appleMobile?: boolean
    standalone?: boolean
  } = {},
) {
  const browser = {
    subscription: options.subscription ?? null,
  }
  const pushManager = {
    getSubscription: vi.fn(async () => browser.subscription),
    subscribe: vi.fn(async ({ applicationServerKey }: { applicationServerKey: Uint8Array }) => {
      browser.subscription = fakeSubscription(new Uint8Array(applicationServerKey))
      return browser.subscription
    }),
  }
  const notification = {
    permission: options.permission ?? 'default',
    requestPermission: vi.fn(async () => {
      notification.permission = options.asked ?? 'granted'
      return notification.permission
    }),
  }
  const env: PushEnvironment = {
    serviceWorker:
      options.worker === false
        ? undefined
        : ({
            getRegistration: vi.fn(async () => ({ pushManager })),
            ready:
              options.running === false ? new Promise(() => {}) : Promise.resolve({ pushManager }),
          } as unknown as PushEnvironment['serviceWorker']),
    notification: options.push === false ? undefined : notification,
    hasPushManager: options.push !== false,
    appleMobile: options.appleMobile ?? false,
    standalone: options.standalone ?? false,
  }
  return { env, browser, pushManager, notification }
}
