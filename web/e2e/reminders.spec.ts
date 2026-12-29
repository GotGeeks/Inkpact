import type { Page } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test } from './fixtures'
import { expectHome, signInThroughTheForm, signOut } from './helpers'

/**
 * Reminders on this device (run 2.6): the switch in Settings against the real server. A push service cannot be reached
 * from CI, so the browser's PushManager and the notification permission are stand-ins: it makes a subscription with a real P-256 key, for an endpoint on
 * the server's allow-list, and keeps it in localStorage so that it lasts a reload, as a browser's does. Each test signs
 * in on its own, as a subscription belongs to its session and the device projects share one otherwise.
 */
test.use({ storageState: SIGNED_OUT })

const stored = 'e2e-push-subscription'

async function standInForPush(page: Page) {
  await page.addInitScript((key) => {
    const base64Url = (bytes: Uint8Array) =>
      btoa(String.fromCharCode(...bytes))
        .replaceAll('+', '-')
        .replaceAll('/', '_')
        .replace(/=+$/, '')
    const fromBase64Url = (text: string) =>
      Uint8Array.from(atob(text.replaceAll('-', '+').replaceAll('_', '/')), (c) => c.charCodeAt(0))
    interface Kept {
      endpoint: string
      serverKey: string
      p256dh: string
      auth: string
    }
    const subscriptionOf = (kept: Kept) => ({
      endpoint: kept.endpoint,
      options: {
        userVisibleOnly: true,
        applicationServerKey: fromBase64Url(kept.serverKey).buffer,
      },
      toJSON: () => ({ endpoint: kept.endpoint, keys: { p256dh: kept.p256dh, auth: kept.auth } }),
      unsubscribe: async () => {
        localStorage.removeItem(key)
        return true
      },
    })
    const read = () => {
      const text = localStorage.getItem(key)
      return text ? subscriptionOf(JSON.parse(text) as Kept) : null
    }
    // Headless Chromium says notifications are denied even once they are granted: the person says yes here.
    let permission: NotificationPermission = 'default'
    Object.defineProperty(Notification, 'permission', { get: () => permission })
    Notification.requestPermission = async () => (permission = 'granted')
    PushManager.prototype.getSubscription = async function () {
      return read() as unknown as PushSubscription
    }
    PushManager.prototype.subscribe = async function (options?: PushSubscriptionOptionsInit) {
      const pair = await crypto.subtle.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, true, [
        'deriveBits',
      ])
      const kept: Kept = {
        endpoint: `https://fcm.googleapis.com/fcm/send/e2e-${crypto.randomUUID()}`,
        serverKey: base64Url(new Uint8Array(options!.applicationServerKey as ArrayBuffer)),
        p256dh: base64Url(new Uint8Array(await crypto.subtle.exportKey('raw', pair.publicKey))),
        auth: base64Url(crypto.getRandomValues(new Uint8Array(16))),
      }
      localStorage.setItem(key, JSON.stringify(kept))
      return subscriptionOf(kept) as unknown as PushSubscription
    }
  }, stored)
}

async function openSettings(page: Page) {
  await signInThroughTheForm(page)
  await expectHome(page)
  await page.goto('/settings/reminders')
  await expect(
    page.getByRole('heading', { level: 2, name: 'Reminders on this device' }),
  ).toBeVisible()
}

const current = (page: Page) => page.request.get('/api/push/subscriptions/current')
/** The browser's subscription, as the stand-in keeps it; the switch shows its new position before the work is done. */
const kept = (page: Page) => page.evaluate((key) => localStorage.getItem(key), stored)

test('reminders are turned on and off on this device, and signing out turns them off', async ({
  page,
  browserName,
}) => {
  test.skip(browserName !== 'chromium', 'The stand-in replaces Chromium’s PushManager')
  await standInForPush(page)
  await openSettings(page)

  const reminders = page.getByRole('switch', { name: 'Show reminders on this device' })
  await expect(reminders).not.toBeChecked()
  await reminders.check()
  await expect(reminders).toBeChecked()
  await expect(page.getByRole('button', { name: 'Send a test notification' })).toBeVisible()
  const subscription = (await (await current(page)).json()) as { endpoint: string; locale: string }
  expect(subscription.endpoint).toMatch(/^https:\/\/fcm\.googleapis\.com\/fcm\/send\/e2e-/)
  expect(subscription.locale).toBe('en')

  await page.reload()
  await expect(reminders).toBeChecked()

  await reminders.uncheck()
  await expect(reminders).not.toBeChecked()
  await expect.poll(() => kept(page)).toBeNull()
  expect((await current(page)).status()).toBe(404)

  await reminders.check()
  await expect(page.getByRole('button', { name: 'Send a test notification' })).toBeVisible()
  expect(await kept(page)).not.toBeNull()
  await signOut(page)
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
  await expect.poll(() => kept(page)).toBeNull()
})

test('an iPhone in the browser is told to add Inkpact to the home screen', async ({
  page,
  isMobile,
  browserName,
}) => {
  test.skip(
    browserName !== 'webkit' || !isMobile,
    'Only an iPhone has push in the home-screen app alone',
  )
  // Safari outside the home-screen app has no PushManager.
  await page.addInitScript(() => {
    delete (window as { PushManager?: unknown }).PushManager
  })
  await openSettings(page)
  await expect(page.getByTestId('reminders-home-screen')).toContainText('Add to Home Screen')
})
