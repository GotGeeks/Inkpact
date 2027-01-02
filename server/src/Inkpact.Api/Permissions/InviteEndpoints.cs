using System.Buffers.Text;
using System.Security.Cryptography;
using Inkpact.Api.Auth;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Inkpact.Api.Permissions;

public sealed record InviteRequest(string? Email, string? Role);

/// <summary>
/// The link, answered once: the server keeps only its hash. Until run 2.10a the field was <c>Url</c>. A web app from before then drops
/// what stands after the <c>#</c>, and would hand out a link without its key: with another name it has no link to show at all.
/// </summary>
public sealed record InviteCreated(Guid Id, string Link, DateTimeOffset ExpiresAt);

/// <summary>
/// An invite that was not taken yet, as its workspace's owner sees it. Never its token. <c>Counts</c>: its maker is not blocked and
/// may still give its role (run 2.9c), as for a share. Otherwise its link opens nothing now, but can again when its maker is back.
/// </summary>
public sealed record OpenInvite(
    Guid Id, string Email, string Role, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string InvitedBy, bool Counts);

/// <summary>
/// What a link says to whoever holds it. Only an open invite says where it leads; an expired or used one says only that.
/// </summary>
public sealed record InviteDetails(
    string State, string? WorkspaceName, string? InvitedBy, string? Role, string? Email, bool? HasAccount, DateTimeOffset? ExpiresAt);

/// <summary>The key of a link, which comes in the body of a request and never in an address (run 2.10a).</summary>
public sealed record InviteKey(string? Token);

public sealed record InviteSignUp(string? Token, string? DisplayName, string? Password, string? WorkspaceName);

/// <summary>The same with a login at the identity provider instead of a password (run 2.8).</summary>
public sealed record InviteOidc(string? Token, string? DisplayName, string? WorkspaceName);

/// <summary>The account to make from an invite: its names, checked, and its one way in, a password or a login at the provider.</summary>
internal sealed record InviteAccount(
    string DisplayName, string WorkspaceName, string? PasswordHash = null, string? OidcIssuer = null, string? OidcSubject = null);

/// <summary>The workspace the person is in now, for the client to open.</summary>
public sealed record InviteJoined(Guid WorkspaceId);

