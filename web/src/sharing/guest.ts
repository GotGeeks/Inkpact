import type { ShareRole } from './shares'

/**
 * Someone who opened a share link (run 2.4): a guest, not a user. They talk only to `/api/links/{linkId}/…`, where the
 * link's cookie is sent, and see the link's page and the pages below it.
 */

/** The answer to `POST /api/links/open`: which link, its page and the role it gives. */
export interface OpenedLink {
  linkId: string
  pageId: string
  role: ShareRole
}

/** A page of the link's subtree. The link's own page has no parent: what is above it is not the guest's. */
export interface GuestPage {
  id: string
  parentId: string | null
  /** A folder (run 2.10c), which has no text of its own; absent for a page. */
  kind?: 'folder'
  title: string
  /** One emoji, shown before the title; absent for a page without one. */
  icon?: string
  sortKey: string
  updatedAt: string
}

/** `GET /api/links/{linkId}/tree`: the link's page and the live pages below it, a parent before its children. */
export interface GuestTree {
  role: ShareRole
  pages: GuestPage[]
}

/** `GET /api/links/{linkId}/pages/{pageId}`. */
export interface GuestPageDetail {
  page: GuestPage
  role: ShareRole
}

// Any case, as the server writes and reads them.
const ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** A link's or a page's id as it may be put into an address: anything else from the address bar is refused. */
export function isGuestId(value: unknown): value is string {
  return typeof value === 'string' && ID.test(value)
}

/** Where everything of one link is: the link's cookie is sent to this path and nothing else. */
export function linkBase(linkId: string): string {
  if (!isGuestId(linkId)) throw new Error('not a link id')
  return `/api/links/${linkId.toLowerCase()}`
}

/** The link's sync socket on the page's own host, `wss:` under HTTPS. No subprotocol: a guest has no account. */
export function linkSyncUrl(location: Pick<Location, 'protocol' | 'host'>, linkId: string): string {
  return `${location.protocol === 'https:' ? 'wss:' : 'ws:'}//${location.host}${linkBase(linkId)}/sync`
}

/** The token in the address of a link (`/s#<token>`): the fragment, which the browser never sends. */
export function tokenOf(hash: string): string | null {
  const token = hash.startsWith('#') ? hash.slice(1) : hash
  // 32 bytes in base64url; anything else is not a token, and is not sent.
  return /^[A-Za-z0-9_-]{43}$/.test(token) ? token : null
}
