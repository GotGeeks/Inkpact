export type MemberRole = 'owner' | 'editor' | 'viewer'

/** A member of a workspace, as every member sees the list (run 2.1). */
export interface Member {
  userId: string
  displayName: string
  email: string
  role: MemberRole
  joinedAt: string
  /** The person looking at the list. */
  you: boolean
}
