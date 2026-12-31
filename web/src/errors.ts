import { useI18n } from 'vue-i18n'
import { MAX_OPEN_INVITES } from './settings/invites'
import { MAX_LINK_PASSWORD, MAX_LINKS_PER_PAGE, MIN_LINK_PASSWORD } from './sharing/links'
import { MAX_SHARES_PER_PAGE } from './sharing/shares'
import { MAX_OWNED_WORKSPACES } from './stores/tree'

/** "in 45 seconds", "in 15 minutes": the wait, in the language of the page. */
export function formatWait(seconds: number, locale: string): string {
  const formatter = new Intl.RelativeTimeFormat(locale, { numeric: 'always' })
  return seconds < 60
    ? formatter.format(Math.max(1, Math.ceil(seconds)), 'second')
    : formatter.format(Math.ceil(seconds / 60), 'minute')
}

/**
 * Turns an error code from the server into a message in the current language. The keys are written out so
 * the lint rule that finds unused translations can see them; anything unknown gets the generic message.
 */
export function useErrorMessage() {
  const { t, locale } = useI18n()

  return function message(code: string, retryAfterSeconds?: number): string {
    const when = formatWait(retryAfterSeconds ?? 60, locale.value)
    switch (code) {
      case 'invalid_credentials':
        return t('errors.invalid_credentials')
      case 'login_locked':
        return t('errors.login_locked', { when })
      case 'too_many_requests':
        return t('errors.too_many_requests', { when })
      case 'setup_code_invalid':
        return t('errors.setup_code_invalid')
      case 'setup_not_available':
        return t('errors.setup_not_available')
      case 'email_invalid':
        return t('errors.email_invalid')
      case 'display_name_invalid':
        return t('errors.display_name_invalid')
      case 'workspace_name_invalid':
        return t('errors.workspace_name_invalid')
      case 'too_many_workspaces':
        return t('errors.too_many_workspaces', {
          max: new Intl.NumberFormat(locale.value).format(MAX_OWNED_WORKSPACES),
        })
      case 'invite_not_found':
        return t('errors.invite_not_found')
      case 'invite_not_open':
        return t('errors.invite_not_open')
      case 'invite_other_account':
        return t('errors.invite_other_account')
      case 'invite_needs_admin':
        return t('errors.invite_needs_admin')
      case 'invite_self':
        return t('errors.invite_self')
      case 'invite_role_invalid':
        return t('errors.invite_role_invalid')
      case 'already_member':
        return t('errors.already_member')
      case 'member_not_found':
        return t('errors.member_not_found')
      case 'member_role_invalid':
        return t('errors.member_role_invalid')
      case 'owner_role_fixed':
        return t('errors.owner_role_fixed')
      case 'owner_cannot_leave':
        return t('errors.owner_cannot_leave')
      case 'workspace_name_wrong':
        return t('errors.workspace_name_wrong')
      case 'last_workspace':
        return t('errors.last_workspace')
      case 'already_owner':
        return t('errors.already_owner')
      case 'member_blocked':
        return t('errors.member_blocked')
      case 'too_many_invites':
        return t('errors.too_many_invites', {
          max: new Intl.NumberFormat(locale.value).format(MAX_OPEN_INVITES),
        })
      case 'guest_edits_lost':
        return t('errors.guest_edits_lost')
      case 'share_no_account':
        return t('errors.share_no_account')
      case 'share_self':
        return t('errors.share_self')
      case 'share_role_invalid':
        return t('errors.share_role_invalid')
      case 'share_not_found':
        return t('errors.share_not_found')
      case 'too_many_shares':
        return t('errors.too_many_shares', {
          max: new Intl.NumberFormat(locale.value).format(MAX_SHARES_PER_PAGE),
        })
      case 'link_role_invalid':
        return t('errors.link_role_invalid')
      case 'link_expiry_invalid':
        return t('errors.link_expiry_invalid')
      case 'link_password_too_short':
        return t('errors.link_password_too_short', {
          min: new Intl.NumberFormat(locale.value).format(MIN_LINK_PASSWORD),
        })
      case 'link_password_too_long':
        return t('errors.link_password_too_long', {
          max: new Intl.NumberFormat(locale.value).format(MAX_LINK_PASSWORD),
        })
      case 'too_many_links':
        return t('errors.too_many_links', {
          max: new Intl.NumberFormat(locale.value).format(MAX_LINKS_PER_PAGE),
        })
      case 'password_too_short':
        return t('errors.password_too_short')
      case 'password_too_long':
        return t('errors.password_too_long')
      case 'password_same_as_email':
        return t('errors.password_same_as_email')
      case 'not_authenticated':
        return t('errors.not_authenticated')
      case 'session_not_found':
        return t('errors.session_not_found')
      case 'session_is_current':
        return t('errors.session_is_current')
      case 'current_password_invalid':
        return t('errors.current_password_invalid')
      case 'password_unchanged':
        return t('errors.password_unchanged')
      case 'oidc_unavailable':
        return t('errors.oidc_unavailable')
      case 'oidc_cancelled':
        return t('errors.oidc_cancelled')
      case 'oidc_expired':
        return t('errors.oidc_expired')
      case 'oidc_failed':
        return t('errors.oidc_failed')
      case 'oidc_not_linked':
        return t('errors.oidc_not_linked')
      case 'oidc_in_use':
        return t('errors.oidc_in_use')
      case 'oidc_already_linked':
        return t('errors.oidc_already_linked')
      case 'oidc_session_changed':
        return t('errors.oidc_session_changed')
      case 'oidc_only_way_in':
        return t('errors.oidc_only_way_in')
      case 'password_login_off':
        return t('errors.password_login_off')
      case 'password_not_set':
        return t('errors.password_not_set')
      case 'forbidden':
        return t('errors.forbidden')
      case 'not_found':
        return t('errors.not_found')
      case 'history_open_failed':
        return t('errors.history_open_failed')
      case 'discard_failed':
        return t('errors.discard_failed')
      case 'export_unavailable':
        return t('errors.export_unavailable')
      case 'export_busy':
        return t('errors.export_busy')
      case 'icon_invalid':
        return t('errors.icon_invalid')
      case 'page_is_folder':
        return t('errors.page_is_folder')
      case 'kind_invalid':
        return t('errors.kind_invalid')
      case 'title_invalid':
        return t('errors.title_invalid')
      case 'parent_invalid':
        return t('errors.parent_invalid')
      case 'parent_not_folder':
        return t('errors.parent_not_folder')
      case 'parent_in_trash':
        return t('errors.parent_in_trash')
      case 'position_invalid':
        return t('errors.position_invalid')
      case 'move_cycle':
        return t('errors.move_cycle')
      case 'page_in_trash':
        return t('errors.page_in_trash')
      case 'page_not_in_trash':
        return t('errors.page_not_in_trash')
      case 'todo_invalid':
        return t('errors.todo_invalid')
      case 'todo_due_invalid':
        return t('errors.todo_due_invalid')
      case 'page_not_todo':
        return t('errors.page_not_todo')
      case 'reminder_no_due':
        return t('errors.reminder_no_due')
      case 'tag_name_empty':
        return t('errors.tag_name_empty')
      case 'tag_name_too_long':
        return t('errors.tag_name_too_long')
      case 'too_many_favorites':
        return t('errors.too_many_favorites')
      case 'too_many_tags':
        return t('errors.too_many_tags')
      case 'tag_name_taken':
        return t('errors.tag_name_taken')
      case 'tag_name_taken_in_trash':
        return t('errors.tag_name_taken_in_trash')
      case 'restore_the_parent':
        return t('errors.restore_the_parent')
      case 'too_many_pages':
        return t('errors.too_many_pages')
      case 'attachment_too_large':
        return t('errors.attachment_too_large')
      case 'quota_reached':
        return t('errors.quota_reached')
      // Not from the server: the same, for whoever can make room themselves.
      case 'quota_reached_own':
        return t('errors.quota_reached_own')
      // Not from the server either: it leaves these files out of its answer to a paste.
      case 'paste_no_room':
        return t('errors.paste_no_room')
      case 'quota_invalid':
        return t('errors.quota_invalid')
      case 'attachment_empty':
        return t('errors.attachment_empty')
      case 'attachment_not_added':
        return t('errors.attachment_not_added')
      case 'offline_upload':
        return t('errors.offline_upload')
      case 'session_changed':
        return t('errors.session_changed')
      case 'offline_storage_pending':
        return t('errors.offline_storage_pending')
      case 'import_empty':
        return t('errors.import_empty')
      case 'import_invalid':
        return t('errors.import_invalid')
      case 'import_too_large':
        return t('errors.import_too_large')
      case 'export_in_progress':
        return t('errors.export_in_progress')
      case 'unsent_edits':
        return t('errors.unsent_edits')
      case 'import_in_progress':
        return t('errors.import_in_progress')
      case 'import_copy_title_invalid':
        return t('errors.import_copy_title_invalid')
      case 'import_too_many_items':
        return t('errors.import_too_many_items')
      case 'sidecar_unavailable':
        return t('errors.sidecar_unavailable')
      case 'import_failed':
        return t('errors.import_failed')
      case 'import_no_room':
        return t('errors.import_no_room')
      case 'interrupted':
        return t('errors.interrupted')
      case 'workspace_missing':
        return t('errors.workspace_missing')
      case 'import_access_ended':
        return t('errors.import_access_ended')
      case 'csrf_invalid':
        return t('errors.csrf_invalid')
      case 'network_error':
        return t('errors.network_error')
      case 'server_error':
        return t('errors.server_error')
      case 'push_endpoint_not_allowed':
        return t('errors.push_endpoint_not_allowed')
      case 'push_subscription_invalid':
        return t('errors.push_subscription_invalid')
      case 'push_subscription_not_found':
        return t('errors.push_subscription_not_found')
      case 'push_failed':
        return t('errors.push_failed')
      case 'account_blocked':
        return t('errors.account_blocked')
      case 'account_not_found':
        return t('errors.account_not_found')
      case 'account_is_admin':
        return t('errors.account_is_admin')
      case 'account_is_yours':
        return t('errors.account_is_yours')
      case 'mail_off':
        return t('errors.mail_off')
      case 'mail_busy':
        return t('errors.mail_busy')
      case 'password_reset_not_found':
        return t('errors.password_reset_not_found')
      case 'account_is_blocked':
        return t('errors.account_is_blocked')
      case 'email_unchanged':
        return t('errors.email_unchanged')
      case 'email_taken':
        return t('errors.email_taken')
      case 'email_change_limit':
        return t('errors.email_change_limit')
      case 'time_zone_unknown':
        return t('errors.time_zone_unknown')
      case 'backup_running':
        return t('errors.backup_running')
      default:
        return t('errors.unknown')
    }
  }
}
