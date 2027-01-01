/*
 * The build replaces these values with the version, the complete list of static files, and the texts of a notification
 * in each language (the push.* keys of the app's translations).
 */
const cacheName = 'inkpact-shell-__INKPACT_VERSION__'
const files = __INKPACT_FILES__
const staticFiles = new Set(files)
const pushTexts = __INKPACT_PUSH_TEXTS__

self.addEventListener('install', (event) => {
  event.waitUntil(caches.open(cacheName).then((cache) => cache.addAll(files)))
})

/** The one tab that asked for this update ("Update now"): it reloads as soon as this worker controls it. */
let updateRequestedBy = null

self.addEventListener('message', (event) => {
  // Only a tab of this app may ask: a worker's clients are same-origin, but the check says so rather than assumes it.
  if (event.origin !== self.location.origin) return
  if (event.data?.type !== 'skip-waiting' || !event.source) return
  const requester = event.source
  event.waitUntil(
    (async () => {
      const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
      // Another tab still runs the old shell and may load its cached chunks: it is closed first.
      if (windows.some((client) => client.id !== requester.id)) {
        requester.postMessage({ type: 'close-other-tabs' })
        return
      }
      updateRequestedBy = requester.id
      await self.skipWaiting()
    })(),
  )
})

self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
      if (windows.some((client) => client.id !== updateRequestedBy)) return

      const names = await caches.keys()
      await Promise.all(
        names
          .filter((name) => name.startsWith('inkpact-shell-') && name !== cacheName)
          .map((name) => caches.delete(name)),
      )
    })(),
  )
})

self.addEventListener('fetch', (event) => {
  const { request } = event
  const url = new URL(request.url)
  if (
    request.method !== 'GET' ||
    url.origin !== self.location.origin ||
    url.pathname === '/api' ||
    url.pathname.startsWith('/api/')
  )
    return

  // The router's addresses, but not those that need the server anyway (an invite, a share link, a link from a mail): a test compares the two.
  const appRoute =
    /^\/(?:$|p\/[^/]+\/?$|trash\/?$|tags(?:\/[^/]+)?\/?$|todos\/?$|settings(?:\/(?:account|display|reminders|workspace|history|about))?\/?$|admin(?:\/(?:people|storage|backups|log))?\/?$|import\/joplin(?:\/[^/]+)?\/?$|login\/?$|setup\/?$|offline\/?$)/.test(
      url.pathname,
    )
  if (request.mode === 'navigate' && appRoute) {
    // A controlled tab must keep the shell that matches its worker's cached chunks.
    event.respondWith(
      (async () => {
        const cache = await caches.open(cacheName)
        return (await cache.match('/index.html')) ?? fetch(request)
      })(),
    )
  } else if (staticFiles.has(url.pathname) || url.pathname.startsWith('/assets/')) {
    // An asset of an older shell (a tab still running it) is in that shell's cache, kept while such a tab is open.
    event.respondWith(
      (async () => {
        const cache = await caches.open(cacheName)
        return (
          (await cache.match(url.pathname)) ?? (await caches.match(url.pathname)) ?? fetch(request)
        )
      })(),
    )
  }
})

/** The texts in the language the device asked for, else English. */
function textsFor(locale) {
  return pushTexts[locale] ?? pushTexts.en
}

/**
 * A reminder of a to-do, or the test from Settings (run 2.6). The message says only what the notification shows; a page
 * id that is not one is left out, so a click never opens an address the message made up.
 */
function notificationFor(message) {
  const locale = typeof message?.locale === 'string' ? message.locale : 'en'
  const texts = textsFor(locale)
  const options = { icon: '/icons/icon-192.png', badge: '/icons/badge-96.png', lang: locale }
  if (message?.type === 'test') {
    return {
      title: texts.testTitle,
      options: { ...options, body: texts.testBody, tag: 'inkpact-test' },
    }
  }
  if (message?.type !== 'reminder') return null

  const pageId =
    typeof message.pageId === 'string' &&
    /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(message.pageId)
      ? message.pageId
      : null
  const title =
    typeof message.title === 'string' && message.title.trim() !== ''
      ? message.title
      : texts.untitled
  const due = new Date(message.dueAt)
  const body = Number.isNaN(due.getTime())
    ? undefined
    : texts.due.replace(
        '{time}',
        new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(due),
      )
  // One notification per page: a reminder of the same to-do again replaces the one still showing.
  return {
    title,
    options: { ...options, body, tag: pageId ?? 'inkpact-reminder', data: { pageId } },
  }
}

self.addEventListener('push', (event) => {
  let message = null
  try {
    message = event.data?.json() ?? null
  } catch {
    // Not a message of this server's: nothing to show.
  }
  const notification = notificationFor(message)
  if (!notification) return
  event.waitUntil(self.registration.showNotification(notification.title, notification.options))
})

/**
 * A window running the app: of this origin, and not an attachment, an API answer or a static file opened on its own,
 * which would not hear the message.
 */
function isAppWindow(client) {
  const url = new URL(client.url)
  return (
    url.origin === self.location.origin &&
    !/^\/(?:api|assets|icons)(?:\/|$)/.test(url.pathname) &&
    !staticFiles.has(url.pathname)
  )
}

/**
 * A tap on a notification: an open Inkpact window comes forward and its router opens the page (keeping what it has
 * loaded), or a new window opens there. A browser may refuse to focus a window; the page opens in it all the same.
 */
self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const pageId = event.notification.data?.pageId ?? null
  event.waitUntil(
    (async () => {
      const windows = (
        await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
      ).filter(isAppWindow)
      const open = windows.find((client) => client.focused) ?? windows[0]
      if (!open) {
        await self.clients.openWindow(pageId ? `/p/${pageId}` : '/')
        return
      }
      if (pageId) open.postMessage({ type: 'open-page', pageId })
      await open.focus().catch(() => undefined)
    })(),
  )
})
