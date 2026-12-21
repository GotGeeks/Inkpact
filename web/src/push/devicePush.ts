import { api, ApiError } from '../api'

/**
 * Reminders on this device (run 2.6, decision 8): the browser's web push subscription, and the server's copy of it, which
 * belongs to this session. The browser's parts are passed in, so the tests can stand in for them.
 */
export interface PushEnvironment {
  /** The service worker container; undefined where the browser has none. */
  readonly serviceWorker: Pick<ServiceWorkerContainer, 'getRegistration' | 'ready'> | undefined
  /** The notification permission; undefined where the browser has no notifications. */
  readonly notification:
    | {
        readonly permission: NotificationPermission
        requestPermission(): Promise<NotificationPermission>
      }
    | undefined
  readonly hasPushManager: boolean
  /** An iPhone or iPad, where only an app added to the home screen may have push. */
  readonly appleMobile: boolean
  /** Running as an installed app, from the home screen. */
  readonly standalone: boolean
}

export function browserEnvironment(): PushEnvironment {
  const nav = typeof navigator === 'undefined' ? undefined : navigator
  const appleMobile =
    !!nav &&
    (/iPhone|iPad|iPod/.test(nav.userAgent) ||
      // iPadOS asks for desktop sites and says it is a Mac; only its touch screen tells it apart.
      (/Macintosh/.test(nav.userAgent) && nav.maxTouchPoints > 1))
  const standalone =
    (typeof window !== 'undefined' && window.matchMedia?.('(display-mode: standalone)').matches) ||
    (nav as { standalone?: boolean } | undefined)?.standalone === true
  return {
    serviceWorker: nav && 'serviceWorker' in nav ? nav.serviceWorker : undefined,
    notification: typeof Notification === 'undefined' ? undefined : Notification,
    hasPushManager: typeof window !== 'undefined' && 'PushManager' in window,
    appleMobile,
    standalone: !!standalone,
  }
}

/**
 * Whether this device can take reminders at all: `unsupported` (no push in this browser), `homeScreen` (an iPhone or
 * iPad in the browser: add Inkpact to the home screen first), `blocked` (notifications refused in the browser's
 * settings), or `ready`.
 */
export type PushSupport = 'unsupported' | 'homeScreen' | 'blocked' | 'ready'

export function pushSupport(env: PushEnvironment): PushSupport {
  if (!env.serviceWorker || !env.notification || !env.hasPushManager) {
    return env.appleMobile && !env.standalone ? 'homeScreen' : 'unsupported'
  }
  return env.notification.permission === 'denied' ? 'blocked' : 'ready'
}

interface ServerSubscription {
  id: string
  endpoint: string
  locale: string
}

async function browserSubscription(env: PushEnvironment): Promise<PushSubscription | null> {
  const registration = await env.serviceWorker?.getRegistration()
  return (await registration?.pushManager.getSubscription()) ?? null
}

/** The server's subscription of this session, or null when it has none. */
async function serverSubscription(): Promise<ServerSubscription | null> {
  try {
    return await api<ServerSubscription>('GET', '/api/push/subscriptions/current')
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null
    throw error
  }
}

/**
 * Whether reminders are on: the browser and the server have the same subscription. One the browser has and the server
 * does not (the session that made it ended) is off.
 */
export async function remindersOn(env: PushEnvironment): Promise<boolean> {
  const subscription = await browserSubscription(env)
  if (!subscription) return false
  return (await serverSubscription())?.endpoint === subscription.endpoint
}

/**
 * Whether this device shows reminders: it can take them, and they are on. What the bell's hint asks (run 2.6), so a
 * browser without push, an iPhone outside the home screen, or blocked notifications count as not showing them.
 */
export async function showsReminders(env: PushEnvironment): Promise<boolean> {
  return pushSupport(env) === 'ready' && (await remindersOn(env))
}

function fromBase64Url(text: string): Uint8Array<ArrayBuffer> {
  const binary = atob(text.replaceAll('-', '+').replaceAll('_', '/'))
  return Uint8Array.from(binary, (char) => char.charCodeAt(0))
}

