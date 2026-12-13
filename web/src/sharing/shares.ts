/** The role a share gives. Never owner: a share is for editing or reading one page and what is below it. */
export type ShareRole = 'editor' | 'viewer'

/** How many people one page can be shared with (the server's cap). */
export const MAX_SHARES_PER_PAGE = 100

/**
 * A share as the people who may share see it (`GET /api/pages/{id}/shares`). `inherited`: it is on a page above this one,
 * and is changed there. `counts`: its creator is still a member with at least the role it gives; when not, it gives
 * nothing for now, and sharing again with the same person makes it count.
 */
export interface PageShare {
  id: string
  pageId: string
  inherited: boolean
  userId: string
  displayName: string
  email: string
  role: ShareRole
  sharedBy: string
  createdAt: string
  counts: boolean
}
