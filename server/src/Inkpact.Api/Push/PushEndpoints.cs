using System.Buffers.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Push;

public sealed record PushKeyAnswer(string PublicKey);

public sealed record PushSubscriptionKeys(string? P256dh, string? Auth);

/// <summary>What the browser's <c>PushSubscription.toJSON()</c> gives, and the app's language on the device.</summary>
public sealed record PushSubscriptionRequest(string? Endpoint, PushSubscriptionKeys? Keys, string? Locale);

/// <summary>This device's subscription as its own session sees it: the endpoint is the browser's own, never anyone else's.</summary>
public sealed record PushSubscriptionAnswer(Guid Id, string Endpoint, string Locale, DateTimeOffset CreatedAt, DateTimeOffset? LastDeliveredAt);

/// <summary>
/// A device that takes reminders (run 2.6): the server's public key to subscribe with, this session's subscription, and a test
/// notification. Only ever the caller's own session: no endpoint here takes an id.
/// </summary>
public static partial class PushEndpoints
{
    /// <summary>The longest endpoint stored; push services give far shorter ones.</summary>
    public const int MaxEndpointLength = 2048;

    /// <summary>Subscriptions one person may have; a new one beyond it replaces the one used least recently.</summary>
    public const int MaxPerUser = 20;

    public const string TestRateLimitPolicy = "push-test";

    /// <summary>Test notifications one person may ask for in a minute.</summary>
    public const int TestsPerMinute = 5;

