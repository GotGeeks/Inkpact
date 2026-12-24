using System.Security.Claims;
using System.Security.Cryptography;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Inkpact.Api.Auth;

/// <summary>
/// Keeps the signed-in principal in Postgres instead of in the cookie. The cookie then holds only a session id,
/// so logging out everywhere, revoking one session and removing a user all take effect on the next request.
/// <para>
/// The key of a session is only in its cookie: the table has its SHA-256 (<see cref="IdOf"/>), so a copy of the database signs
/// nobody in. The cookie handler gives this store the key; everything else in the app knows a session by its id in the table.
/// </para>
/// </summary>
public sealed class PostgresTicketStore(IDbContextFactory<InkpactDbContext> dbFactory, TimeProvider time, SessionEvents sessionEvents) : ITicketStore
{
    /// <summary>Key in the ticket's properties for the browser's user agent, set at sign-in and kept with the session.</summary>
    public const string UserAgentItem = "ua";

    /// <summary>
    /// Key in the properties of a retrieved ticket for the id of the session it came from, so that a request can tell which session
    /// it belongs to (the sync hub closes a session's sockets when it ends).
    /// </summary>
    public const string SessionIdItem = "session";

    /// <summary>Sessions are touched at most this often, so reading a page does not write a row.</summary>
    internal static readonly TimeSpan LastSeenResolution = TimeSpan.FromMinutes(1);

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var userId = GetUserId(ticket.Principal);
        var now = time.GetUtcNow();
        var key = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var session = new Session
        {
            Id = IdOf(key),
            UserId = userId,
            Ticket = TicketSerializer.Default.Serialize(ticket),
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = ticket.Properties.ExpiresUtc ?? now.AddDays(30),
            UserAgent = ticket.Properties.Items.TryGetValue(UserAgentItem, out var userAgent) ? userAgent : null,
        };

