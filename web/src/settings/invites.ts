/** How many open invites a workspace can have: the server's `InviteEndpoints.MaxOpen`, for its message. */
export const MAX_OPEN_INVITES = 50

export type InviteRole = 'editor' | 'viewer'

/** An invite that can still be taken, as the owner sees it in the settings: never its link. */
export interface OpenInvite {
  id: string
  email: string
  role: InviteRole
  createdAt: string
  expiresAt: string
  invitedBy: string
  /** Its link works now: whoever made it still has the role in the workspace that it needs, and is not blocked (run 2.9c). */
  counts: boolean
}

/** A new invite: its link is in this answer only. */
export interface CreatedInvite {
  id: string
  link: string
  expiresAt: string
}