function sameKey(key: ArrayBuffer | null, expected: Uint8Array): boolean {
  if (!key || key.byteLength !== expected.length) return false
  const bytes = new Uint8Array(key)
  return bytes.every((byte, index) => byte === expected[index])
}

async function store(subscription: PushSubscription, locale: string) {
  const { endpoint, keys } = subscription.toJSON()
  await api('POST', '/api/push/subscriptions', {
    endpoint,
    keys: { p256dh: keys?.p256dh, auth: keys?.auth },
    locale,
  })
}

/**
 * What turning reminders on came to: `on`; the permission refused for good (`blocked`) or for now (`dismissed`); or
 * `notReady`, the service worker not running yet (the first visit, while it stores the app), so try again in a moment.
 */
export type TurnOnResult = 'on' | 'blocked' | 'dismissed' | 'notReady' | 'unsupported'

/** How long turning on waits for the service worker to run, on a first visit while it stores the app. */
export const WORKER_WAIT_MS = 10_000

/** The worker's registration once it runs: subscribing needs an active worker. Null when it does not run in time. */
async function activeRegistration(
  container: NonNullable<PushEnvironment['serviceWorker']>,
): Promise<ServiceWorkerRegistration | null> {
  let timer: ReturnType<typeof setTimeout> | undefined
  const late = new Promise<null>((resolve) => {
    timer = setTimeout(() => resolve(null), WORKER_WAIT_MS)
  })
  try {
    return await Promise.race([container.ready, late])
  } finally {
    clearTimeout(timer)
  }
}

/**
 * Turns reminders on: asks for permission first (browsers allow it only while handling the click, so nothing is awaited
 * before), then subscribes with the server's key and stores the subscription. A subscription the browser kept for
 * another key (the server's database was made anew) is replaced. When the server refuses it, the browser's goes too.
 */
export async function turnOn(env: PushEnvironment, locale: string): Promise<TurnOnResult> {
  const notification = env.notification
  if (!notification) return 'unsupported'
  const permission =
    notification.permission === 'granted' ? 'granted' : await notification.requestPermission()
  if (permission === 'denied') return 'blocked'
  if (permission !== 'granted') return 'dismissed'

  if (!env.serviceWorker) return 'unsupported'
  const registration = await activeRegistration(env.serviceWorker)
  if (!registration) return 'notReady'
  const { publicKey } = await api<{ publicKey: string }>('GET', '/api/push/key')
  const key = fromBase64Url(publicKey)
  let subscription = await registration.pushManager.getSubscription()
  if (subscription && !sameKey(subscription.options.applicationServerKey, key)) {
    await subscription.unsubscribe()
    subscription = null
  }
  subscription ??= await registration.pushManager.subscribe({
    userVisibleOnly: true,
    applicationServerKey: key,
  })
  try {
    await store(subscription, locale)
  } catch (error) {
    await subscription.unsubscribe().catch(() => false)
    throw error
  }
  return 'on'
}

/** Turns reminders off: the server's copy first, so none is sent meanwhile, then the browser's. */
export async function turnOff(env: PushEnvironment) {
  try {
    await api('DELETE', '/api/push/subscriptions/current')
  } catch (error) {
    if (!(error instanceof ApiError && error.status === 404)) throw error
  }
  await (await browserSubscription(env))?.unsubscribe()
}

/**
 * After signing out: the browser's subscription goes, so whoever signs in next on this browser does not take it over.
 * The server's went with the session.
 */
export async function forgetDevice(env: PushEnvironment) {
  await (await browserSubscription(env))?.unsubscribe()
}

/** A notification to this device now, through the push service, to show that reminders reach it. */
export async function sendTest() {
  await api('POST', '/api/push/test')
}

/** After the language changed: the reminders come in the new one. Only when reminders are on; nothing is turned on. */
export async function followLocale(env: PushEnvironment, locale: string) {
  const subscription = await browserSubscription(env)
  if (!subscription) return
  const current = await serverSubscription()
  if (current?.endpoint !== subscription.endpoint || current.locale === locale) return
  await store(subscription, locale)
}
