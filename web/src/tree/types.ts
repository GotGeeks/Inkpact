import type { TagRef } from '../tags/types'

/** A page as the server's tree shows it. */
export interface PageNode {
  id: string
  parentId: string | null
  /** A folder (run 2.10c), which holds other pages and nothing else; absent for a page. It never changes. */
  kind?: 'folder'
  title: string
  /** One emoji, shown before the title (issue 54); absent for a page without one. */
  icon?: string
  sortKey: string
  version: number
  updatedAt: string
  /** Only for pages in the trash. */
  deletedAt?: string
  /** Only in the trash (run 2.9b): when the page is deleted for good; absent when the server keeps it until someone does that. */
  deletesAt?: string
  /** Only in the trash (run 2.9b): how many pages are below it, which go with it. */
  pagesBelow?: number
  /** A to-do (run 2.5); the server leaves the three out for a page that is not one. */
  isTodo?: boolean
  /** When a to-do was done (ISO 8601); absent while it is not. */
  completedAt?: string
  /** When a to-do is due (ISO 8601, a date and a time); absent when it has no due date. */
  dueAt?: string
  /**
   * The person reading the tree has a reminder of this to-do (run 2.6), whether or not it went off; absent when they have
   * none. Only in what is read for one person: the tree and the answer to a to-do change.
   */
  reminder?: boolean
}

/** What a person can add to the tree. */
export type NewPageKind = 'page' | 'todo' | 'folder'

/** A change to a page's to-do fields: only the fields named change, and `dueAt: null` clears the due date. */
export interface TodoFields {
  isTodo?: boolean
  completed?: boolean
  dueAt?: string | null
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
  /** A folder (run 2.10c); absent for a page. */
  kind?: 'folder'
  /** The page's emoji: the tree of another workspace is not here to ask. */
  icon?: string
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
