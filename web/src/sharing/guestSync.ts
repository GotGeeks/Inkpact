import { reactive, ref } from 'vue'
import type * as Y from 'yjs'
import { holdsContent } from '../editor/firstParagraph'
import type { OfflineDocument } from '../offline/offlineDocument'
import type { PageSync } from '../stores/sync'
import {
  SyncClient,
  type ConnectionStatus,
  type PageHandle,
  type SyncClientOptions,
} from '../sync/syncClient'
import { linkSyncUrl } from './guest'

/** What the editor needs of a sync: the member's store and a guest's link both give it. */
export interface EditorSync {
  open(
    pageId: string,
    /** `document`: a member's copy on the device. A guest has none, and their sync ignores it. */
    options?: { readOnly?: boolean; init?: (doc: Y.Doc) => void; document?: OfflineDocument },
  ): PageHandle
  close(pageId: string): void
  readonly pages: Record<string, PageSync | undefined>
  readonly connection: ConnectionStatus
}

export interface GuestSync extends EditorSync {
  destroy(): void
}

export interface GuestSyncOptions {
  /** The server ended the link's session (revoked, or the session is gone): nothing more comes on this socket. */
  onEnded: () => void
  /** Connecting keeps failing: the link may have expired or been revoked, which a refused upgrade does not say. */
  onConnectFailing: () => void
  /** A page changed state (the server may have ended it: `missing`). */
  onPageChange?: (pageId: string, sync: PageSync | undefined) => void
  onError?: (code: string) => void
  /** A Sync, or the page replaced on the server, took away typing the server never got: there is no copy to keep it in. */
  onEditsLost?: (pageId: string) => void
  /** For the tests: a socket of their own. */
  createSocket?: SyncClientOptions['createSocket']
}

/**
 * The sync of someone who opened a share link (run 2.4, decision 7): the same client and frames as a member's, on the link's
 * socket, with no subprotocol (a guest has no account) and **nothing kept on the device**. There is no offline copy, so a
 * guest's edits are never offline: the editor is read-only while the socket is not open (`PageEditor`), and nothing can be
 * lost to a block that was deleted meanwhile.
 */
export function createGuestSync(linkId: string, options: GuestSyncOptions): GuestSync {
  const connection = ref<ConnectionStatus>('connecting')
  const pages = ref<Record<string, PageSync | undefined>>({})

  const client = new SyncClient({
    url: linkSyncUrl(window.location, linkId),
    createSocket: options.createSocket,
    onStatus: (status) => (connection.value = status),
    onPageChange: (pageId) => {
      const handle = client.get(pageId)
      const next = { ...pages.value }
      if (handle) next[pageId] = snapshot(handle)
      else delete next[pageId]
      pages.value = next
      options.onPageChange?.(pageId, next[pageId])
    },
    onSessionEnded: options.onEnded,
    onConnectFailing: options.onConnectFailing,
    onError: options.onError,
    onEditsLost: options.onEditsLost ? (pageId) => options.onEditsLost!(pageId) : undefined,
  })

  function open(
    pageId: string,
    openOptions: { readOnly?: boolean; init?: (doc: Y.Doc) => void } = {},
  ): PageHandle {
    const handle = client.subscribe(pageId, {
      readOnly: openOptions.readOnly,
      init: openOptions.init,
    })
    pages.value = { ...pages.value, [pageId]: snapshot(handle) }
    return handle
  }

  return reactive({
    connection,
    pages,
    open,
    close: (pageId: string) => client.unsubscribe(pageId),
    destroy: () => client.destroy(),
  }) as GuestSync
}

function snapshot(handle: PageHandle): PageSync {
  return {
    state: handle.state,
    readOnly: handle.readOnly,
    unsent: handle.unconfirmed,
    firstSyncBytes: handle.firstSyncBytes,
    hasContent: holdsContent(handle.doc),
  }
}

/**
 * What the editor needs to show a page to a guest (`PageEditor`'s `guest`): the link's sync, where its files are, and the
 * pages of the subtree, the only pages a link in the text can open.
 */
export interface GuestEditorContext {
  sync: EditorSync
  /** `linkBase(linkId)`. */
  base: string
  /** The ids of the subtree's pages; a new array when the subtree changes, so links are looked at again. */
  pageIds: readonly string[]
  /** The emoji of a page of the subtree, which a link to it shows. */
  iconOf?: (pageId: string) => string | undefined
  /** Opens a page of the subtree in the guest view, in this tab or a new one. */
  openPage: (pageId: string, newTab: boolean) => void
  /** A link points to a page the subtree does not have (yet): the view reads the subtree again, once per page. */
  lookFor?: (pageId: string) => Promise<void>
}
