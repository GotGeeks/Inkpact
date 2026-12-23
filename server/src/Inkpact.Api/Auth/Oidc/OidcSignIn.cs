using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Auth.Oidc;

/// <summary>
/// Who a checked answer of the provider is here (run 2.8, decision 4). A person is the issuer and the subject together, and
/// nothing else: an email address or a name in the token is never looked at, as whoever can choose theirs at the provider
/// could otherwise take over an account.
/// </summary>
public sealed class OidcSignIn(InkpactDbContext db, TimeProvider time, ILogger<OidcSignIn> logger)
{
    /// <summary>Does what the flow was started for, and answers which of our pages comes next.</summary>
    public Task<string> CompleteAsync(HttpContext http, OidcFlow? flow, string issuer, string subject, CancellationToken cancellationToken) =>
        flow switch
        {
            { Kind: OidcFlowKind.Login } => LoginAsync(http, flow, issuer, subject, cancellationToken),
            { Kind: OidcFlowKind.Link, UserId: { } userId } => LinkAsync(http, flow, userId, issuer, subject, cancellationToken),
            { Kind: OidcFlowKind.Invite, Invite: { } invite } => JoinAsync(http, flow, invite, issuer, subject, cancellationToken),
            _ => throw new InvalidOperationException("The flow has no purpose this server knows."),
        };

    private async Task<string> LoginAsync(HttpContext http, OidcFlow flow, string issuer, string subject, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var linked = db.Users.Where(u => u.OidcIssuer == issuer && u.OidcSubject == subject);
        // Changes nothing, but locks the row until the session is stored, as a login with a password does: an unlink at this
        // moment either comes first, and nobody is found, or waits for this commit. The same goes for blocking the account.
        if (await linked.ExecuteUpdateAsync(set => set.SetProperty(u => u.DisplayName, u => u.DisplayName), cancellationToken) == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.LoginOidcRefused, userId: null, email: null));
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("A login through the identity provider belongs to no account here");
            return OidcFlow.PageFor(flow, OidcCodes.NotLinked);
        }

        var user = await linked.AsNoTracking().SingleAsync(cancellationToken);
        if (user.BlockedAt is not null)
        {
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.LoginBlocked, user.Id, email: null));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OidcFlow.PageFor(flow, OidcCodes.AccountBlocked);
        }

        db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.LoginOidc, user.Id, email: null));
        await db.SaveChangesAsync(cancellationToken);
        await AuthEndpoints.SignInAndCommitAsync(http, user, transaction);
        return OidcFlow.LoginPage(flow.Redirect);
    }

    private async Task<string> LinkAsync(HttpContext http, OidcFlow flow, Guid userId, string issuer, string subject, CancellationToken cancellationToken)
    {
        // The callback is answered before the app looks at who is signed in, so that is asked here. Only whoever typed their
        // password to start this may get the link: not someone who signed in on this browser since.
        var session = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (session.Principal?.UserId() != userId)
        {
            return OidcFlow.PageFor(flow, OidcCodes.SessionChanged);
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var current = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.OidcIssuer, u.OidcSubject })
                .SingleOrDefaultAsync(cancellationToken);
            if (current is null)
            {
                return OidcFlow.PageFor(flow, OidcCodes.SessionChanged);
            }

            if (current.OidcIssuer == issuer)
            {
                return OidcFlow.PageFor(flow, current.OidcSubject == subject ? OidcCodes.Linked : OidcCodes.AlreadyLinked);
            }

            // No link yet, or one of a provider that is not configured any more, which this replaces. Only over what was just
            // read: of two links at once, the second changes nothing.
            var changed = await db.Users
                .Where(u => u.Id == userId && u.OidcIssuer == current.OidcIssuer && u.OidcSubject == current.OidcSubject)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.OidcIssuer, issuer).SetProperty(u => u.OidcSubject, subject), cancellationToken);
            if (changed == 0)
            {
                return OidcFlow.PageFor(flow, OidcCodes.AlreadyLinked);
            }

            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.OidcLinked, userId, email: null));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OidcFlow.PageFor(flow, OidcCodes.Linked);
        }
        catch (Exception exception) when (AuthEndpoints.IsSerializationOrUniqueViolation(exception))
        {
            // The unique index on the issuer and the subject: another account has this login.
            return OidcFlow.PageFor(flow, OidcCodes.InUse);
        }
    }

    /// <summary>
    /// Someone new: an account from the invite, with this login instead of a password. The invite says which address it gets; the
    /// provider is not asked for one, and a different one there changes nothing.
    /// </summary>
    private async Task<string> JoinAsync(HttpContext http, OidcFlow flow, OidcInvite invite, string issuer, string subject, CancellationToken cancellationToken)
    {
        // First, so that the person hears this and not that their invite does not work: they have an account to sign in with.
        if (await HasAccountAsync(issuer, subject, cancellationToken))
        {
            return OidcFlow.PageFor(flow, OidcCodes.InUse);
        }

        var account = new InviteAccount(invite.DisplayName, invite.WorkspaceName, OidcIssuer: issuer, OidcSubject: subject);
        if (await InviteEndpoints.CreateAccountAsync(http, db, time, InviteEndpoints.HashOf(invite.Token)!, account, cancellationToken) is not { } joined)
        {
            // Or the login got an account at this very moment, from another invite.
            return OidcFlow.PageFor(flow, await HasAccountAsync(issuer, subject, cancellationToken) ? OidcCodes.InUse : OidcCodes.InviteNotOpen);
        }

        await AuthEndpoints.SignIn(http, joined.User);
        return OidcFlow.JoinedPage(invite, joined.WorkspaceId);
    }

    private Task<bool> HasAccountAsync(string issuer, string subject, CancellationToken cancellationToken) =>
        db.Users.AnyAsync(u => u.OidcIssuer == issuer && u.OidcSubject == subject, cancellationToken);
}
