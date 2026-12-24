using Inkpact.Data.Entities;

namespace Inkpact.Api.Admin;

/// <summary>The kinds the security log is filtered by (run 2.9). Every type of event has one; a test holds that.</summary>
public static class AuditKinds
{
    public const string SigningIn = "signing_in";
    public const string Accounts = "accounts";
    public const string Sharing = "sharing";
    public const string Workspaces = "workspaces";

    private static readonly IReadOnlyDictionary<string, string[]> Types = new Dictionary<string, string[]>
    {
        [SigningIn] =
        [
            AuditEventTypes.LoginSucceeded, AuditEventTypes.LoginFailed, AuditEventTypes.LoginLocked, AuditEventTypes.LoginBlocked,
            AuditEventTypes.LoginOidc, AuditEventTypes.LoginOidcRefused, AuditEventTypes.Logout, AuditEventTypes.LogoutEverywhere,
            AuditEventTypes.SessionRevoked, AuditEventTypes.SessionsRevoked, AuditEventTypes.AccountSignedOut,
        ],
        [Accounts] =
        [
            AuditEventTypes.SetupCompleted, AuditEventTypes.AccountCreated, AuditEventTypes.PasswordReset, AuditEventTypes.PasswordResetAsked,
            AuditEventTypes.PasswordResetSent, AuditEventTypes.PasswordResetCompleted, AuditEventTypes.PasswordChanged, AuditEventTypes.PasswordChangeFailed,
            AuditEventTypes.EmailChangeAsked, AuditEventTypes.EmailChangeFailed, AuditEventTypes.EmailChanged,
            AuditEventTypes.OidcLinked, AuditEventTypes.OidcUnlinked, AuditEventTypes.OidcLinkFailed,
            AuditEventTypes.AccountBlocked, AuditEventTypes.AccountUnblocked, AuditEventTypes.AccountDeleted, AuditEventTypes.AccountDeleteFailed,
        ],
        [Sharing] =
        [
            AuditEventTypes.ShareCreated, AuditEventTypes.ShareChanged, AuditEventTypes.ShareRevoked, AuditEventTypes.ShareLeft,
            AuditEventTypes.LinkCreated, AuditEventTypes.LinkRevoked, AuditEventTypes.LinkOpened, AuditEventTypes.LinkPasswordFailed,
        ],
        [Workspaces] =
        [
            AuditEventTypes.WorkspaceCreated, AuditEventTypes.WorkspaceDeleted, AuditEventTypes.WorkspaceOwnerChanged, AuditEventTypes.WorkspaceExported, AuditEventTypes.InviteCreated, AuditEventTypes.InviteRevoked,
            AuditEventTypes.InviteAccepted, AuditEventTypes.MemberRoleChanged, AuditEventTypes.MemberRemoved, AuditEventTypes.MemberLeft,
            AuditEventTypes.UpdateRefused, AuditEventTypes.PagesDeleted,
        ],
    };

    /// <summary>The types of this kind, or null when there is no such kind.</summary>
    public static string[]? TypesOf(string kind) => Types.GetValueOrDefault(kind);
}
