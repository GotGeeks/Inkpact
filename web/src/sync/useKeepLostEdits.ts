import { watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError, api } from '../api'
import { useNotificationsStore } from '../stores/notifications'
import { useSyncStore, type LostEdits } from '../stores/sync'
import { ownWorkspace, useTreeStore } from '../stores/tree'
import { mayEdit } from '../tree/treeModel'
import type { PageChange, PageDetail } from '../tree/types'
import { copyUpdate, toBase64 } from './pageCopy'

/** The longest title the server takes, in UTF-16 units, as it counts them (TreeService.MaxTitleLength). */
const MAX_TITLE_LENGTH = 500

/** The start of `text` that is at most `max` UTF-16 units long, never cutting a character in half. */
function cut(text: string, max: number): string {
  let result = ''
  for (const character of text) {
    if (result.length + character.length > max) break
    result += character
  }
  return result
}

const unreachable = (error: unknown) => error instanceof ApiError && error.code === 'network_error'

/** Refused for its size, by the server or a proxy in front of it: where the copy goes makes no difference to that. */
const refusedForSize = (error: unknown) => error instanceof ApiError && error.status === 413

/**
 * The server itself says the copy is larger than a page may be (`content_too_large`, SyncOptions.MaxCopyBytes): it never
 * will be made. A 413 from a proxy (its own body limit) has no such code, and is a failure like any other.
 */
const tooLarge = (error: unknown) => error instanceof ApiError && error.code === 'content_too_large'

/**
 * Keeps edits that a Sync deleted (see `onEditsLost` in the sync client) as a new page right after the page they were
 * made on, in that page's workspace, titled after it, and tells the person where they are.
 *
 * The page and its content are made by one request, with an id chosen here: when its answer is lost and it is sent again,
 * the server gives the page it made rather than a second one, and there is never a page without its content. When
 * the place beside the page is gone (it or its parent is in the trash), the copy goes to the top level. When the person
 * may not add a page there (a viewer, or someone who has only a share on the page: editor on its parent is what it takes,
 * run 2.2), it goes to the top level of their own workspace instead, and the notice says so (run 2.3). A copy that cannot be
 * made now is tried again when the connection is back or the workspace has been read, and the person is told once that it
 * is waiting. A copy the server says is too large is not tried again (it would send megabytes for the same answer), and the
 * person is told that once, also after having been told it was waiting. Either way the edits wait in the tab, and they go
 * when the person signs out.
 */
