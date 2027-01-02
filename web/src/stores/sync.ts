import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import * as Y from 'yjs'
import { ApiError, api } from '../api'
import { keepFresh } from '../composables/keepFresh'
import { holdsContent } from '../editor/firstParagraph'
import { isOfflineIdentityEvent, readOfflineIdentity } from '../offline/identity'
import type { OfflineDocument } from '../offline/offlineDocument'
import type { CachedRecovery } from '../offline/types'
import { isFolder, mayEdit } from '../tree/treeModel'
import type { PageDetail, WorkspaceSummary } from '../tree/types'
import { useAuthStore } from './auth'
import { useFavoritesStore } from './favorites'
import { useNotificationsStore } from './notifications'
import { useOfflineStore } from './offline'
import { useSharedStore } from './shared'
import { useTagsStore } from './tags'
import { useTreeStore } from './tree'
import { newPageId } from '../sync/pageCopy'
import { ALL_LISTS, ChangedList, EVERY_WORKSPACE } from '../sync/protocol'
import {
  SyncClient,
  syncProtocols,
  syncUrl,
  type ConnectionStatus,
  type PageHandle,
  type PageState,
} from '../sync/syncClient'

/** What the page view needs to know about an open page. Plain data, so Vue can watch it. */
export interface PageSync {
  state: PageState
  readOnly: boolean
  unsent: boolean
  /** About how large the page is, from its first Sync (see <code>PageHandle.firstSyncBytes</code>). */
  firstSyncBytes: number
  /** Something of the page is in this tab, in step with the server or not (`holdsContent`). */
  hasContent: boolean
}

function without(pages: Record<string, PageSync>, pageId: string): Record<string, PageSync> {
  const rest = { ...pages }
  delete rest[pageId]
  return rest
}

/** Edits of this tab that a Sync deleted, as the page was just before: waiting to be kept as a copy (`useKeepLostEdits`). */
export interface LostEdits {
  id: string
  pageId: string
  before: Uint8Array
  userId?: string
  workspaceId?: string
  durable: boolean
  ready: boolean
}

/** `live`: the socket is open and every open page is in step with the server. */
export type SyncDisplay = 'connecting' | 'live' | 'offline'

/**
 * The tab's one sync socket, made when the app starts and ended when the person leaves. It carries the pages that are open,
 * and says when a page tree changed, so it is there without a page too. The client itself knows nothing of Vue: this store
 * turns its callbacks into refs.
 */
/** Where a tab says it discarded a refused change, for the other tabs of this browser (run B.10). */
const DISCARDED_KEY = 'inkpact.discardedChange'