        await using var db = await dbFactory.CreateDbContextAsync();
        db.Sessions.Add(session);
        await db.SaveChangesAsync();
        return key;
    }

    /// <summary>The id in the table of the session with this key: the key's SHA-256, base64url. It cannot be turned back into the key.</summary>
    public static string IdOf(string key) => WebEncoders.Base64UrlEncode(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));

    public async Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        var id = IdOf(key);
        var now = time.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Sessions.Where(s => s.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(s => s.Ticket, TicketSerializer.Default.Serialize(ticket))
            .SetProperty(s => s.ExpiresAt, ticket.Properties.ExpiresUtc ?? now.AddDays(30))
            .SetProperty(s => s.LastSeenAt, now));
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        var id = IdOf(key);
        var now = time.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync();
        // Blocking someone removes their sessions; one that was being made at that very moment does not count either.
        var session = await db.Sessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.User!.BlockedAt == null);
        if (session is null || session.ExpiresAt <= now)
        {
            return null;
        }

        if (now - session.LastSeenAt >= LastSeenResolution)
        {
            await db.Sessions.Where(s => s.Id == id).ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now));
        }

        var ticket = TicketSerializer.Default.Deserialize(session.Ticket);
        if (ticket is not null)
        {
            ticket.Properties.Items[SessionIdItem] = id;
        }

        return ticket;
    }

    public Task RemoveAsync(string key) => RemoveByIdAsync(IdOf(key));

    /// <summary>Ends the session with this id in the table, and closes its sync sockets.</summary>
    public async Task RemoveByIdAsync(string id)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Sessions.Where(s => s.Id == id).ExecuteDeleteAsync();
        sessionEvents.SessionEnded(id);
    }

    /// <summary>Whether the session still exists and has not expired. Unlike <see cref="RetrieveAsync"/> it changes nothing.</summary>
    public async Task<bool> IsActiveAsync(string id, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Sessions.AnyAsync(s => s.Id == id && s.ExpiresAt > now && s.User!.BlockedAt == null, cancellationToken);
    }

    /// <summary>
    /// What a person sees of a session (run B.9): 16 bytes of SHA-256 over its id, base64url. The handle cannot be turned back into
    /// the id, nor the id into the key that the cookie holds.
    /// </summary>
    public static string HandleOf(string id) => WebEncoders.Base64UrlEncode(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)).AsSpan(0, 16));

    /// <summary>
    /// A user's sessions that have not expired: the one named by <paramref name="currentId"/> first, then the most recently
    /// seen, at most <paramref name="limit"/>; and how many there are in all. Both read from one snapshot, so the count
    /// agrees with the list even while the person signs in or out elsewhere.
    /// </summary>
    public async Task<(IReadOnlyList<Session> Sessions, int Total)> ListForUserAsync(
        Guid userId, string currentId, int limit, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var live = Live(db, userId);
        var total = await live.CountAsync(cancellationToken);
        var sessions = await Listed(live, currentId, limit)
            .Select(s => new Session { Id = s.Id, UserId = s.UserId, CreatedAt = s.CreatedAt, LastSeenAt = s.LastSeenAt, ExpiresAt = s.ExpiresAt, UserAgent = s.UserAgent })
            .ToListAsync(cancellationToken);
        await snapshot.CommitAsync(cancellationToken);
        return (sessions, total);
    }

    /// <summary>
    /// The id of the user's session with this handle, or null. It looks among the sessions the list can show (live, and
    /// the first <paramref name="limit"/> in its order), so an expired session or someone else's handle is the same "not
    /// found", and the work is bounded however many sessions a person has.
    /// </summary>
    public async Task<string?> FindForUserAsync(
        Guid userId, string handle, string currentId, int limit, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var ids = await Listed(Live(db, userId), currentId, limit).Select(s => s.Id).ToListAsync(cancellationToken);
        var wanted = System.Text.Encoding.ASCII.GetBytes(handle);
        return ids.FirstOrDefault(id => CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(HandleOf(id)), wanted));
    }

    /// <summary>
    /// Signs a user out of every browser but the one with <paramref name="keepId"/>, in one statement (so a session made
    /// meanwhile goes too), and closes their sync sockets. Returns how many live sessions ended: the ones the list showed.
    /// Expired rows are left to the hourly cleanup; they sign nobody in already.
    /// </summary>
    public async Task<int> RemoveAllForUserExceptAsync(Guid userId, string keepId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var removed = await Live(db, userId).Where(s => s.Id != keepId).ExecuteDeleteAsync(cancellationToken);
        sessionEvents.AllSessionsEndedExcept(userId, keepId);
        return removed;
    }

    private IQueryable<Session> Live(InkpactDbContext db, Guid userId)
    {
        var now = time.GetUtcNow();
        return db.Sessions.AsNoTracking().Where(s => s.UserId == userId && s.ExpiresAt > now);
    }

    /// <summary>The order of the list: this session first, then the most recently seen.</summary>
    private static IQueryable<Session> Listed(IQueryable<Session> sessions, string currentId, int limit) =>
        sessions
            .OrderByDescending(s => s.Id == currentId)
            .ThenByDescending(s => s.LastSeenAt)
            .ThenByDescending(s => s.CreatedAt)
            .ThenBy(s => s.Id)
            .Take(limit);

    /// <summary>Signs a user out of every browser. Returns how many sessions ended.</summary>
    public async Task<int> RemoveAllForUserAsync(Guid userId)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var removed = await db.Sessions.Where(s => s.UserId == userId).ExecuteDeleteAsync();
        sessionEvents.AllSessionsEnded(userId);
        return removed;
    }

    public async Task<int> DeleteExpiredAsync()
    {
        var now = time.GetUtcNow();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Sessions.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync();
    }

    private static Guid GetUserId(ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("The ticket has no user id."));
}

/// <summary>Removes expired sessions once an hour. An expired session is already refused when read; this keeps the table small.</summary>
public sealed class SessionCleanupWorker(PostgresTicketStore store, ILogger<SessionCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                var removed = await store.DeleteExpiredAsync();
                if (removed > 0)
                {
                    logger.LogInformation("Removed {Count} expired session(s)", removed);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Removing expired sessions failed; trying again in an hour");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
