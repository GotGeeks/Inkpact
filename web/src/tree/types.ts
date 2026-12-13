import type { TagRef } from '../tags/types'

/** A page as the server's tree shows it. */
export interface PageNode {
  id: string
  parentId: string | null
  title: string
  sortKey: string
  version: number
  updatedAt: string
  /** Only for pages in the trash. */
  deletedAt?: string
}

/**
 * Where a page goes among its new siblings: under `parentId` (null is the top level), between the two it names, or
 * last when it names none. The client never sends a sort key; the server makes it from the neighbours.
 */
export interface Position {
  parentId: string | null
  afterId?: string | null
  beforeId?: string | null
}

/** What a change did, as the server answers it. */
export interface PageChange {
  page: PageNode
  /** The page had changed since the version the client sent. The change was applied anyway. */
  conflict: boolean
  /** For a restore: back where it was, or to the top level because its parent is gone. */
  restoredTo?: 'original' | 'root'
}

/** A role as the server names it. */
export type Role = 'owner' | 'editor' | 'viewer'

/** A share to the person asking, on a page of the tree, with the role it gives (run 2.3). */
export interface TreeShare {
  pageId: string
  role: Role
}

export interface TreeResponse {
  treeVersion: number
  pages: PageNode[]
  /** The person's shares on pages of this tree; empty for an editor or owner of the workspace. */
  shares: TreeShare[]
}

export interface WorkspaceSummary {
  id: string
  name: string
  /** Null for a workspace the person only has shares in (`shared`): they have no role in it, only on some pages. */
  role: Role | null
  /** When it was made (ISO 8601): the oldest one a person owns opens when they chose none. */
  createdAt: string
  /** Only for a workspace the person is not a member of but has shares in. */
  shared?: boolean
}

export interface PageDetail {
  page: PageNode
  inTrash: boolean
  workspaceId: string
  tags: TagRef[]
  /** The person's role on this page: the workspace role, raised by a share on it or above it. */
  role: Role
}

/** A page shared with the person, in a workspace they are not a member of (`GET /api/shared`). */
export interface SharedPage {
  /** What the person sends to leave: `DELETE /api/pages/{pageId}/shares/{shareId}`. */
  shareId: string
  pageId: string
  title: string
  workspaceId: string
  workspaceName: string
  role: Role
  sharedBy: string
  sharedAt: string
}
