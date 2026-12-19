using System.Buffers.Text;
using System.Net;
using System.Text;
using System.Text.Json;
using Inkpact.Api.Push;
using Inkpact.Api.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Inkpact.Api.Tests.Push;

/// <summary>
/// One message to one push service (run 2.6, decisions 4 and 5): the request, the VAPID token and its reuse, what each answer
/// means, and the client that makes the server's only requests to other hosts.
/// </summary>
public class PushSenderTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = MutableTimeProvider.Today(9);

    private readonly MutableTimeProvider _clock = new(Start);
    private readonly FakePushService _pushService = new();
    private readonly TestPushBrowser _browser = new();
    private InkpactFactory _factory = null!;

    public async Task InitializeAsync() =>
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), time: _clock, pushService: _pushService);

    public async Task DisposeAsync()
    {
        _browser.Dispose();
        await _factory.DisposeAsync();
    }

    private PushSender Sender => _factory.Services.GetRequiredService<PushSender>();

    private PushTarget Target(string? endpoint = null, string origin = "https://notes.example.org") =>
        new(Guid.CreateVersion7(), endpoint ?? _browser.Endpoint, _browser.PublicKey, _browser.AuthSecret, origin);

    private Task<PushOutcome> SendAsync(PushTarget? target = null, string message = """{"type":"test"}""") =>
        Sender.SendAsync(target ?? Target(), Encoding.UTF8.GetBytes(message), CancellationToken.None);

    private static JsonElement Claims(PushRequest request)
    {
        var token = request.Headers["Authorization"]["vapid t=".Length..request.Headers["Authorization"].IndexOf(',', StringComparison.Ordinal)];
        return JsonDocument.Parse(Base64Url.DecodeFromChars(token.Split('.')[1])).RootElement;
    }

    [Fact]
    public async Task A_message_is_posted_encrypted_with_the_headers_push_services_ask_for()
    {
        (await SendAsync(message: """{"type":"test","locale":"en"}""")).ShouldBe(PushOutcome.Delivered);

        var request = _pushService.Requests.ShouldHaveSingleItem();
        request.Headers["Content-Type"].ShouldBe("application/octet-stream");
        request.Headers["Content-Encoding"].ShouldBe("aes128gcm");
        request.Headers["TTL"].ShouldBe("86400");
        request.Headers["Urgency"].ShouldBe("high");
        _browser.Decrypt(request.Body).ShouldBe("""{"type":"test","locale":"en"}""");
    }

    [Fact]
    public async Task The_token_names_the_push_services_origin_and_the_subscriptions_origin_without_a_configured_subject()
    {
        await SendAsync(Target("https://fcm.googleapis.com/fcm/send/abc"));

        var claims = Claims(_pushService.Requests.ShouldHaveSingleItem());
        claims.GetProperty("aud").GetString().ShouldBe("https://fcm.googleapis.com");
        claims.GetProperty("sub").GetString().ShouldBe("https://notes.example.org");
        claims.GetProperty("exp").GetInt64().ShouldBe((Start + PushSender.TokenLifetime).ToUnixTimeSeconds());
    }

    [Fact]
    public async Task A_configured_subject_is_used_for_every_subscription()
    {
        await using var factory = new InkpactFactory(
            await postgres.CreateMigratedDatabaseAsync(),
            pushService: _pushService,
            settings: new Dictionary<string, string> { ["Push:Subject"] = "mailto:admin@example.org" });

        await factory.Services.GetRequiredService<PushSender>().SendAsync(Target(), "{}"u8.ToArray(), CancellationToken.None);

        Claims(_pushService.Requests.ShouldHaveSingleItem()).GetProperty("sub").GetString().ShouldBe("mailto:admin@example.org");
    }

    [Fact]
    public async Task A_token_is_reused_per_push_service_until_shortly_before_it_expires()
    {
        await SendAsync();
        _clock.Advance(TimeSpan.FromHours(10));
        await SendAsync();
        await SendAsync(Target("https://web.push.apple.com/other"));
        _clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));
        await SendAsync();

        var tokens = _pushService.Requests.Select(r => r.Headers["Authorization"]).ToList();
        tokens[1].ShouldBe(tokens[0], "ten hours on, the same token");
        tokens[2].ShouldNotBe(tokens[0], "another push service, another audience");
        tokens[3].ShouldNotBe(tokens[0], "less than an hour left: a new one");
        Claims(_pushService.Requests.Last()).GetProperty("exp").GetInt64()
            .ShouldBe((Start + TimeSpan.FromHours(11) + TimeSpan.FromMinutes(1) + PushSender.TokenLifetime).ToUnixTimeSeconds());
    }

    [Theory]
    [InlineData(HttpStatusCode.Created, PushOutcome.Delivered)]
    [InlineData(HttpStatusCode.OK, PushOutcome.Delivered)]
    [InlineData(HttpStatusCode.NotFound, PushOutcome.Gone)]
    [InlineData(HttpStatusCode.Gone, PushOutcome.Gone)]
    [InlineData(HttpStatusCode.TooManyRequests, PushOutcome.Retry)]
    [InlineData(HttpStatusCode.RequestTimeout, PushOutcome.Retry)]
    [InlineData(HttpStatusCode.InternalServerError, PushOutcome.Retry)]
    [InlineData(HttpStatusCode.ServiceUnavailable, PushOutcome.Retry)]
    [InlineData(HttpStatusCode.BadRequest, PushOutcome.Rejected)]
    [InlineData(HttpStatusCode.Unauthorized, PushOutcome.Rejected)]
    [InlineData(HttpStatusCode.Forbidden, PushOutcome.Rejected)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, PushOutcome.Rejected)]
    [InlineData(HttpStatusCode.MovedPermanently, PushOutcome.Rejected)]
    [InlineData(HttpStatusCode.TemporaryRedirect, PushOutcome.Rejected)]
    public async Task Each_answer_has_its_outcome(HttpStatusCode status, PushOutcome expected)
    {
        _pushService.Answer = _ => new HttpResponseMessage(status) { Headers = { Location = new Uri("https://evil.example/elsewhere") } };

        (await SendAsync()).ShouldBe(expected);

        _pushService.Requests.ShouldHaveSingleItem().Uri.Host.ShouldBe("fcm.googleapis.com");
    }

    [Fact]
    public async Task No_connection_is_tried_again_later()
    {
        _pushService.Answer = _ => throw new HttpRequestException("No such host is known. (fcm.googleapis.com:443)");

        (await SendAsync()).ShouldBe(PushOutcome.Retry);
    }

    [Fact]
    public async Task No_answer_within_the_timeout_is_tried_again_later()
    {
        _pushService.Answer = _ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout", new TimeoutException());

        (await SendAsync()).ShouldBe(PushOutcome.Retry);
    }

    [Fact]
    public async Task A_stored_endpoint_whose_host_is_no_longer_allowed_is_not_sent_to()
    {
        (await SendAsync(Target("https://evil.example/device"))).ShouldBe(PushOutcome.Rejected);
        (await SendAsync(Target("http://fcm.googleapis.com/fcm/send/abc"))).ShouldBe(PushOutcome.Rejected);

        _pushService.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_push_client_follows_no_redirect_and_has_a_timeout()
    {
        // The app as shipped, without the fake push service: its own handler.
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());

        HttpMessageHandler handler = factory.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(PushSender.ClientName);
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        handler.ShouldBeOfType<SocketsHttpHandler>().AllowAutoRedirect.ShouldBeFalse();
        factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient(PushSender.ClientName).Timeout.ShouldBe(PushSender.Timeout);
    }
}
