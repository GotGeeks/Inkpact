import { onBeforeUnmount } from 'vue'

/** How long to wait after a read that failed; after the last one it is given up until someone asks again. */
const RETRY_AFTER = [1000, 2000, 4000, 8000, 16_000, 30_000]

/**
 * Reads something again each time the server says that it changed. One read at a time: what is asked for during a read is
 * done after it, once, as its answer may be from before the change. Between two reads it waits four times as long as the
 * last one took (0.3 to 10 seconds), so that an import does not make it read without end. `read` says whether it worked; one
 * that did not is tried again for about a minute.
 */
export function keepFresh(read: () => Promise<boolean>) {
  let wanted = false
  let reading = false
  let failures = 0
  let nextAt = 0
  let timer: ReturnType<typeof setTimeout> | null = null
  /** Counts the stops: a read from before one says nothing any more. */
  let stops = 0

  function ask() {
    wanted = true
    // Something new to read, perhaps as the server is back: not held up long by what failed before.
    if (failures > 0) {
      failures = 0
      nextAt = Math.min(nextAt, Date.now() + RETRY_AFTER[0]!)
      if (timer) clearTimeout(timer)
      timer = null
    }
    void run()
  }

  async function run() {
    if (reading || timer || !wanted) return
    const wait = nextAt - Date.now()
    if (wait > 0) {
      timer = setTimeout(() => {
        timer = null
        void run()
      }, wait)
      return
    }
    const mine = stops
    wanted = false
    reading = true
    const startedAt = Date.now()
    const worked = await read().catch(() => false)
    if (mine !== stops) return
    reading = false
    if (worked) {
      failures = 0
      nextAt = Date.now() + Math.min(Math.max((Date.now() - startedAt) * 4, 300), 10_000)
    } else {
      const retry = RETRY_AFTER[failures++]
      if (retry === undefined) failures = 0
      else wanted = true
      nextAt = Date.now() + (retry ?? 0)
    }
    void run()
  }

  /** Forgets what was asked for. It can be asked again. */
  function stop() {
    stops++
    if (timer) clearTimeout(timer)
    timer = null
    wanted = reading = false
    failures = nextAt = 0
  }

  return { ask, stop }
}

/** {@link keepFresh} for as long as the component is mounted. */
export function useKeepFresh(read: () => Promise<boolean>) {
  const fresh = keepFresh(read)
  onBeforeUnmount(fresh.stop)
  return fresh
}