export function useKeepLostEdits() {
  const { t } = useI18n()
  const sync = useSyncStore()
  const tree = useTreeStore()
  const notifications = useNotificationsStore()
  const busy = new Set<string>()
  /** What the person was told about which lost edits (`id:type`), so that a failure that comes back is not said again. */
  const told = new Set<string>()
  /** The id each copy gets: every try for the same edits asks for the same page. */
  const copyIds = new Map<string, string>()
  /** The content of each copy, in base64: written once, not again for every try (it can be megabytes). */
  const contents = new Map<string, string>()
  /** Lost edits whose copy the server said is too large: never tried again. */
  const tooLargeIds = new Set<string>()

  function tell(lost: LostEdits, type: 'editsWaiting' | 'editsTooLarge', title: string) {
    const key = `${lost.id}:${type}`
    if (told.has(key)) return
    told.add(key)
    notifications.post({ type, title })
  }

  /** What is kept for lost edits that are no longer waiting: kept as a copy, or gone with the session. */
  function forget(id: string) {
    copyIds.delete(id)
    contents.delete(id)
    tooLargeIds.delete(id)
    for (const key of [...told]) if (key.startsWith(`${id}:`)) told.delete(key)
  }

  /** Whether the person may add a page under this parent: editor on it. A parent they cannot read, or that is gone, no. */
  async function mayAddUnder(parentId: string, lost: LostEdits): Promise<boolean> {
    try {
      const parent = await api<PageDetail>(
        'GET',
        `/api/pages/${encodeURIComponent(parentId)}`,
        undefined,
        undefined,
        lost.userId,
      )
      return mayEdit(parent.role)
    } catch (error) {
      if (error instanceof ApiError && (error.status === 403 || error.status === 404)) return false
      throw error
    }
  }

  const stillWaiting = (lost: LostEdits) => sync.lostEdits.some((other) => other.id === lost.id)

  /** The page the edits were made on, as the server has it; null when it is gone altogether. */
  async function pageOf(lost: LostEdits): Promise<PageDetail | null> {
    try {
      return await api<PageDetail>(
        'GET',
        `/api/pages/${encodeURIComponent(lost.pageId)}`,
        undefined,
        undefined,
        lost.userId,
      )
    } catch (error) {
      if (error instanceof ApiError && error.code === 'not_found') return null
      throw error
    }
  }

  async function keep(lost: LostEdits) {
    if (busy.has(lost.id) || tooLargeIds.has(lost.id)) return
    busy.add(lost.id)
    let title = t('tree.untitled')
    try {
      const original = await pageOf(lost)
      // A page that is gone has no workspace to ask about: its copy goes to the person's own (run 2.1: not the one that
      // happens to be open, which can be shared).
      let workspaceId =
        original?.workspaceId ??
        lost.workspaceId ??
        ownWorkspace(tree.workspaces)?.id ??
        tree.workspace?.id
      if (!workspaceId) return
      title = original?.page.title || title

      // Beside the page, when it is there and not in the trash. Someone who may not change the top level of its workspace
      // (a viewer, or with shares only) may still add a page beside it when they are an editor of its parent, as with a share
      // on a notebook; otherwise the copy goes to their own workspace (run 2.3).
      let beside = original && !original.inTrash ? original.page : null
      let inOwnWorkspace = false
      const listed = tree.workspaces.find((workspace) => workspace.id === workspaceId)
      if (original && listed && !mayEdit(listed.role)) {
        const placeBeside = beside?.parentId ? await mayAddUnder(beside.parentId, lost) : false
        const own = ownWorkspace(tree.workspaces)
        if (!placeBeside && own && own.id !== workspaceId) {
          workspaceId = own.id
          beside = null
          inOwnWorkspace = true
        }
      }
      const target = workspaceId

      // As much of the original's title as fits beside the words around it.
      const room = MAX_TITLE_LENGTH - t('sync.offlineCopyTitle', { title: '' }).length
      const id = copyIds.get(lost.id) ?? lost.id
      copyIds.set(lost.id, id)
      const content = contents.get(lost.id) ?? toBase64(copyUpdate(lost.before))
      contents.set(lost.id, content)
      const body = {
        id,
        title: t('sync.offlineCopyTitle', { title: cut(title, room) }),
        content,
        beforeId: null,
        expectedUserId: lost.userId,
      }
      const create = (parentId: string | null, afterId: string | null) =>
        api<PageChange>(
          'POST',
          `/api/workspaces/${encodeURIComponent(target)}/pages`,
          { ...body, parentId, afterId },
          undefined,
          lost.userId,
        )

      let made: PageChange
      try {
        made = await create(beside?.parentId ?? null, beside?.id ?? null)
      } catch (error) {
        if (
          !beside ||
          unreachable(error) ||
          refusedForSize(error) ||
          (error instanceof ApiError && error.code === 'session_changed')
        )
          throw error
        made = await create(null, null)
      }

      // The page is made with the edits in it. A person who left meanwhile has their copy, and nobody else is told.
      if (!stillWaiting(lost)) return
      if (!(await sync.forgetLostEdits(lost.id))) return
      forget(lost.id)
      notifications.post({ type: 'editsKept', pageId: made.page.id, title, inOwnWorkspace })
      await tree.load().catch(() => undefined)
    } catch (error) {
      if (!stillWaiting(lost)) return
      if (error instanceof ApiError && error.code === 'session_changed') sync.identityChanged()
      if (tooLarge(error)) {
        tooLargeIds.add(lost.id)
        tell(lost, 'editsTooLarge', title)
      } else {
        tell(lost, 'editsWaiting', title)
      }
    } finally {
      busy.delete(lost.id)
    }
  }

  watch(
    [() => sync.lostEdits, () => sync.display, () => tree.workspace],
    ([all, display]) => {
      // Lost edits that are gone (the person signed out) take what was kept for them along, the content above all.
      for (const id of new Set([...copyIds.keys(), ...contents.keys(), ...tooLargeIds]))
        if (!all.some((lost) => lost.id === id)) forget(id)
      if (display !== 'live') return
      for (const lost of all) if (lost.ready) void keep(lost)
    },
    { immediate: true },
  )
}
