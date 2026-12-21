import type { Router } from 'vue-router'

const pageIdPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/**
 * A tap on a reminder while Inkpact is open (run 2.6, decision 7): the worker brings this window forward and asks it to
 * open the page, which the router does in place, keeping what the window has loaded.
 */
export function followNotificationClicks(
  container: Pick<ServiceWorkerContainer, 'addEventListener'>,
  router: Pick<Router, 'push'>,
) {
  container.addEventListener('message', (event) => {
    const data: unknown = (event as MessageEvent).data
    if (typeof data !== 'object' || data === null) return
    const { type, pageId } = data as { type?: unknown; pageId?: unknown }
    if (type !== 'open-page' || typeof pageId !== 'string' || !pageIdPattern.test(pageId)) return
    void router.push({ name: 'page', params: { pageId } })
  })
}
