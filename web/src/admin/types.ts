/** What the server answers under `/api/admin` (run 2.9). Sizes are in bytes, times are ISO strings. */

export interface PersonRef {
  id: string
  displayName: string
}

/** `name` is null when the administrator cannot see the workspace in the app: then it is "a workspace of" its owner. */
export interface WorkspaceRef {
  id: string
  name: string | null
  owner: PersonRef
}

/** `title` is null when the administrator cannot open the page in the app. */
export interface PageRef {
  id: string
  title: string | null
}

/** Someone with an account, as `GET /api/admin/people` lists them. */
export interface Account {
  id: string
  displayName: string
  email: string
  isAdmin: boolean
  createdAt: string
  /** The newest session, or else the last login in the security log; null when neither is there. */
  lastSeenAt: string | null
  hasPassword: boolean
  /** Whether a login at the identity provider belongs to it. */
  linked: boolean
  devices: number
  workspaces: number
  blockedAt: string | null
  /** Their own limit on files, in bytes: 0 is none, null is the one for everyone (run 2.9c). */
  quotaBytes: number | null
}

export interface People {
  people: Account[]
  /** The limit on files for everyone, in bytes; 0 is none. */
  quotaPerPerson: number
}

/** What goes with an account, as `GET /api/admin/people/{id}/deletion` says it: numbers only. */
export interface DeletionPreview {
  workspaces: number
  pages: number
  sharedPages: number
  handedOver: number
}

export interface DiskRoom {
  free: number
  total: number
}

/** How many pages, and the bytes of their files and of their history. */
export interface Use {
  pages: number
  files: number
  versions: number
}

export interface PersonUse extends Use {
  person: PersonRef
  /** How much their files may take, in bytes; null without a limit. */
  limit: number | null
  workspaces: (Use & { workspace: WorkspaceRef })[]
}

/**
 * The stored files that no page has any more (run 2.9b), not counted in the rest. `from` and `until`: when the first and
 * the last of them go, or up to a day later; null when there are none, or when the server keeps them. `keptForDump`: the
 * time of the oldest dump that holds files whose time is over, null when none does.
 */
export interface UnusedFiles {
  count: number
  bytes: number
  from: string | null
  until: string | null
  keptForDump: string | null
}

export interface StorageUse {
  database: number
  files: number
  /** Null when the folder cannot be read. */
  dumps: number | null
  /** Null when the system does not say. */
  disk: DiskRoom | null
  unused: UnusedFiles
  people: PersonUse[]
}

export interface RefusedChanges {
  page: PageRef
  workspace: WorkspaceRef
  /** Null for a guest, or an account that is gone. */
  person: PersonRef | null
  count: number
  bytes: number
  firstAt: string
  lastAt: string
}

export interface StuckPage {
  page: PageRef
  workspace: WorkspaceRef
  times: number
  since: string
}

/** Something to look at: a code, and what goes with that code. */
export interface Attention {
  code: string
  reason?: string
  disk?: DiskRoom
  needed?: number
  count?: number
  pages?: StuckPage[]
}

export interface ServerStatus {
  version: string
  development: boolean
  update: { version: string; url: string } | null
  attention: Attention[]
  /** Whether a mail server is set (run 2.10); not there on an older server. */
  mail?: boolean
}

export interface AuditLine {
  id: number
  at: string
  type: string
  person: PersonRef | null
  email: string | null
  ip: string | null
  userAgent: string | null
  workspace: WorkspaceRef | null
  page: PageRef | null
}

export interface DumpFile {
  name: string
  at: string
  kind: string
  bytes: number
}

export interface BackupState {
  daily: boolean
  /** How many of the daily ones stay; 0 keeps them all. */
  keep: number
  running: boolean
  failure: { reason: string; at: string } | null
  /** Null when the folder cannot be read. */
  dumps: DumpFile[] | null
}