    public static IEndpointRouteBuilder MapPushEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/push").RequireAuthorization(Policies.SignedIn);
        group.MapGet("/key", Key);
        group.MapPost("/subscriptions", Subscribe);
        group.MapGet("/subscriptions/current", Current);
        group.MapDelete("/subscriptions/current", Unsubscribe);
        group.MapPost("/test", Test).RequireRateLimiting(TestRateLimitPolicy);
        return app;
    }

    private static async Task<IResult> Key(PushKeyStore keys, CancellationToken cancellationToken) =>
        Results.Ok(new PushKeyAnswer((await keys.GetAsync(cancellationToken)).PublicKeyText));

    private static async Task<IResult> Subscribe(
        PushSubscriptionRequest request, HttpContext http, InkpactDbContext db, PushOptions options, TimeProvider time, CancellationToken cancellationToken)
    {
        var session = await http.SessionKeyAsync();
        if (session is null)
        {
            return NotSignedIn();
        }

        // A file path is no address: on Linux, Uri reads "/relative/path" as file:///relative/path, on Windows
        // "C:\x" and "\\server\share" become file URIs too. Refuse those as invalid on every platform.
        if (request.Endpoint is not { Length: > 0 and <= MaxEndpointLength } endpoint
            || endpoint.Any(char.IsControl)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri)
            || endpointUri.IsFile)
        {
            return Invalid("endpoint");
        }

        if (!options.IsAllowed(endpointUri))
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "push_endpoint_not_allowed", "endpoint");
        }

        var p256dh = Decode(request.Keys?.P256dh);
        var auth = Decode(request.Keys?.Auth);
        if (p256dh is null || !PushEncryption.IsPublicKey(p256dh) || auth is not { Length: PushEncryption.AuthSecretLength })
        {
            return Invalid("keys");
        }

        if (request.Locale is not { } locale || !LocalePattern().IsMatch(locale))
        {
            return Invalid("locale");
        }

        var userId = http.UserId();
        var subscription = new PushSubscription
        {
            UserId = userId,
            SessionId = session,
            Endpoint = endpoint,
            P256dh = p256dh,
            Auth = auth,
            Locale = locale,
            Origin = $"{http.Request.Scheme}://{http.Request.Host}",
            CreatedAt = time.GetUtcNow(),
        };

        // This session's earlier one goes, and so does the same browser's under another session (a sign-in as someone else
        // on it): an endpoint is one device, so it belongs to one session. Two requests at once meet on the unique indexes;
        // the later one tries again.
        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.PushSubscriptions.Where(s => s.SessionId == session || s.Endpoint == endpoint).ExecuteDeleteAsync(cancellationToken);
                db.PushSubscriptions.Add(subscription);
                await db.SaveChangesAsync(cancellationToken);

                var beyondLimit = db.PushSubscriptions
                    .Where(s => s.UserId == userId)
                    .OrderByDescending(s => s.LastDeliveredAt ?? s.CreatedAt)
                    .ThenByDescending(s => s.CreatedAt)
                    .Skip(MaxPerUser)
                    .Select(s => s.Id);
                await db.PushSubscriptions.Where(s => beyondLimit.Contains(s.Id) && s.Id != subscription.Id).ExecuteDeleteAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                break;
            }
            // A unique index from SaveChanges, or a deadlock from one of the deletes, which arrives as a bare PostgresException.
            catch (Exception exception) when (attempt == 1 && AuthEndpoints.IsSerializationOrUniqueViolation(exception))
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
            }
        }

        return Results.Ok(AnswerFor(subscription));
    }

    private static async Task<IResult> Current(HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        var session = await http.SessionKeyAsync();
        if (session is null)
        {
            return NotSignedIn();
        }

        var subscription = await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.SessionId == session, cancellationToken);
        return subscription is null ? NoSubscription() : Results.Ok(AnswerFor(subscription));
    }

    private static async Task<IResult> Unsubscribe(HttpContext http, InkpactDbContext db, CancellationToken cancellationToken)
    {
        var session = await http.SessionKeyAsync();
        if (session is null)
        {
            return NotSignedIn();
        }

        await db.PushSubscriptions.Where(s => s.SessionId == session).ExecuteDeleteAsync(cancellationToken);
        return Results.NoContent();
    }

    /// <summary>
    /// A notification to this device now, to see that reminders reach it. A subscription its push service says is gone is
    /// deleted, and answered as none, so the device shows reminders as off.
    /// </summary>
    private static async Task<IResult> Test(
        HttpContext http, InkpactDbContext db, PushSender sender, TimeProvider time, CancellationToken cancellationToken)
    {
        var session = await http.SessionKeyAsync();
        if (session is null)
        {
            return NotSignedIn();
        }

        var subscription = await db.PushSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.SessionId == session, cancellationToken);
        if (subscription is null)
        {
            return NoSubscription();
        }

        var message = JsonSerializer.SerializeToUtf8Bytes(new { type = "test", locale = subscription.Locale });
        var target = new PushTarget(subscription.Id, subscription.Endpoint, subscription.P256dh, subscription.Auth, subscription.Origin);
        switch (await sender.SendAsync(target, message, cancellationToken))
        {
            case PushOutcome.Delivered:
                // The row may be gone by now (signed out, or subscribed again while the push service answered): then nothing
                // is written, and the notification still went.
                var deliveredAt = time.GetUtcNow();
                await db.PushSubscriptions.Where(s => s.Id == subscription.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastDeliveredAt, deliveredAt), cancellationToken);
                return Results.NoContent();
            case PushOutcome.Gone:
                await db.PushSubscriptions.Where(s => s.Id == subscription.Id).ExecuteDeleteAsync(cancellationToken);
                return NoSubscription();
            default:
                return ApiResults.Error(StatusCodes.Status502BadGateway, "push_failed");
        }
    }

    private static PushSubscriptionAnswer AnswerFor(PushSubscription subscription) =>
        new(subscription.Id, subscription.Endpoint, subscription.Locale, subscription.CreatedAt, subscription.LastDeliveredAt);

    private static byte[]? Decode(string? base64Url)
    {
        if (string.IsNullOrEmpty(base64Url) || base64Url.Length > 128)
        {
            return null;
        }

        try
        {
            return Base64Url.DecodeFromChars(base64Url);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>A language tag such as <c>nl</c> or <c>en-GB</c>: what the client's i18n uses.</summary>
    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{1,8}){0,3}$")]
    private static partial Regex LocalePattern();

    private static IResult Invalid(string field) => ApiResults.Error(StatusCodes.Status400BadRequest, "push_subscription_invalid", field);

    private static IResult NoSubscription() => ApiResults.Error(StatusCodes.Status404NotFound, "push_subscription_not_found");

    private static IResult NotSignedIn() => ApiResults.Error(StatusCodes.Status401Unauthorized, "not_authenticated");
}
