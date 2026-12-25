import type { JSONContent } from '@tiptap/core'

/** The kinds of version the server makes (run B.5b). The last two come with restore. */
export type VersionKind = 'automatic' | 'rename' | 'restore' | 'before_restore'

/**
 * Where a page's history stands: `ready` (everything is in a version), `pending` (something waits to be captured),
 * `failed` (the page could not be read), `full` (the workspace's cap is reached) or `off` (history is off).
 */
export type HistoryState = 'ready' | 'pending' | 'failed' | 'full' | 'off'

export interface VersionPerson {
  id: string
  displayName: string
}

export interface VersionSummary {
  id: string
  createdAt: string
  kind: VersionKind
  title: string
  /** Who made it, when that is one person (a rename, a restore); null for an automatic version. */
  createdBy: VersionPerson | null
  /** Whose edits it holds that the version before it does not, by name (run 2.7). */
  authors: VersionPerson[]
  /** Guests of a share link wrote in it too. */
  guests: boolean
  /** So did someone whose account is gone. */
  deletedAuthors: boolean
  /** False when there may be others: always for a version from before run 2.7, which names nobody. */
  authorsComplete: boolean
  bytes: number
  /**
   * Set while no retention or cap removes it: the page as it was before a restore, kept for a day. Null once that time has
   * passed, by the server's clock.
   */
  protectedUntil?: string | null
}

/** What can happen to a page outside its text (run 2.7b), as the server names it. */
export type ActivityKind =
  | 'todo_on'
  | 'todo_off'
  | 'completed'
  | 'reopened'
  | 'due_set'
  | 'due_cleared'
  | 'icon_set'
  | 'icon_removed'
  | 'moved'
  | 'tag_added'
  | 'tag_removed'
  | 'trashed'
  | 'restored'

/** Where a page was or went. `hidden`: a page that this person may not see, or that is gone; the server does not say which. */
export interface ActivityPlace {
  kind: 'top' | 'page' | 'hidden'
  title: string | null
}

export interface ActivitySummary {
  id: string
  at: string
  kind: ActivityKind
  /** Who did it; null when their account is gone. */
  by: VersionPerson | null
  /** A re-import did it, which that person started. */
  byImport: boolean
  tag: string | null
  due: string | null
  /** The emoji, for an icon that was set. */
  icon?: string | null
  /** For a move. */
  from: ActivityPlace | null
  /** For a move, and for a restore that did not go back to where the page was. */
  to: ActivityPlace | null
}

export interface VersionList {
  versions: VersionSummary[]
  /** What else happened to the page in the same stretch of time. */
  activity: ActivitySummary[]
  /** The ids of both, newest first. */
  order: string[]
  /** The cursor for the versions after these; null when there are none. */
  next: string | null
  state: HistoryState
  failure: string | null
  /** The page's content as stored when the list was read: a restore sends it back, and is refused if the page changed. */
  pageContent: string
}

/** A version to look at: its title, and its content as the editor's document (ProseMirror JSON). */
export interface VersionDetail {
  id: string
  createdAt: string
  kind: VersionKind
  title: string
  content: JSONContent
}

/** What a restore made: the version that keeps the page as it was, the restore's own, and the page's title and version after it. */
export interface RestoreAnswer {
  beforeVersionId: string
  restoreVersionId: string
  title: string
  version: number
}
