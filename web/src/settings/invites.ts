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
}

/** A new invite: its link is in this answer only. */
export interface CreatedInvite {
  id: string
  url: string
  expiresAt: string
}
