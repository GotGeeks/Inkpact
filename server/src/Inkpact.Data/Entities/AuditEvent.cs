namespace Inkpact.Data.Entities;

/// <summary>One security-relevant thing that happened. Written when it happens, never changed afterwards.</summary>
public class AuditEvent
{
    public long Id { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>One of <see cref="AuditEventTypes"/>.</summary>
    public string Type { get; set; } = "";

    /// <summary>Who it was about. Cleared when the user is deleted; the row stays.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The address that was typed, for logins that did not succeed.</summary>
    public string? Email { get; set; }

    public string? Ip { get; set; }

    public string? UserAgent { get; set; }

    /// <summary>The workspace it concerned, for events about one (an export). Kept when the workspace is deleted, without the link.</summary>
    public Guid? WorkspaceId { get; set; }

    /// <summary>The page it concerned, for events about one (a share). Cleared when the page is deleted for good; the row stays.</summary>
    public Guid? PageId { get; set; }
}

public static class AuditEventTypes
{
    public const string SetupCompleted = "setup_completed";
    public const string LoginSucceeded = "login_succeeded";
    public const string LoginFailed = "login_failed";
    public const string LoginLocked = "login_locked";
    public const string Logout = "logout";
    public const string LogoutEverywhere = "logout_everywhere";

    /// <summary>A new password was set from the command line (<c>reset-password</c>). No address: it came from the console.</summary>
    public const string PasswordReset = "password_reset";

    /// <summary>Someone asked on the login page for a new password for this account, and the mail with the link was made (run 2.10).</summary>
    public const string PasswordResetAsked = "password_reset_asked";

    /// <summary>The administrator had the mail with the link sent to someone (run 2.10). The row names that person.</summary>
    public const string PasswordResetSent = "password_reset_sent";

    /// <summary>A person chose a new password with the link from the mail; every device was signed out (run 2.10).</summary>
    public const string PasswordResetCompleted = "password_reset_completed";

    /// <summary>A person asked for another address for their account (run 2.10). The row has the new one.</summary>
    public const string EmailChangeAsked = "email_change_asked";

    /// <summary>A wrong password when asking for another address (run 2.10). It counts toward the login lockout too.</summary>
    public const string EmailChangeFailed = "email_change_failed";

    /// <summary>A person's address was changed, with the link that was mailed to the new one (run 2.10). The row has the old one.</summary>
    public const string EmailChanged = "email_changed";

    /// <summary>A person signed one of their other devices out, from the settings screen (run B.9).</summary>
    public const string SessionRevoked = "session_revoked";

    /// <summary>A person signed out every device but the one they used, from the settings screen (run B.9).</summary>
    public const string SessionsRevoked = "sessions_revoked";

    /// <summary>A person changed their own password, from the settings screen; every other device was signed out (run B.9).</summary>
    public const string PasswordChanged = "password_changed";

    /// <summary>A password change with a wrong current password (run B.9). It counts toward the login lockout too.</summary>
    public const string PasswordChangeFailed = "password_change_failed";

    /// <summary>A login through the identity provider (run 2.8).</summary>
    public const string LoginOidc = "login_oidc";

    /// <summary>
    /// A login through the identity provider that signed nobody in (run 2.8): no account has it, or the provider's answer was
    /// refused. No user, and nothing of what the provider said.
    /// </summary>
    public const string LoginOidcRefused = "login_oidc_refused";

    /// <summary>A person linked their login at the identity provider to their account (run 2.8).</summary>
    public const string OidcLinked = "oidc_linked";

    /// <summary>A person took that link away (run 2.8).</summary>
    public const string OidcUnlinked = "oidc_unlinked";

    /// <summary>A wrong current password when linking or unlinking (run 2.8). It counts toward the login lockout too.</summary>
    public const string OidcLinkFailed = "oidc_link_failed";

    /// <summary>Someone took the export of a workspace: all of its pages and files.</summary>
    public const string WorkspaceExported = "workspace_exported";

    /// <summary>A person made a workspace, which they own (run 2.1).</summary>
    public const string WorkspaceCreated = "workspace_created";

