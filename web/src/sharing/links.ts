import type { ShareRole } from './shares'

/** How many links that work one page can have (the server's `LinkShareEndpoints.MaxPerPage`), for its message. */
export const MAX_LINKS_PER_PAGE = 20

/** A link's password, in characters: the server's `MinPasswordLength` and `MaxPasswordLength`. */
export const MIN_LINK_PASSWORD = 8
export const MAX_LINK_PASSWORD = 128

/**
 * How many days ahead a link's end date may be. The server allows 366 days from the moment it is made; the end of the day
 * chosen is up to a day later than its start, and a change to or from summer time or a clock a little off adds an hour or
 * so: 364 days keeps the last day offered inside the server's limit.
 */
export const MAX_LINK_DAYS = 364

/**
 * A link as the people who may share see it (`GET /api/pages/{id}/links`): never its token. `inherited`: it is on a page
 * above this one, and is revoked there. `counts`: it works now (not expired, its creator still has the role it gives, no
 * page above it in the trash).
 */
export interface PageLink {
  id: string
  pageId: string
  inherited: boolean
  role: ShareRole
  hasPassword: boolean
  expiresAt: string | null
  createdBy: string
  createdAt: string
  counts: boolean
}

/** A new link: its address, with the token in the fragment, is in this answer only. */
export interface CreatedLink {
  id: string
  url: string
  link: PageLink
}

/** `2026-12-18` for a date picker's value, in the browser's time zone. */
export function dateValue(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

/**
 * The moment a link chosen to end on `day` (a date picker's `yyyy-mm-dd`) stops working: the end of that day in the
 * browser's time zone, as an ISO time. Null for an empty or malformed value.
 */
export function endOfDay(day: string): string | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day)
  if (!match) return null
  const end = new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]), 23, 59, 59, 999)
  return Number.isNaN(end.getTime()) ? null : end.toISOString()
}

/**
 * The address on the origin this browser reached the app at, with the server's path and fragment. The server builds it
 * from the request it saw, which behind a proxy that rewrites the host would be an address only the proxy can reach. The
 * fragment is the link's token: it must survive.
 */
export function linkHere(url: string, origin: string = window.location.origin): string {
  try {
    const given = new URL(url)
    return new URL(given.pathname + given.hash, origin).href
  } catch {
    return url
  }
}
