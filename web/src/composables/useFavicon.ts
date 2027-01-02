import { computed, onScopeDispose, ref, watch } from 'vue'
import { BUSY_COLORS, OFFLINE_COLORS, TILE_COLORS, tileSvg } from '../brand/mark'
import { useActivityStore } from '../stores/activity'
import { useAuthStore } from '../stores/auth'
import { useSyncStore } from '../stores/sync'
import { useOnline } from './useOnline'

/** `busy`: connecting, sending, uploading or importing. `offline`: no connection, so changes wait on this device. */
export type FaviconStatus = 'idle' | 'busy' | 'offline'

const COLORS = { idle: TILE_COLORS, busy: BUSY_COLORS, offline: OFFLINE_COLORS }

/** Work shorter than this is not shown: every letter someone types is on its way for a moment. */
export const BUSY_AFTER_MS = 500
/** A connection that is back within this was not lost, as for the words beside the page's title (SyncStatus). */
export const OFFLINE_AFTER_MS = 1000
/** Long enough to be seen. */
export const MIN_VISIBLE_MS = 600

/**
 * The icon in the browser's tab says how it goes with the notes, also from behind another tab. It is an extra: the page says
 * the same in words.
 *
 * The icons are made here and not files: without a connection a browser cannot fetch one, not even one it showed before, and
 * then shows none at all.
 */
export function useFavicon() {
  const link = document.querySelector<HTMLLinkElement>('link[rel="icon"][type="image/svg+xml"]')
  if (!link) return

  const auth = useAuthStore()
  const sync = useSyncStore()
  const activity = useActivityStore()
  const online = useOnline()

  const pageOpen = computed(() => Object.keys(sync.pages).length > 0)
  // While the server is away the socket goes from lost to connecting and back with each attempt. Until one is open again,
  // that is one and the same: no connection.
  const lost = ref(false)
  watch(
    () => [sync.connection, pageOpen.value] as const,
    ([connection, open]) => {
      if (connection === 'offline') lost.value = true
      else if (connection === 'open' || !open) lost.value = false
    },
    { immediate: true },
  )

  // The app opens its socket before the page: opening the app lasts until its first page is in step.
  const opened = ref(false)
  watch(
    () => pageOpen.value && sync.display === 'live',
    (live) => {
      if (live) opened.value = true
    },
    { immediate: true },
  )
  const connecting = computed(
    () => pageOpen.value && (sync.connection === 'connecting' || !opened.value),
  )
  const status = computed<FaviconStatus>(() => {
    if (auth.offline || !online.value || (pageOpen.value && lost.value)) return 'offline'
    const syncing = pageOpen.value && sync.display === 'connecting'
    return syncing || sync.unsent || activity.busy ? 'busy' : 'idle'
  })
  const after = computed(() => {
    if (status.value === 'offline') return OFFLINE_AFTER_MS
    // Opening the app shows at once: that is when someone waits for it.
    return status.value === 'busy' && !connecting.value ? BUSY_AFTER_MS : 0
  })

  const original = link.href
  const made = new Map<FaviconStatus, string>()
  let shown: FaviconStatus = 'idle'
  let shownAt = 0
  let timer: ReturnType<typeof setTimeout> | undefined

  function show(next: FaviconStatus) {
    let address = made.get(next)
    if (!address) {
      const picture = new Blob([tileSvg(COLORS[next])], { type: 'image/svg+xml' })
      address = URL.createObjectURL(picture)
      made.set(next, address)
    }
    link!.href = address
    link!.dataset.status = next
    shown = next
    shownAt = Date.now()
  }

  watch(
    [status, after],
    ([next, wait]) => {
      clearTimeout(timer)
      if (next === shown) return
      const seen = shown === 'idle' ? 0 : shownAt + MIN_VISIBLE_MS - Date.now()
      const delay = Math.max(wait, seen)
      if (delay > 0) timer = setTimeout(() => show(next), delay)
      else show(next)
    },
    { immediate: true },
  )

  onScopeDispose(() => {
    clearTimeout(timer)
    link.href = original
    delete link.dataset.status
    for (const address of made.values()) URL.revokeObjectURL(address)
  })
}
