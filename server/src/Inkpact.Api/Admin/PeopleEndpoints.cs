using Inkpact.Api.Account;
using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Admin;

/// <summary>
/// An account as the administrator sees it. <c>LastSeenAt</c>: when one of the devices that are signed in was last used, or
/// else the last login that is still in the security log. <c>Devices</c>: how many are signed in. <c>Workspaces</c>: how many
/// they own; which ones is theirs to know. <c>QuotaBytes</c>: their own limit on files (run 2.9c), 0 for none and null for everyone's.
/// </summary>
public sealed record AccountSummary(
    Guid Id, string DisplayName, string Email, bool IsAdmin, DateTimeOffset CreatedAt, DateTimeOffset? LastSeenAt,
    bool HasPassword, bool Linked, int Devices, int Workspaces, DateTimeOffset? BlockedAt, long? QuotaBytes);

/// <param name="People">Everyone.</param>
/// <param name="QuotaPerPerson">The limit on files for whoever has none of their own, in bytes; 0 for none.</param>
public sealed record AccountList(IReadOnlyList<AccountSummary> People, long QuotaPerPerson);

/// <summary>Someone's own limit on files, in bytes: 0 is none, and null (or nothing) is everyone's.</summary>
public sealed record QuotaChange(long? Bytes);

/// <summary>The language the administrator uses, for the mail: nothing says yet which one the person does.</summary>
public sealed record PasswordResetMail(string? Language);

/// <summary>
/// The accounts on this server, for the administrator (run 2.9): who there is, signing someone out everywhere, blocking, and
/// deleting an account (run 2.9c). Nothing here reads what a person wrote.
/// </summary>
public static class PeopleEndpoints
{
    /// <summary>What counts as having been here, for someone who is signed in nowhere.</summary>
    private static readonly string[] SignIns =
        [AuditEventTypes.LoginSucceeded, AuditEventTypes.LoginOidc, AuditEventTypes.AccountCreated, AuditEventTypes.SetupCompleted];

    public static IEndpointRouteBuilder MapPeopleEndpoints(this IEndpointRouteBuilder app)
    {
        var people = app.MapGroup("/api/admin/people").RequireAuthorization(Policies.Admin);
        people.MapGet("/", List);
        people.MapPost("/{userId}/sign-out", SignOut);
        people.MapPost("/{userId}/block", Block);
        people.MapPost("/{userId}/unblock", Unblock);
        people.MapPost("/{userId}/password-reset", SendPasswordReset);
        people.MapPut("/{userId}/quota", SetQuota);
        people.MapGet("/{userId}/deletion", PreviewDeletion);
        people.MapDelete("/{userId}", Delete);
        return app;
    }

    /// <summary>All of them: only the administrator brings in someone new, so there are never many.</summary>
    private static async Task<IResult> List(InkpactDbContext db, StorageOptions storage, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var people = await db.Users.AsNoTracking()
            .OrderByDescending(u => u.IsAdmin)
            .ThenBy(u => u.DisplayName)
            .ThenBy(u => u.Id)
            .Select(u => new AccountSummary(
                u.Id,
                u.DisplayName,
                u.Email,
                u.IsAdmin,
                u.CreatedAt,
                db.Sessions.Where(s => s.UserId == u.Id && s.ExpiresAt > now).Max(s => (DateTimeOffset?)s.LastSeenAt)
                    ?? db.AuditEvents.Where(a => a.UserId == u.Id && SignIns.Contains(a.Type)).Max(a => (DateTimeOffset?)a.OccurredAt),
                u.PasswordHash != null,
                u.OidcIssuer != null,
                db.Sessions.Count(s => s.UserId == u.Id && s.ExpiresAt > now),
                db.Workspaces.Count(w => w.OwnerId == u.Id),
                u.BlockedAt,
                u.QuotaBytes))
            .ToListAsync(cancellationToken);
        return Results.Ok(new AccountList(people, storage.QuotaPerPerson));
    }

    /// <summary>
    /// Signs someone out on every device; they can sign in again. Not oneself: that is under Settings, where the device in use
    /// stays signed in.
    /// </summary>
    private static async Task<IResult> SignOut(
        string userId, HttpContext http, InkpactDbContext db, PostgresTicketStore store, IAuditLog audit, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(userId, out var id) || !await db.Users.AnyAsync(u => u.Id == id, cancellationToken))
        {
            return NotFound();
        }

