import { useI18n } from 'vue-i18n'
import type { AuditLine } from './types'
import { useNames } from './useNames'

/** The kinds the server filters the security log by. */
export const auditKinds = ['signing_in', 'accounts', 'sharing', 'workspaces'] as const
export type AuditKind = (typeof auditKinds)[number]

/**
 * A line of the security log as a sentence. The keys are written out, so that the unused-keys lint rule can see them. For
 * what happens to a member or an account, the person is who it is about; for an invite, a share or a link, who did it.
 */
export function useEventText() {
  const { t } = useI18n()
  const { workspaceName, pageName } = useNames()

  return function eventText(event: AuditLine): string {
    const known = event.person?.displayName
    // At the start of a sentence, and inside one.
    const name = known ?? t('admin.log.someone')
    const inside = known ?? t('admin.log.someoneInside')
    // A login that did not succeed may only have the address, as it was typed.
    const who = known ?? event.email ?? t('admin.log.unknownAddress')
    const email = event.email ?? t('admin.log.someoneInside')
    const workspace = workspaceName(event.workspace)
    const page = pageName(event.page, event.workspace)

    switch (event.type) {
      case 'login_succeeded':
        return t('admin.log.events.login_succeeded', { name })
      case 'login_failed':
        return t('admin.log.events.login_failed', { who })
      case 'login_locked':
        return t('admin.log.events.login_locked', { who })
      case 'login_blocked':
        return t('admin.log.events.login_blocked', { name })
      case 'login_oidc':
        return t('admin.log.events.login_oidc', { name })
      case 'login_oidc_refused':
        return t('admin.log.events.login_oidc_refused')
      case 'logout':
        return t('admin.log.events.logout', { name })
      case 'logout_everywhere':
        return t('admin.log.events.logout_everywhere', { name })
      case 'session_revoked':
        return t('admin.log.events.session_revoked', { name })
      case 'sessions_revoked':
        return t('admin.log.events.sessions_revoked', { name })
      case 'account_signed_out':
        return t('admin.log.events.account_signed_out', { name })
      case 'setup_completed':
        return t('admin.log.events.setup_completed', { name })
      case 'account_created':
        return t('admin.log.events.account_created', { name })
      case 'password_reset':
        return t('admin.log.events.password_reset', { name: inside })
      case 'password_reset_asked':
        return t('admin.log.events.password_reset_asked', { name })
      case 'password_reset_sent':
        return t('admin.log.events.password_reset_sent', { name: inside })
      case 'password_reset_completed':
        return t('admin.log.events.password_reset_completed', { name })
      case 'password_changed':
        return t('admin.log.events.password_changed', { name })
      case 'password_change_failed':
        return t('admin.log.events.password_change_failed', { name })
      case 'email_change_asked':
        return t('admin.log.events.email_change_asked', { name, email })
      case 'email_change_failed':
        return t('admin.log.events.email_change_failed', { name })
      case 'email_changed':
        return t('admin.log.events.email_changed', { name, email })
      case 'oidc_linked':
        return t('admin.log.events.oidc_linked', { name })
      case 'oidc_unlinked':
        return t('admin.log.events.oidc_unlinked', { name })
      case 'oidc_link_failed':
        return t('admin.log.events.oidc_link_failed', { name })
      case 'account_blocked':
        return t('admin.log.events.account_blocked', { name })
      case 'account_unblocked':
        return t('admin.log.events.account_unblocked', { name })
      case 'account_deleted':
        // By the administrator, or else by the person: their line names nobody any more.
        return known
          ? t('admin.log.events.account_deleted', { name, email })
          : t('admin.log.events.account_deleted_self', { email })
      case 'account_delete_failed':
        return t('admin.log.events.account_delete_failed', { name })
      case 'share_created':
        return t('admin.log.events.share_created', { name, page, email })
      case 'share_changed':
        return t('admin.log.events.share_changed', { name, page, email })
      case 'share_revoked':
        return t('admin.log.events.share_revoked', { name, page, email })
      case 'share_left':
        return t('admin.log.events.share_left', { name, page })
      case 'link_created':
        return t('admin.log.events.link_created', { name, page })
      case 'link_revoked':
        return t('admin.log.events.link_revoked', { name, page })
      case 'link_opened':
        return t('admin.log.events.link_opened', { page })
      case 'link_password_failed':
        return t('admin.log.events.link_password_failed', { page })
      case 'workspace_created':
        return t('admin.log.events.workspace_created', { name })
      case 'workspace_deleted':
        return t('admin.log.events.workspace_deleted', { name })
      case 'workspace_owner_changed':
        return t('admin.log.events.workspace_owner_changed', { name, workspace })
      case 'workspace_exported':
        return t('admin.log.events.workspace_exported', { name, workspace })
      case 'invite_created':
        return t('admin.log.events.invite_created', { name, workspace, email })
      case 'invite_revoked':
        return t('admin.log.events.invite_revoked', { name, workspace })
      case 'invite_accepted':
        return t('admin.log.events.invite_accepted', { name, workspace })
      case 'member_role_changed':
        return t('admin.log.events.member_role_changed', { name: inside, workspace })
      case 'member_removed':
        return t('admin.log.events.member_removed', { name, workspace })
      case 'member_left':
        return t('admin.log.events.member_left', { name, workspace })
      case 'update_refused':
        return t('admin.log.events.update_refused', { name: inside, page })
      case 'pages_deleted':
        return t('admin.log.events.pages_deleted', { name, workspace })
      default:
        // A newer server than this page: the code says more than nothing.
        return event.type
    }
  }
}
