import { defineStore } from 'pinia'
import { ref } from 'vue'
import { ApiError, api } from '../api'
import { keepFresh } from '../composables/keepFresh'
import { onTabVisible } from '../composables/onTabVisible'
import type { SharedPage } from '../tree/types'
import { useNotificationsStore } from './notifications'

/**
 * The pages other people shared with the person, in workspaces they are not a member of (run 2.3): the "Shared with me"
 * section of the sidebar. Read when the app starts, when the server says that sharing changed, when the tab gets back in
 * view, and when a page of theirs closes because a share went, so that a share taken away leaves the list at once. The
 * newest read wins.
 */
export const useSharedStore = defineStore('shared', () => {
  const items = ref<SharedPage[]>([])
  const loaded = ref(false)
  /** Counts the changes of sharing the server told of, for a dialog that shows who a page is shared with. */
  const changes = ref(0)
  const notifications = useNotificationsStore()
  let reads = 0
  let stopWatching: (() => void) | null = null

  async function load(): Promise<boolean> {
    const mine = ++reads
    try {
      const answer = await api<SharedPage[]>('GET', '/api/shared')
      // A newer read has taken over, and answers for this one.
      if (mine !== reads) return true
      items.value = answer
      loaded.value = true
      return true
    } catch {
      // The list stays as it was: it is read again when the tab is back in view, and nothing here is worth a notice.
      return false
    }
  }

  const fresh = keepFresh(load)

  /** The server says that sharing changed in a workspace: a share, a link, a member or a role. */
  function changed() {
    changes.value++
    fresh.ask()
  }

  /** A page that is in the list may have another title now, or be in the trash. */
  function treeChanged(workspaceId: string) {
    if (items.value.some((item) => item.workspaceId === workspaceId)) fresh.ask()
  }

  /** The shared page whose share this person holds on this page, if it is one they were given directly. */
  const forPage = (pageId: string) => items.value.find((item) => item.pageId === pageId)

  /**
   * Gives up a share the person was given: the page, and everything in it, leave their sidebar. True when it went (also
   * when it was gone already); false after telling the person why not.
   */
  async function leave(item: SharedPage): Promise<boolean> {
    try {
      await api(
        'DELETE',
        `/api/pages/${encodeURIComponent(item.pageId)}/shares/${encodeURIComponent(item.shareId)}`,
      )
    } catch (error) {
      // A share that is gone already is what was wanted.
      if (!(error instanceof ApiError && error.status === 404)) {
        notifications.post({
          type: 'error',
          code: error instanceof ApiError ? error.code : 'unknown',
        })
        return false
      }
    }
    items.value = items.value.filter((other) => other.shareId !== item.shareId)
    void load()
    return true
  }

  function watchFocus() {
    stopWatching ??= onTabVisible(() => void load())
  }

  function reset() {
    stopWatching?.()
    stopWatching = null
    fresh.stop()
    reads++
    items.value = []
    loaded.value = false
  }

  return { items, loaded, load, changes, changed, treeChanged, forPage, leave, watchFocus, reset }
})