/// <summary>
/// Invites into a workspace (run 2.1, decisions 2 and 3): its owner makes a link for one address and a role, which works once,
/// for seven days. Someone without an account makes one through it (only when the administrator made the invite), and
/// someone with an account takes it signed in as that account.
/// </summary>
public static class InviteEndpoints
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>How many open invites one workspace can have.</summary>
    public const int MaxOpen = 50;

    private const int TokenBytes = 32;

    public static IEndpointRouteBuilder MapInviteEndpoints(this IEndpointRouteBuilder app)
    {
        var workspace = app.MapGroup("/api/workspaces/{workspaceId}/invites");
        workspace.MapPost("", Create).RequireWorkspaceRole(WorkspaceRole.Owner);
        workspace.MapGet("", List).RequireWorkspaceRole(WorkspaceRole.Owner);
        workspace.MapDelete("/{inviteId}", Revoke).RequireWorkspaceRole(WorkspaceRole.Owner);

        // The link's own endpoints. Limited per address as login is: a token cannot be guessed, but nobody gets to try. The token is
        // in the body, as a share link's is: an address is in the log of every proxy on the way (run 2.10a).
        var link = app.MapGroup("/api/invites");
        link.MapPost("/open", Open).AllowAnonymous().RequireRateLimiting(ThrottleOptions.InvitePolicy);
        link.MapPost("/sign-up", SignUp).AllowAnonymous().RequireRateLimiting(ThrottleOptions.InvitePolicy);
        link.MapPost("/oidc", StartOidc).AllowAnonymous().RequireRateLimiting(ThrottleOptions.InvitePolicy);
        link.MapPost("/accept", Accept).RequireAuthorization(Policies.SignedIn).RequireRateLimiting(ThrottleOptions.InvitePolicy);

        return app;
    }

    private static async Task<IResult> Create(
        Guid workspaceId, InviteRequest request, HttpContext http, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (AuthEndpoints.NormalizeEmail(request.Email) is not { } email)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "email_invalid", "email");
        }

        if (ParseRole(request.Role) is not { } role)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "invite_role_invalid", "role");
        }

        var userId = http.UserId();
        var inviter = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.NormalizedEmail, u.IsAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (inviter is null)
        {
            return ApiResults.Error(StatusCodes.Status401Unauthorized, "not_authenticated");
        }

        if (inviter.NormalizedEmail == email)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "invite_self", "email");
        }

        var invitee = await db.Users.AsNoTracking().Where(u => u.NormalizedEmail == email).Select(u => (Guid?)u.Id).SingleOrDefaultAsync(cancellationToken);
        if (invitee is { } inviteeId && await db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == inviteeId, cancellationToken))
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "already_member", "email");
        }

        // Only the administrator brings in someone new (question 1). This answer tells an owner whether the address has an
        // account here; every owner is someone the administrator let in, which the architecture accepts.
        if (invitee is null && !inviter.IsAdmin)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "invite_needs_admin", "email");
        }

        var token = NewToken(out var tokenHash);
        var now = Stored(time.GetUtcNow());
        // A second request for the same address at the same moment meets the unique index on open invites: once more, and
        // the later one replaces the earlier, as it would have a second later.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                // The open invite for this address goes, in the same transaction: one open invite per address and workspace.
                await db.WorkspaceInvites
                    .Where(i => i.WorkspaceId == workspaceId && i.Email == email && i.AcceptedAt == null && i.RevokedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(i => i.RevokedAt, now), cancellationToken);
                var open = await db.WorkspaceInvites.CountAsync(
                    i => i.WorkspaceId == workspaceId && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now, cancellationToken);
                if (open >= MaxOpen)
                {
                    return ApiResults.Error(StatusCodes.Status409Conflict, "too_many_invites");
                }

                var invite = new WorkspaceInvite
                {
                    WorkspaceId = workspaceId,
                    Email = email,
                    Role = role,
                    TokenHash = tokenHash,
                    CreatedById = userId,
                    CreatedAt = now,
                    ExpiresAt = now + Lifetime,
                };
                db.WorkspaceInvites.Add(invite);
                db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.InviteCreated, userId, email, workspaceId));
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                // The address as the person's browser reached this server (after the forwarded headers, behind a proxy). The token is in
                // the fragment, which a browser never sends (run 2.10a).
                var address = $"{http.Request.Scheme}://{http.Request.Host}/invite#{token}";
                return Results.Ok(new InviteCreated(invite.Id, address, invite.ExpiresAt));
            }
            catch (Exception exception) when (attempt == 1 && AuthEndpoints.IsSerializationOrUniqueViolation(exception))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task<IResult> List(Guid workspaceId, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var invites = await db.WorkspaceInvites.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
            .OrderBy(i => i.CreatedAt)
            .Select(i => new { i.Id, i.Email, i.Role, i.CreatedAt, i.ExpiresAt, InvitedBy = i.CreatedBy!.DisplayName, Counts = Backed(db).Any(b => b.Id == i.Id) })
            .ToListAsync(cancellationToken);
        return Results.Ok(invites.Select(i => new OpenInvite(i.Id, i.Email, RoleName(i.Role), i.CreatedAt, i.ExpiresAt, i.InvitedBy, i.Counts)));
    }

    private static async Task<IResult> Revoke(
        Guid workspaceId, string inviteId, HttpContext http, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(inviteId, out var id))
        {
            return NotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var revoked = await db.WorkspaceInvites
            .Where(i => i.Id == id && i.WorkspaceId == workspaceId && i.AcceptedAt == null && i.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.RevokedAt, Stored(time.GetUtcNow())), cancellationToken);
        if (revoked == 0)
        {
            return NotFound();
        }

        db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.InviteRevoked, http.UserId(), email: null, workspaceId));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    /// <summary>
    /// What the link says, to anyone who has it. Unknown, malformed and revoked look the same; expired and used say only that.
    /// </summary>
    private static async Task<IResult> Open(InviteKey request, InkpactDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        if (HashOf(request.Token) is not { } hash)
        {
            return NotFound();
        }

        var invite = await Standing(db, hash)
            .Select(i => new
            {
                i.Email,
                i.Role,
                i.ExpiresAt,
                i.AcceptedAt,
                WorkspaceName = i.Workspace!.Name,
                InvitedBy = i.CreatedBy!.DisplayName,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (invite is null)
        {
            return NotFound();
        }

        if (invite.AcceptedAt is not null)
        {
            return Results.Ok(new InviteDetails("used", null, null, null, null, null, null));
        }

        if (invite.ExpiresAt <= time.GetUtcNow())
        {
            return Results.Ok(new InviteDetails("expired", null, null, null, null, null, null));
        }

        var hasAccount = await db.Users.AnyAsync(u => u.NormalizedEmail == invite.Email, cancellationToken);
        return Results.Ok(new InviteDetails(
            "open", invite.WorkspaceName, invite.InvitedBy, RoleName(invite.Role), invite.Email, hasAccount, invite.ExpiresAt));
    }

    /// <summary>
    /// An account for the invited address, made through the link: the account (never an administrator), its own private
    /// workspace, the membership with the invite's role, the invite used, and the audit rows, in one transaction; then the
    /// person is signed in. The address is the invite's, never typed.
    /// </summary>
    private static async Task<IResult> SignUp(
        InviteSignUp request, HttpContext http, InkpactDbContext db, IPasswordHasher hasher, TimeProvider time,
        PasswordLogin passwordLogin, CancellationToken cancellationToken)
    {
        if (!passwordLogin.Enabled)
        {
            return PasswordLogin.Off();
        }

        if (HashOf(request.Token) is not { } hash)
        {
            return NotFound();
        }

        var password = request.Password ?? "";
        if (AuthEndpoints.CleanName(request.DisplayName) is not { } displayName)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "display_name_invalid", "displayName");
        }

        if (AuthEndpoints.CleanName(request.WorkspaceName) is not { } workspaceName)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "workspace_name_invalid", "workspaceName");
        }

        var email = await Standing(db, hash)
            .Select(i => i.Email)
            .SingleOrDefaultAsync(cancellationToken);
        if (email is null)
        {
            return NotFound();
        }

        if (PasswordPolicy.Validate(password, email) is { } passwordError)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, passwordError, "password");
        }

        // The slow part happens before the transaction opens.
        var passwordHash = hasher.Hash(password);
        if (await CreateAccountAsync(http, db, time, hash, new InviteAccount(displayName, workspaceName, PasswordHash: passwordHash), cancellationToken) is not { } joined)
        {
            return NotOpen();
        }

        await AuthEndpoints.SignIn(http, joined.User);
        return Results.Ok(new InviteJoined(joined.WorkspaceId));
    }

    /// <summary>
    /// The same with the identity provider (run 2.8, decision 6): the names are checked and go along in the flow, and the account
    /// is made when the provider's answer comes (<see cref="OidcSignIn"/>), if the invite can still be taken then. That is looked at
    /// here too, so that nobody signs in at the provider for nothing. The provider lets the person sign in again, as with linking:
    /// on a shared computer it may still know someone else, whose login the account would then have for good.
    /// </summary>
    private static async Task<IResult> StartOidc(
        InviteOidc request, HttpContext http, InkpactDbContext db, OidcOptions oidc, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!oidc.Enabled)
        {
            return ApiResults.NotFound();
        }

        if (HashOf(request.Token) is not { } hash)
        {
            return NotFound();
        }

        if (AuthEndpoints.CleanName(request.DisplayName) is not { } displayName)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "display_name_invalid", "displayName");
        }

        if (AuthEndpoints.CleanName(request.WorkspaceName) is not { } workspaceName)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "workspace_name_invalid", "workspaceName");
        }

        var invite = await Standing(db, hash)
            .Select(i => new { Invite = i, ByAdmin = i.CreatedBy!.IsAdmin, HasAccount = db.Users.Any(u => u.NormalizedEmail == i.Email) })
            .SingleOrDefaultAsync(cancellationToken);
        if (invite is null)
        {
            return NotFound();
        }

        return !IsOpen(invite.Invite, time.GetUtcNow()) || !invite.ByAdmin || invite.HasAccount
            ? NotOpen()
            : await OidcEndpoints.StartAsync(http, OidcFlow.FromInvite(new OidcInvite(hash, displayName, workspaceName)), prompt: OpenIdConnectPrompt.Login);
    }

    /// <summary>
    /// The account from an invite, whichever way in it gets, with all that belongs to it in one transaction. Null when the invite
    /// cannot be taken, or when its address or the login has an account: then nothing is changed.
    /// </summary>
    internal static async Task<(User User, Guid WorkspaceId)?> CreateAccountAsync(
        HttpContext http, InkpactDbContext db, TimeProvider time, byte[] hash, InviteAccount account, CancellationToken cancellationToken)
    {
        var now = Stored(time.GetUtcNow());
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // The invite is claimed first, in one statement, and only while it is open and its maker is still the
            // administrator (question 1). A second sign-up with the same link waits for this one's row and then finds it
            // used. Sign-ups with other links do not meet here at all.
            if (await Claim(db, hash, now, i => i.CreatedBy!.IsAdmin, cancellationToken) == 0)
            {
                return null;
            }

            var invite = await db.WorkspaceInvites.SingleAsync(i => i.TokenHash == hash, cancellationToken);
            if (await db.Users.AnyAsync(u => u.NormalizedEmail == invite.Email, cancellationToken))
            {
                return null;
            }

            var user = new User
            {
                Email = invite.Email,
                DisplayName = account.DisplayName,
                PasswordHash = account.PasswordHash,
                OidcIssuer = account.OidcIssuer,
                OidcSubject = account.OidcSubject,
                IsAdmin = false,
                CreatedAt = now,
            };
            var own = new Workspace { Name = account.WorkspaceName, OwnerId = user.Id, CreatedAt = now };
            db.Users.Add(user);
            db.Workspaces.Add(own);
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = own.Id, UserId = user.Id, Role = WorkspaceRole.Owner, CreatedAt = now });
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = invite.WorkspaceId, UserId = user.Id, Role = invite.Role, CreatedAt = now });
            invite.AcceptedById = user.Id;
            db.AuditEvents.AddRange(
                AuditLog.Create(http, time, AuditEventTypes.AccountCreated, user.Id, user.Email, invite.WorkspaceId),
                AuditLog.Create(http, time, AuditEventTypes.WorkspaceCreated, user.Id, email: null, own.Id),
                AuditLog.Create(http, time, AuditEventTypes.InviteAccepted, user.Id, email: null, invite.WorkspaceId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (user, invite.WorkspaceId);
        }
        catch (Exception exception) when (AuthEndpoints.IsSerializationOrUniqueViolation(exception))
        {
            // The address or the login got an account meanwhile (the unique indexes): the claim is rolled back with the rest.
            return null;
        }
    }

    /// <summary>
    /// The invite taken by the account it is for, signed in. A member already keeps the higher of the two roles; the invite is
    /// used up either way.
    /// </summary>
    private static async Task<IResult> Accept(
        InviteKey request, HttpContext http, InkpactDbContext db, TimeProvider time, SyncHub hub, CancellationToken cancellationToken)
    {
        if (HashOf(request.Token) is not { } hash)
        {
            return NotFound();
        }

        var userId = http.UserId();
        var account = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.NormalizedEmail).SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return ApiResults.Error(StatusCodes.Status401Unauthorized, "not_authenticated");
        }

        var now = Stored(time.GetUtcNow());
        var found = await Standing(db, hash).SingleOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return NotFound();
        }

        if (!IsOpen(found, now))
        {
            return NotOpen();
        }

        if (found.Email != account)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, "invite_other_account");
        }

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Claimed in one statement, as at a sign-up: used or revoked since it was read above, it is not taken.
            if (await Claim(db, hash, now, i => i.Email == account, cancellationToken) == 0)
            {
                return NotOpen();
            }

            var member = await db.WorkspaceMembers.SingleOrDefaultAsync(m => m.WorkspaceId == found.WorkspaceId && m.UserId == userId, cancellationToken);
            if (member is null)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = found.WorkspaceId, UserId = userId, Role = found.Role, CreatedAt = now });
            }
            else if (member.Role < found.Role)
            {
                // Unless it changed since: a member who was just made the owner stays the owner (run 2.9c).
                var before = member.Role;
                await db.WorkspaceMembers.Where(m => m.WorkspaceId == found.WorkspaceId && m.UserId == userId && m.Role == before)
                    .ExecuteUpdateAsync(set => set.SetProperty(m => m.Role, found.Role), cancellationToken);
            }

            await db.WorkspaceInvites.Where(i => i.Id == found.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.AcceptedById, userId), cancellationToken);
            WorkspaceChanges.Note(db, found.WorkspaceId, WorkspaceParts.Sharing);
            db.AuditEvents.Add(AuditLog.Create(http, time, AuditEventTypes.InviteAccepted, userId, email: null, found.WorkspaceId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            // Back in the workspace, a former member's shares count again (run 2.2): the open pages read their access again.
            await hub.RecheckWorkspaceAsync(found.WorkspaceId);
            return Results.Ok(new InviteJoined(found.WorkspaceId));
        }
        catch (Exception exception) when (AuthEndpoints.IsSerializationOrUniqueViolation(exception))
        {
            // Two invites to one workspace accepted at once by the same account: the other one made the member row.
            return NotOpen();
        }
    }

    /// <summary>
    /// The invite with this token, unless it was revoked, or its maker is blocked (run 2.9) or could not share as much any more
    /// (<see cref="Backed"/>): all of them look like one that never was. When the maker is unblocked or back, it stands again.
    /// </summary>
    private static IQueryable<WorkspaceInvite> Standing(InkpactDbContext db, byte[] hash) =>
        Backed(db).AsNoTracking().Where(i => i.TokenHash == hash && i.RevokedAt == null);

    /// <summary>
    /// The invites whose maker is not blocked and still has at least the role the invite gives, the rule of a share (run 2.9c). An
    /// owner who handed the workspace over is an editor, and their invites go on. Someone who was removed since, or made a viewer,
    /// does not let themselves back in through a link of their own.
    /// </summary>
    private static IQueryable<WorkspaceInvite> Backed(InkpactDbContext db) =>
        db.WorkspaceInvites.Where(i => i.CreatedBy!.BlockedAt == null
            && db.WorkspaceMembers.Any(m => m.WorkspaceId == i.WorkspaceId && m.UserId == i.CreatedById
                && (m.Role != WorkspaceRole.Viewer || i.Role == WorkspaceRole.Viewer)));

    /// <summary>
    /// Marks the invite used, in one statement, if it is open and meets <paramref name="also"/>; answers how many rows it
    /// changed (0 or 1). Postgres makes a second claim of the same row wait for the first and then see it used.
    /// </summary>
    private static Task<int> Claim(
        InkpactDbContext db, byte[] hash, DateTimeOffset now, System.Linq.Expressions.Expression<Func<WorkspaceInvite, bool>> also, CancellationToken cancellationToken) =>
        Backed(db)
            .Where(i => i.TokenHash == hash && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
            .Where(also)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.AcceptedAt, now), cancellationToken);

    /// <summary>32 random bytes, base64url: the token in the link. Only its SHA-256 is stored.</summary>
    internal static string NewToken(out byte[] hash)
    {
        var bytes = RandomNumberGenerator.GetBytes(TokenBytes);
        hash = SHA256.HashData(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    /// <summary>The hash a token is stored as, or null when it cannot be a token.</summary>
    internal static byte[]? HashOf(string? token)
    {
        if (token is null || !Base64Url.IsValid(token, out var length) || length != TokenBytes)
        {
            return null;
        }

        return SHA256.HashData(Base64Url.DecodeFromChars(token));
    }

    private static bool IsOpen(WorkspaceInvite invite, DateTimeOffset now) =>
        invite.AcceptedAt is null && invite.RevokedAt is null && invite.ExpiresAt > now;

    private static WorkspaceRole? ParseRole(string? role) => role switch
    {
        "editor" => WorkspaceRole.Editor,
        "viewer" => WorkspaceRole.Viewer,
        _ => null,
    };

    private static string RoleName(WorkspaceRole role) => role.ToString().ToLowerInvariant();

    /// <summary>Postgres keeps microseconds: times are made as they will be stored, so an answer agrees with a later read.</summary>
    private static DateTimeOffset Stored(DateTimeOffset time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

    private static IResult NotFound() => ApiResults.Error(StatusCodes.Status404NotFound, "invite_not_found");

    private static IResult NotOpen() => ApiResults.Error(StatusCodes.Status409Conflict, "invite_not_open");
}
