using System.Security.Claims;
using System.Text;
using Inkpact.Api.Auth;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inkpact.Api.Tests.Auth;

/// <summary>The migration of run 2.10 that takes the keys of the sessions out of the database, without signing anyone out.</summary>
public class SessionKeyMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Sessions_from_before_go_on_with_the_cookie_they_have_and_their_key_is_gone_from_the_database()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = new InkpactDbContext(new DbContextOptionsBuilder<InkpactDbContext>().UseNpgsql(connectionString).Options);
        await db.GetService<IMigrator>().MigrateAsync(
            db.Database.GetMigrations().Single(m => m.EndsWith("_AddMailReminders", StringComparison.Ordinal)));

        var now = DateTimeOffset.UtcNow;
        var userId = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO users (id, email, normalized_email, display_name, created_at, is_admin)
            VALUES ({userId}, 'old@example.com', 'old@example.com', 'Old', {now}, false)
            """);

        // Many of them, as base64 has characters that only some hashes have. Every other one was renewed, and has its key in the ticket.
        var keys = Enumerable.Range(0, 40).Select(i => i.ToString("D3") + new string('k', 40)).ToList();
        foreach (var (key, i) in keys.Select((key, i) => (key, i)))
        {
            var ticket = TicketFor(userId, now, i % 2 == 0 ? key : null);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO sessions (id, user_id, ticket, created_at, last_seen_at, expires_at)
                VALUES ({key}, {userId}, {ticket}, {now}, {now}, {now.AddDays(30)})
                """);
        }

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO push_subscriptions (id, user_id, session_id, endpoint, p256dh, auth, locale, origin, created_at)
            VALUES ({Guid.NewGuid()}, {userId}, {keys[0]}, 'https://push.example.com/1', {new byte[65]}, {new byte[16]}, 'en', 'https://notes.example.com', {now})
            """);

        await db.Database.MigrateAsync();

        var stored = await db.Sessions.AsNoTracking().ToListAsync();
        stored.Select(s => s.Id).ShouldBe(keys.Select(PostgresTicketStore.IdOf), ignoreOrder: true);
        foreach (var session in stored)
        {
            var content = Encoding.UTF8.GetString(session.Ticket);
            keys.ShouldAllBe(key => !content.Contains(key));
        }

        (await db.PushSubscriptions.AsNoTracking().SingleAsync()).SessionId.ShouldBe(PostgresTicketStore.IdOf(keys[0]), "reminders go on");

        var store = new PostgresTicketStore(new ContextFactory(connectionString), TimeProvider.System, new SessionEvents());
        foreach (var key in keys)
        {
            var ticket = (await store.RetrieveAsync(key)).ShouldNotBeNull();
            ticket.Principal.FindFirstValue(ClaimTypes.NameIdentifier).ShouldBe(userId.ToString());
            ticket.Properties.Items[PostgresTicketStore.UserAgentItem].ShouldBe("Old browser");
        }
    }

    private static byte[] TicketFor(Guid userId, DateTimeOffset now, string? key)
    {
        const string scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var properties = new AuthenticationProperties { ExpiresUtc = now.AddDays(30) };
        if (key is not null)
        {
            properties.Items["session"] = key;
        }

        properties.Items[PostgresTicketStore.UserAgentItem] = "Old browser";
        var owner = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], scheme));
        return TicketSerializer.Default.Serialize(new AuthenticationTicket(owner, properties, scheme));
    }

    private sealed class ContextFactory(string connectionString) : IDbContextFactory<InkpactDbContext>
    {
        public InkpactDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<InkpactDbContext>().UseNpgsql(connectionString).Options);
    }
}