export const useSyncStore = defineStore('sync', () => {
  const auth = useAuthStore()
  const notifications = useNotificationsStore()
  const offline = useOfflineStore()
  const tree = useTreeStore()

  const connection = ref<ConnectionStatus>('connecting')
  const pages = ref<Record<string, PageSync>>({})
  /** Set when the server ended the session, or when connecting keeps failing and the sign-in state says so. */
  const sessionEnded = ref(false)
  const accountChanged = ref(false)
  const lostEdits = ref<LostEdits[]>([])
  let client: SyncClient | null = null
  let generation = 0
  let clientUserId: string | null = null
  const documents = shallowRef(new Map<string, OfflineDocument>())
  const loadedRecoveries = new Set<string>()
  const failedRecoveryDeletes = new Set<string>()

  const live = computed(
    () =>
      connection.value === 'open' &&
      Object.values(pages.value).every(
        (page) => page.state !== 'syncing' && page.state !== 'blocked',
      ),
  )
  /** Some open page has changes the server has not confirmed yet. */
  const unsent = computed(() => Object.values(pages.value).some((page) => page.unsent))
  const display = computed<SyncDisplay>(() =>
    live.value ? 'live' : connection.value === 'offline' ? 'offline' : 'connecting',
  )
  const unsafeToLeave = computed(() => {
    if (lostEdits.value.some((lost) => !lost.durable)) return true
    return Object.entries(pages.value).some(([pageId, page]) => {
      if (!page.unsent) return false
      const document = documents.value.get(pageId)
      const status = document && offline.statusFor(document.metadata)
      return !status || status.pending || !!status.error
    })
  })

  function snapshot(handle: PageHandle): PageSync {
    return {
      state: handle.state,
      readOnly: handle.readOnly,
      unsent: handle.unconfirmed,
      firstSyncBytes: handle.firstSyncBytes,
      hasContent: holdsContent(handle.doc),
    }
  }

  function warnBeforeUnload(event: BeforeUnloadEvent) {
    if (!unsafeToLeave.value) return
    event.preventDefault()
    event.returnValue = ''
  }

  /** Asks the server who is signed in. A server that cannot be reached says nothing about the session. */
  async function checkSession() {
    try {
      await auth.load()
    } catch {
      return
    }
    if (!auth.user) sessionEnded.value = true
  }

  /** Another tab changed the account, or (`signedOut`) nobody is signed in any more. */
  function identityChanged(signedOut = false) {
    if (accountChanged.value) return
    client?.stopForIdentityChange()
    const startsOver = signedOut || Object.keys(pages.value).length > 0
    if (
      client &&
      startsOver &&
      !unsent.value &&
      !unsafeToLeave.value &&
      lostEdits.value.length === 0
    ) {
      sessionEnded.value = true
      return
    }
    accountChanged.value = true
  }

  function onStorage(event: StorageEvent) {
    discardedElsewhere(event)
    if (!clientUserId || !isOfflineIdentityEvent(event)) return
    if (readOfflineIdentity() !== clientUserId) identityChanged()
  }

  async function authorizeConnection(
    expected: string,
    mine: number,
  ): Promise<'allow' | 'retry' | 'stop'> {
    try {
      const state = await auth.readState()
      if (mine !== generation || accountChanged.value) return 'stop'
      const remembered = readOfflineIdentity()
      if (
        !state.user ||
        state.user.id !== expected ||
        (remembered !== null && remembered !== expected)
      ) {
        identityChanged(!state.user)
        return 'stop'
      }
      auth.acceptState(state)
      return 'allow'
    } catch (error) {
      if (!(error instanceof ApiError) || error.code !== 'network_error')
        console.error('The sync account could not be checked', error)
      return 'retry'
    }
  }

  /** The pages checked after one reconnect (the open one, others still sending) share one read of the workspaces. */
  let workspacesRead: {
    expected: string
    request: Promise<WorkspaceSummary[]>
    /** The tree store's list version when the read started: an answer older than a change made here is not the list. */
    since: number
  } | null = null
  function readWorkspaces(expected: string): {
    request: Promise<WorkspaceSummary[]>
    since: number
  } {
    if (workspacesRead?.expected === expected) return workspacesRead
    const since = tree.listVersion()
    const request = api<WorkspaceSummary[]>(
      'GET',
      '/api/workspaces',
      undefined,
      undefined,
      expected,
    ).finally(() => {
      if (workspacesRead?.request === request) workspacesRead = null
    })
    workspacesRead = { expected, request, since }
    return workspacesRead
  }

  async function authorizePage(
    expected: string,
    mine: number,
    pageId: string,
  ): Promise<'edit' | 'read' | 'blocked' | 'missing' | 'retry' | 'stop'> {
    try {
      const read = readWorkspaces(expected)
      const [detail, workspaces] = await Promise.all([
        api<PageDetail>(
          'GET',
          `/api/pages/${encodeURIComponent(pageId)}`,
          undefined,
          undefined,
          expected,
        ),
        read.request,
      ])
      if (mine !== generation || accountChanged.value) return 'stop'
      tree.updateWorkspaces(workspaces, read.since)
      if (isFolder(detail.page)) {
        // The view that shows it finds out from the tree and leaves; a page that no view shows is only here.
        void tree.load().catch(() => undefined)
        if (!discardHandlers.has(pageId)) void keepEditsOfFolder(pageId)
        return 'missing'
      }
      const workspace = workspaces.find((item) => item.id === detail.workspaceId)
      if (!workspace) {
        void useSharedStore().load()
        return 'missing'
      }
      const document = documents.value.get(pageId)
      // The person's role on this page (run 2.3), which counts shares; the workspace role alone would not.
      const canEdit = mayEdit(detail.role)
      // A share that changed under an open page changes the tree too: its buttons and its shares are read again.
      if (tree.workspace?.id === detail.workspaceId && tree.roleOf(pageId) !== detail.role)
        void tree.load().catch(() => undefined)
      tree.noteOpenRole(pageId, detail.role)
      document?.refreshMetadata({
        ...document.metadata,
        title: detail.page.title,
        inTrash: detail.inTrash,
        ownTrash: detail.page.deletedAt !== undefined,
        canEdit,
      })
      if (canEdit) return 'edit'
      return document?.unconfirmed || client?.get(pageId)?.unconfirmed ? 'blocked' : 'read'
    } catch (error) {
      if (mine !== generation) return 'stop'
      if (error instanceof ApiError && error.code === 'session_changed') {
        identityChanged()
        return 'stop'
      }
      if (error instanceof ApiError && (error.status === 403 || error.status === 404)) {
        // A share that was taken away leaves the "Shared with me" list as the page closes (run 2.3).
        void useSharedStore().load()
        return 'missing'
      }
      if (!(error instanceof ApiError) || error.code !== 'network_error')
        console.error('The page permission could not be checked', error)
      return 'retry'
    }
  }

  function rememberLostEdits(
    pageId: string,
    before: Uint8Array,
    document = documents.value.get(pageId),
  ) {
    const id = newPageId()
    const userId = document?.metadata.userId ?? clientUserId ?? undefined
    const workspaceId = document?.metadata.workspaceId
    const lost: LostEdits = {
      id,
      pageId,
      before,
      userId,
      workspaceId,
      durable: false,
      ready: !document,
    }
    lostEdits.value = [...lostEdits.value, lost]
    if (!document || !userId || !workspaceId) return
    const recovery: CachedRecovery = { id, pageId, userId, workspaceId, before }
    void document.protect(recovery).then(() => {
      lostEdits.value = lostEdits.value.map((item) =>
        item.id === id ? { ...item, durable: true, ready: true } : item,
      )
    })
  }

  /** The folders whose edits are being kept now. */
  const keepingEdits = new Set<string>()

  /**
   * A page became a folder (run 2.10c), which has no text, while this device had changes to it that the server did not have:
   * they are kept as a page beside the folder, as edits that a Sync deleted are. What the device had of the page goes after
   * that, and not before the copy is written. A view that shows the page has let go of its document first.
   */
  async function keepEditsOfFolder(pageId: string) {
    const userId = auth.user?.id ?? auth.offlineUserId
    if (!userId || keepingEdits.has(pageId)) return
    keepingEdits.add(pageId)
    try {
      let session = documents.value.get(pageId)
      const handle = client?.get(pageId)
      if (!session) {
        const saved = await (await offline.repository()).findPage(userId, pageId)
        if (saved?.ready) session = await offline.prepare(saved, false)
      }
      const doc = session?.doc ?? handle?.doc
      if (doc && (session?.unconfirmed || handle?.unconfirmed)) {
        rememberLostEdits(pageId, Y.encodeStateAsUpdate(doc), session)
        // The copy is made once there is a connection, and an app that begins with this address has not asked for one.
        ensureClient()
      }
      client?.discard(pageId)
      // Writes the copy before it removes the page, and removes nothing when it cannot be written.
      if (session) await offline.discard(session)
    } catch (error) {
      // What was typed is still on the device, and the next time the folder is opened it is tried again.
      console.error('The edits of a page that became a folder could not be kept', error)
    } finally {
      keepingEdits.delete(pageId)
    }
  }

  /** Recovers copies left by a previous tab, but only from the currently verified account. */
  async function loadRecoveries(userId: string) {
    if (loadedRecoveries.has(userId)) return
    try {
      const db = await offline.repository()
      const recoveries = await db.listRecoveries(userId)
      if ((auth.user?.id ?? auth.offlineUserId) !== userId) return
      const known = new Set(lostEdits.value.map((lost) => lost.id))
      lostEdits.value = [
        ...lostEdits.value,
        ...recoveries
          .filter((recovery) => !known.has(recovery.id))
          .map((recovery) => ({ ...recovery, durable: true, ready: true })),
      ]
      loadedRecoveries.add(userId)
      offline.clearError('recoveryRead')
      if (recoveries.length > 0) ensureClient()
    } catch (error) {
      console.error('Offline recovery copies could not be loaded', error)
      offline.reportError('recoveryRead', error)
    }
  }

  const workspaceList = keepFresh(() =>
    tree.refreshWorkspaces().then(
      () => true,
      () => false,
    ),
  )

  function treeChanged(workspaceId: string, version: number) {
    // The person can no longer see it: the workspace may be gone, or the share they saw it through.
    if (version === 0) return sharingChanged(workspaceId)
    tree.treeChanged(workspaceId, version)
    useSharedStore().treeChanged(workspaceId)
  }

  /** What the server says changed beside the page tree, here or on another device, is read again where it is shown. */
  function listsChanged(workspaceId: string, lists: number) {
    const every = workspaceId === EVERY_WORKSPACE
    if (every || workspaceId === tree.workspace?.id) {
      if (lists & ChangedList.Tags) useTagsStore().changed()
      if (lists & ChangedList.Favorites) useFavoritesStore().changed()
    }
    if (lists & ChangedList.Sharing) sharingChanged(workspaceId)
  }

  /** What the person may see and do can be different now: the workspaces they are in, what is shared with them, the tree. */
  function sharingChanged(workspaceId: string) {
    useSharedStore().changed()
    workspaceList.ask()
    // The version of a tree stays the same when a role in it changes. After an outage the shell reads the tree itself.
    tree.treeChanged(workspaceId, 0)
  }

  function ensureClient(): SyncClient {
    if (client) return client
    sessionEnded.value = false
    accountChanged.value = false
    clientUserId = auth.user?.id ?? auth.offlineUserId
    const expected = clientUserId
    const mine = ++generation
    let openedBefore = false
    client = new SyncClient({
      url: syncUrl(window.location),
      protocols: syncProtocols(expected ?? undefined),
      beforeConnect: expected ? () => authorizeConnection(expected, mine) : undefined,
      beforeSubscribe: expected ? (pageId) => authorizePage(expected, mine, pageId) : undefined,
      onStatus: (status) => {
        connection.value = status
        if (status !== 'open') return
        // Back after an outage: what changed meanwhile was told to nobody here. Not at the start, when all was just read.
        if (openedBefore) listsChanged(EVERY_WORKSPACE, ALL_LISTS)
        openedBefore = true
      },
      onPageChange: (pageId) => {
        const handle = client?.get(pageId)
        // The server ended the page (run 2.1: the person was removed from its workspace, or left it in another tab): the
        // list of workspaces is read again, and the switcher drops that one.
        if (handle?.state === 'missing' && pages.value[pageId]?.state !== 'missing')
          void tree.refreshWorkspaces().catch((error: unknown) => {
            if (!(error instanceof ApiError) || error.code !== 'network_error')
              console.error('The workspaces could not be read again', error)
          })
        if (handle?.state === 'synced') {
          const document = documents.value.get(pageId)
          document?.markReady()
          if (!handle.unconfirmed) document?.markConfirmed()
        }
        if (handle) pages.value = { ...pages.value, [pageId]: snapshot(handle) }
        else pages.value = without(pages.value, pageId)
      },
      onSessionEnded: () => void checkSession().then(() => (sessionEnded.value = true)),
      onConnectFailing: expected ? undefined : () => void checkSession(),
      onError: (code) => notifications.post({ type: 'error', code }),
      onEditsLost: rememberLostEdits,
      onTreeChanged: treeChanged,
      onListsChanged: listsChanged,
    })
    window.addEventListener('beforeunload', warnBeforeUnload)
    window.addEventListener('storage', onStorage)
    return client
  }

  /** Opens the socket, if there is none yet: what others change in the page tree shows at once on every screen. */
  function start() {
    ensureClient()
  }

  /** Starts receiving a page. The same page opened twice gives the same handle. */
  function open(
    pageId: string,
    options: { readOnly?: boolean; init?: (doc: Y.Doc) => void; document?: OfflineDocument } = {},
  ): PageHandle {
    const syncClient = ensureClient()
    const document = options.document
    const existing = syncClient.get(pageId)
    if (document && existing && existing.doc !== document.doc)
      document.adopt(existing.doc, existing.unconfirmed)
    if (document) documents.value = new Map(documents.value).set(pageId, document)
    const handle = syncClient.subscribe(pageId, {
      readOnly: options.readOnly,
      init: options.init,
      doc: document?.doc,
      unconfirmed: document?.unconfirmed,
      onDetach: () => {
        const attached = documents.value.get(pageId)
        if (!attached) return
        const next = new Map(documents.value)
        next.delete(pageId)
        documents.value = next
        offline.release(attached)
      },
    })
    pages.value = { ...pages.value, [pageId]: snapshot(handle) }
    return handle
  }

  /** The views that show a page, asked to discard its refused change when another tab discarded it (run B.10). */
  const discardHandlers = new Map<string, () => void>()

  /** A view that shows the page discards a refused change itself: it has to unmount the editor first. */
  function onDiscardRequest(pageId: string, handler: () => void): () => void {
    discardHandlers.set(pageId, handler)
    return () => {
      if (discardHandlers.get(pageId) === handler) discardHandlers.delete(pageId)
    }
  }

  /**
   * The person discarded a change the server will not take (`full`, `tooLarge`; run B.10): the page is forgotten on this
   * device, its offline copy too, so that it opens again from the server. The other tabs are told: one that holds the
   * same refused change discards it too, and one whose page is fine saves its own copy again. The caller has unmounted
   * the editor, which holds the document, and opens the page again after this.
   */
  async function discardUnsaved(pageId: string) {
    const document = documents.value.get(pageId)
    const userId = document?.metadata.userId ?? clientUserId
    // First the page, so nothing more of it is sent or saved; its detach lets the offline session go.
    client?.discard(pageId)
    if (document) await offline.discard(document)
    try {
      localStorage.setItem(DISCARDED_KEY, JSON.stringify({ pageId, userId, at: Date.now() }))
    } catch {
      // Storage is off (a private window): the other tabs keep what they have, and the page may come back in one of them.
    }
  }

  /** Another tab discarded a refused change on this page and removed the page's copy (run B.10). */
  function discardedElsewhere(event: StorageEvent) {
    if (event.key !== DISCARDED_KEY || !event.newValue || !client || !clientUserId) return
    let message: { pageId?: unknown; userId?: unknown }
    try {
      message = JSON.parse(event.newValue) as typeof message
    } catch {
      return
    }
    if (message.userId !== clientUserId || typeof message.pageId !== 'string') return
    const pageId = message.pageId
    const handle = client.get(pageId)
    if (!handle) return
    if (handle.state === 'full' || handle.state === 'tooLarge') {
      const handler = discardHandlers.get(pageId)
      if (handler) handler()
      else void discardUnsaved(pageId)
      return
    }
    documents.value.get(pageId)?.saveAgain()
  }

  /** The person left the page. Changes still on their way keep it open in the background until they are sent. */
  function close(pageId: string) {
    client?.unsubscribe(pageId)
    if (!client?.get(pageId)) pages.value = without(pages.value, pageId)
  }

  function localStatus(pageId: string) {
    const document = documents.value.get(pageId)
    return document ? offline.statusFor(document.metadata) : null
  }

  /**
   * Whether the page's content is here: something of it is in this tab, or it is empty and that is known, as it is in step
   * with the server or was saved on this device after that. If not, there is nothing of the page to call saved.
   */
  function hasContent(pageId: string) {
    const page = pages.value[pageId]
    return (
      page?.state === 'synced' ||
      page?.hasContent === true ||
      documents.value.get(pageId)?.metadata.ready === true
    )
  }

  function ownsDocument(document: OfflineDocument) {
    return documents.value.get(document.metadata.pageId) === document
  }

  async function forgetLostEdits(id: string): Promise<boolean> {
    const lost = lostEdits.value.find((item) => item.id === id)
    if (!lost) return true
    if (lost.durable) {
      try {
        await (await offline.repository()).deleteRecovery(id)
        failedRecoveryDeletes.delete(id)
        if (failedRecoveryDeletes.size === 0) offline.clearError('recoveryDelete')
      } catch (error) {
        console.error('The completed offline recovery could not be cleared', error)
        failedRecoveryDeletes.add(id)
        offline.reportError('recoveryDelete', error)
        return false
      }
    }
    lostEdits.value = lostEdits.value.filter((lost) => lost.id !== id)
    return true
  }

  function retryRecoveries() {
    lostEdits.value = [...lostEdits.value]
  }

  /** Ends the socket, when the person leaves. */
  function destroy() {
    workspaceList.stop()
    client?.destroy()
    client = null
    generation++
    clientUserId = null
    documents.value = new Map()
    loadedRecoveries.clear()
    failedRecoveryDeletes.clear()
    // The person is gone: what waited to be kept is theirs, and must not be written for whoever signs in next.
    lostEdits.value = []
    window.removeEventListener('beforeunload', warnBeforeUnload)
    window.removeEventListener('storage', onStorage)
    connection.value = 'connecting'
    pages.value = {}
    accountChanged.value = false
    sessionEnded.value = false
  }

  return {
    connection,
    pages,
    live,
    display,
    unsent,
    sessionEnded,
    accountChanged,
    identityChanged,
    lostEdits,
    unsafeToLeave,
    loadRecoveries,
    retryRecoveries,
    localStatus,
    hasContent,
    ownsDocument,
    start,
    open,
    close,
    discardUnsaved,
    keepEditsOfFolder,
    onDiscardRequest,
    forgetLostEdits,
    destroy,
  }
})