    /// <summary>
    /// A workspace's owner deleted it for good (run 2.9c). The row names them, and nothing about the workspace: the earlier rows
    /// about it lose it at that moment too.
    /// </summary>
    public const string WorkspaceDeleted = "workspace_deleted";

    /// <summary>A workspace's owner made another member its owner (run 2.9c). The row names the new owner.</summary>
    public const string WorkspaceOwnerChanged = "workspace_owner_changed";

    /// <summary>A workspace's owner made an invite link for an address (run 2.1). The row holds the address.</summary>
    public const string InviteCreated = "invite_created";

    /// <summary>A workspace's owner revoked an open invite (run 2.1).</summary>
    public const string InviteRevoked = "invite_revoked";

    /// <summary>Someone took an invite and is in its workspace now (run 2.1).</summary>
    public const string InviteAccepted = "invite_accepted";

    /// <summary>An account was made through an invite (run 2.1). The row holds the address, as setup's does.</summary>
    public const string AccountCreated = "account_created";

    /// <summary>
    /// An account was deleted for good (run 2.9c), with its address: nothing else says afterwards which one it was. The row names the
    /// administrator when they did it, and nobody when it was the person.
    /// </summary>
    public const string AccountDeleted = "account_deleted";

    /// <summary>A wrong password when deleting one's own account (run 2.9c). It counts toward the login lockout too.</summary>
    public const string AccountDeleteFailed = "account_delete_failed";

    /// <summary>A member's role changed by the workspace's owner (run 2.1). The row names the member.</summary>
    public const string MemberRoleChanged = "member_role_changed";

    /// <summary>A member removed by the workspace's owner (run 2.1). The row names the member.</summary>
    public const string MemberRemoved = "member_removed";

    /// <summary>A member left the workspace themselves (run 2.1).</summary>
    public const string MemberLeft = "member_left";

    /// <summary>
    /// A member shared a page with someone (run 2.2). The row names who shared it, holds the address it was shared with (as an
    /// invite's row does), the workspace and the page.
    /// </summary>
    public const string ShareCreated = "share_created";

    /// <summary>A member gave an existing share another role (run 2.2). As <see cref="ShareCreated"/>.</summary>
    public const string ShareChanged = "share_changed";

    /// <summary>A member took a share away (run 2.2). As <see cref="ShareCreated"/>.</summary>
    public const string ShareRevoked = "share_revoked";

    /// <summary>Someone removed a share that was given to them (run 2.2). The row names them, the workspace and the page.</summary>
    public const string ShareLeft = "share_left";

    /// <summary>
    /// Compaction found an update that is not a Yjs update and set it aside (run 2.2b). The row names who sent it (the session's user),
    /// the workspace and the page; the update's number and size are in the server's log and its bytes in the archive.
    /// </summary>
    public const string UpdateRefused = "update_refused";

    /// <summary>
    /// The workspace's owner deleted pages in the trash for good (run 2.9b). The row names them and the workspace, and nothing about
    /// the pages. The daily job that empties the trash writes none: nobody did that.
    /// </summary>
    public const string PagesDeleted = "pages_deleted";

    /// <summary>A member made a share link for a page (run 2.4). The row names who made it, the workspace and the page; never the token.</summary>
    public const string LinkCreated = "link_created";

    /// <summary>A member revoked a share link (run 2.4). As <see cref="LinkCreated"/>.</summary>
    public const string LinkRevoked = "link_revoked";

    /// <summary>Someone opened a share link, with its password where it has one (run 2.4). No user; the workspace and the page.</summary>
    public const string LinkOpened = "link_opened";

    /// <summary>A wrong password for a share link (run 2.4). No user, and never the password.</summary>
    public const string LinkPasswordFailed = "link_password_failed";

    /// <summary>The administrator blocked an account (run 2.9). The row names the person who was blocked, as the next two do.</summary>
    public const string AccountBlocked = "account_blocked";

    /// <summary>The administrator let a blocked account in again (run 2.9).</summary>
    public const string AccountUnblocked = "account_unblocked";

    /// <summary>The administrator signed someone out on every device (run 2.9).</summary>
    public const string AccountSignedOut = "account_signed_out";

    /// <summary>A blocked person tried to sign in, with the right password or their login at the identity provider (run 2.9).</summary>
    public const string LoginBlocked = "login_blocked";
}
