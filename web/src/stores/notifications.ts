import { defineStore } from 'pinia'
import { ref } from 'vue'

/**
 * Things the person should be told about, shown as toasts. They carry what happened, not the words: the toaster turns
 * them into text in the language of the page.
 */
export type Notice =
  | { type: 'error'; code: string; retryAfterSeconds?: number }
  | { type: 'trashed'; pageId: string; title: string }
  | { type: 'restored'; pageId: string; title: string; toTopLevel: boolean }
  /** So many pages were deleted from the trash for good (run 2.9b). */
  | { type: 'deletedForGood'; count: number }
  /** The person deleted the workspace `name` (run 2.9c). */
  | { type: 'workspaceDeleted'; name: string }
  /** The workspace that was open is no longer theirs: somebody deleted it, or took them out of it. */
  | { type: 'workspaceGone'; name: string }
  | { type: 'pageCreated'; pageId: string; title: string }
  /** Offline edits to the page titled `title` were deleted by a change from elsewhere, and kept in the page `pageId`; `inOwnWorkspace` when it is in the person's own workspace, since they may not add pages beside it (run 2.3). */
  | { type: 'editsKept'; pageId: string; title: string; inOwnWorkspace?: boolean }
  /** The copy of such edits could not be made yet: it is tried again when the connection is back. */
  | { type: 'editsWaiting'; title: string }
  /** The copy of such edits is larger than the server takes (a page too large to open), so it cannot be made. */
  | { type: 'editsTooLarge'; title: string }
  /** A version of the page was restored (run B.5b); what was there before is kept in its history. */
  | { type: 'versionRestored'; pageId: string; title: string }

export type PostedNotice = Notice & { id: number }

export const useNotificationsStore = defineStore('notifications', () => {
  const notices = ref<PostedNotice[]>([])
  let next = 1

  function post(notice: Notice) {
    notices.value.push({ ...notice, id: next++ })
  }

  function dismiss(id: number) {
    notices.value = notices.value.filter((notice) => notice.id !== id)
  }

  return { notices, post, dismiss }
})
