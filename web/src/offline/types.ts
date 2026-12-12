/** A local partition selects cached data; it is never evidence of server authorization. */
export interface PageKey {
  userId: string
  workspaceId: string
  pageId: string
}

export interface CachedPage extends PageKey {
  title: string
  inTrash: boolean
  ownTrash: boolean
  canEdit: boolean
  /** The server's full initial Sync has been committed locally. */
  ready: boolean
  lastOpened: number
}

export interface CachedSnapshot extends PageKey {
  writerId: string
  update: Uint8Array
  /** Numeric because IndexedDB index keys cannot be booleans. */
  unconfirmed: 0 | 1
}

export interface CachedRecovery extends PageKey {
  id: string
  before: Uint8Array
}

export interface OfflineRepository {
  findPage(userId: string, pageId: string): Promise<CachedPage | null>
  readSnapshots(key: PageKey): Promise<CachedSnapshot[]>
  saveSnapshot(
    metadata: CachedPage,
    writerId: string,
    update: Uint8Array,
    unconfirmed: boolean,
    authoritativeMetadata: boolean,
    mergedSnapshots?: readonly CachedSnapshot[],
  ): Promise<void>
  saveRecovery(recovery: CachedRecovery): Promise<void>
  listRecoveries(userId: string): Promise<CachedRecovery[]>
  deleteRecovery(id: string): Promise<void>
  cleanup(maxCleanPages: number): Promise<number>
  /**
   * Removes the account's pages that the server has (no unconfirmed snapshot, no recovery copy): all of them when it signs
   * out, or those of every workspace but `keepWorkspaces` when the person is no longer in the others (run 2.1).
   */
  forgetConfirmed(userId: string, keepWorkspaces?: readonly string[]): Promise<number>
  /**
   * Removes a page's copy on this device: its record and every tab's snapshot, unconfirmed or not. The person discarded a
   * change the server refused (run B.10), which any tab may have merged; the other tabs are told, and one whose page is
   * fine saves its snapshot again. Recovery copies of lost edits are kept.
   */
  removePage(key: PageKey): Promise<void>
}