        if (id == http.UserId())
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "account_is_yours");
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // Held, as it may be being deleted at this moment.
            if ((await AccountDeletion.HoldAsync(db, [id], cancellationToken)).Count == 0)
            {
                return NotFound();
            }

            await audit.WriteAsync(http, AuditEventTypes.AccountSignedOut, id, cancellationToken: cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await store.RemoveAllForUserAsync(id);
        return Results.NoContent();
    }

    /// <summary>
    /// Keeps someone out until they are unblocked. The mark comes first and locks the account's row, which a login holds until its
    /// session is stored: that login is either refused or finished, and then its session goes with the others here. After the
    /// commit the sockets close: the person's own, and those of the guests of their share links, which stop working
    /// (<c>link_role</c>). Blocking someone who is blocked already changes nothing, but closes what is still open: the first
    /// request may have been cut off after its commit.
    /// </summary>
    private static async Task<IResult> Block(
        string userId, HttpContext http, InkpactDbContext db, TimeProvider time, SessionEvents sessionEvents, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(userId, out var id))
        {
            return NotFound();
        }

        var now = time.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var blocked = await db.Users
                .Where(u => u.Id == id && !u.IsAdmin && u.BlockedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, now), cancellationToken);
            if (blocked == 0)
            {
                var isAdmin = await db.Users.Where(u => u.Id == id).Select(u => (bool?)u.IsAdmin).SingleOrDefaultAsync(cancellationToken);
                if (isAdmin is null)
                {
                    return NotFound();
                }

                if (isAdmin.Value)
                {
                    return ApiResults.Error(StatusCodes.Status409Conflict, "account_is_admin");
                }
            }
            else
            {
                await db.Sessions.Where(s => s.UserId == id).ExecuteDeleteAsync(cancellationToken);
                db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.AccountBlocked, id, email: null));
                await db.SaveChangesAsync(cancellationToken);
                // From here on not given up when the caller goes away: once the account is blocked, what is open has to close.
                await transaction.CommitAsync(CancellationToken.None);
            }
        }

        sessionEvents.AllSessionsEnded(id);
        var links = await db.LinkShares.AsNoTracking()
            .Where(l => l.CreatedById == id && l.RevokedAt == null)
            .Select(l => l.Id)
            .ToListAsync(CancellationToken.None);
        foreach (var link in links)
        {
            sessionEvents.LinkEnded(link);
        }

        return Results.NoContent();
    }

    /// <summary>Lets someone in again. Their links and open invites work again too; on their devices they sign in again.</summary>
    private static async Task<IResult> Unblock(
        string userId, HttpContext http, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(userId, out var id))
        {
            return NotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var unblocked = await db.Users
            .Where(u => u.Id == id && u.BlockedAt != null)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, (DateTimeOffset?)null), cancellationToken);
        if (unblocked == 0)
        {
            return await db.Users.AnyAsync(u => u.Id == id, cancellationToken) ? Results.NoContent() : NotFound();
        }

        // A session that was being made at the moment of the block did not count since then, and must not start to now.
        await db.Sessions.Where(s => s.UserId == id).ExecuteDeleteAsync(cancellationToken);
        db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.AccountUnblocked, id, email: null));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    /// <summary>
    /// Has a link for a new password mailed to someone (run 2.10), to the address of their account and nowhere else. The
    /// administrator never sees the link: with it they could read what the person wrote.
    /// </summary>
    private static async Task<IResult> SendPasswordReset(
        string userId, PasswordResetMail request, HttpContext http, InkpactDbContext db, PasswordResets resets, CancellationToken cancellationToken)
    {
        if (resets.Refuse() is { } refused)
        {
            return refused;
        }

        var person = Guid.TryParse(userId, out var id)
            ? await db.Users.Where(u => u.Id == id).Select(u => new { u.BlockedAt }).SingleOrDefaultAsync(cancellationToken)
            : null;
        if (person is null)
        {
            return NotFound();
        }

        if (person.BlockedAt is not null)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "account_is_blocked");
        }

        return resets.SendTo(http, id, request.Language)
            ? Results.NoContent()
            : ApiResults.Error(StatusCodes.Status503ServiceUnavailable, "mail_busy");
    }

    /// <summary>
    /// Gives someone a limit of their own (run 2.9c), the administrator included. It may be less than what they have: nothing is
    /// removed for it, and they add no files until there is room.
    /// </summary>
    private static async Task<IResult> SetQuota(string userId, QuotaChange request, InkpactDbContext db, CancellationToken cancellationToken)
    {
        if (request.Bytes < 0)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "quota_invalid", "bytes");
        }

        return Guid.TryParse(userId, out var id)
            && await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(set => set.SetProperty(u => u.QuotaBytes, request.Bytes), cancellationToken) == 1
                ? Results.NoContent()
                : NotFound();
    }

    /// <summary>What goes with the account, in numbers only: which workspaces someone has is theirs to know.</summary>
    private static async Task<IResult> PreviewDeletion(string userId, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(userId, out var id) || !await db.Users.AnyAsync(u => u.Id == id, cancellationToken))
        {
            return NotFound();
        }

        var preview = await DeletionPreview.OfAsync(db, id, time.GetUtcNow(), cancellationToken);
        return Results.Ok(new PersonDeletionPreview(preview.Workspaces, preview.Pages, preview.SharedPages, preview.HandedOver.Count));
    }

    /// <summary>Deletes someone's account for good. The administrator's own cannot go. Not cancelled when the browser goes away.</summary>
    private static async Task<IResult> Delete(string userId, HttpContext http, AccountDeletion deletion, TimeProvider time)
    {
        if (!Guid.TryParse(userId, out var id))
        {
            return NotFound();
        }

        var administrator = http.UserId();
        var error = await deletion.DeleteAsync(
            id,
            confirmed: null,
            // Who did it, on the row about the account; a workspace's row names its new owner, as when it is handed over.
            (type, person, email, workspaceId) => AuditLog.Create(http, time, type, person ?? administrator, email, workspaceId),
            CancellationToken.None);
        return error is null ? Results.NoContent() : ApiResults.Error(error.Status, error.Code, error.Field);
    }

    private static IResult NotFound() => ApiResults.Error(StatusCodes.Status404NotFound, "account_not_found");
}
