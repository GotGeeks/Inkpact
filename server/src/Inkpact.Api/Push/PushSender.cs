using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace Inkpact.Api.Push;

/// <summary>What became of one message to one subscription.</summary>
public enum PushOutcome
{
    /// <summary>The push service took it (2xx).</summary>
    Delivered,

    /// <summary>The subscription is no more (404 or 410): the browser dropped it, and it is deleted.</summary>
    Gone,

    /// <summary>Refused for good (another 4xx, a redirect, or an endpoint no longer allowed): this message is not sent again.</summary>
    Rejected,

    /// <summary>Not now (429, 5xx, a timeout or no connection): the same message may be tried again later.</summary>
    Retry,
}

/// <summary>A subscription as the sender needs it.</summary>
public sealed record PushTarget(Guid Id, string Endpoint, byte[] P256dh, byte[] Auth, string Origin);

/// <summary>
/// Sends one encrypted message to one browser's push service (RFC 8030), signed with the server's VAPID key (RFC 8292). These
/// are the server's only requests to other hosts: they go through <see cref="ClientName"/>, which follows no redirect and
/// gives up after <see cref="Timeout"/>. The log names the subscription's id, the push service's host and the answer, never
/// the endpoint, which is a secret token.
/// </summary>
public sealed class PushSender(
    IHttpClientFactory clients, PushKeyStore keys, PushOptions options, TimeProvider time, ILogger<PushSender> logger)
{
    public const string ClientName = "push";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>How long a push service keeps a message for a device that is off: a reminder a day late is still worth it.</summary>
    public static readonly TimeSpan TimeToLive = TimeSpan.FromHours(24);

    /// <summary>How long a VAPID token counts (RFC 8292 allows at most 24 hours).</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(12);

    /// <summary>A token is made again when less than this is left of it, so none expires on its way.</summary>
    private static readonly TimeSpan TokenMargin = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(string Audience, string Subject), (string Token, DateTimeOffset Expires)> _tokens = new();

    public async Task<PushOutcome> SendAsync(PushTarget target, ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(target.Endpoint, UriKind.Absolute, out var endpoint) || !options.IsAllowed(endpoint))
        {
            // Stored under another list of hosts: not sent to now that its host is not on it.
            logger.LogWarning("Push to subscription {SubscriptionId} not sent: its push service is not on the list of allowed hosts", target.Id);
            return PushOutcome.Rejected;
        }

        var key = await keys.GetAsync(cancellationToken);
        var audience = endpoint.GetLeftPart(UriPartial.Authority);
        var token = TokenFor(key, audience, options.Subject ?? target.Origin);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(PushEncryption.Encrypt(message.Span, target.P256dh, target.Auth)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.Add("TTL", ((int)TimeToLive.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("Urgency", "high");
        request.Headers.Authorization = new AuthenticationHeaderValue("vapid", $"t={token}, k={key.PublicKeyText}");

        var started = Stopwatch.GetTimestamp();
        try
        {
            using var response = await clients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var outcome = Classify(response.StatusCode);
            logger.Log(
                outcome == PushOutcome.Delivered ? LogLevel.Information : LogLevel.Warning,
                "Push to subscription {SubscriptionId} at {PushHost}: {StatusCode}, {Outcome} in {ElapsedMs} ms",
                target.Id, endpoint.IdnHost, (int)response.StatusCode, outcome, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return outcome;
        }
        catch (Exception exception) when (exception is HttpRequestException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // No connection, or no answer within the timeout. The exception's message may quote the address: only its type.
            logger.LogWarning(
                "Push to subscription {SubscriptionId} at {PushHost} failed ({Error}) after {ElapsedMs} ms",
                target.Id, endpoint.IdnHost, exception.GetType().Name, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return PushOutcome.Retry;
        }
    }

    internal static PushOutcome Classify(HttpStatusCode status) => (int)status switch
    {
        >= 200 and < 300 => PushOutcome.Delivered,
        404 or 410 => PushOutcome.Gone,
        408 or 429 or >= 500 => PushOutcome.Retry,
        _ => PushOutcome.Rejected,
    };

    private string TokenFor(VapidKey key, string audience, string subject)
    {
        var now = time.GetUtcNow();
        if (_tokens.TryGetValue((audience, subject), out var cached) && cached.Expires - now > TokenMargin)
        {
            return cached.Token;
        }

        var expires = now + TokenLifetime;
        var token = key.CreateToken(audience, subject, expires);
        _tokens[(audience, subject)] = (token, expires);
        return token;
    }
}
