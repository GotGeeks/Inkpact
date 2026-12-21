using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Account;
using Inkpact.Api.Auth;
using Inkpact.Api.Push;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Push;

/// <summary>
/// A device that takes reminders (run 2.6, decision 5): the server's key, this session's subscription, the checks on what is
/// stored, the end of a subscription with its session, and the test notification through a fake push service.
/// </summary>
public class PushSubscriptionEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = MutableTimeProvider.Today(9);

    private readonly MutableTimeProvider _clock = new(Start);
    private readonly FakePushService _pushService = new();
    private readonly List<TestPushBrowser> _browsers = [];
    private string _connectionString = "";
    private InkpactFactory _factory = null!;
    private HttpClient _jos = null!;

    public async Task InitializeAsync()
    {
        _connectionString = await postgres.CreateMigratedDatabaseAsync();
        _factory = new InkpactFactory(_connectionString, time: _clock, pushService: _pushService);
        _jos = _factory.CreateHttpsClient();
        (await _jos.SetupAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    public async Task DisposeAsync()
    {
        _browsers.ForEach(b => b.Dispose());
        await _factory.DisposeAsync();
    }

    private TestPushBrowser Browser(string endpoint = "https://fcm.googleapis.com/fcm/send/device-1")
    {
        var browser = new TestPushBrowser(endpoint);
        _browsers.Add(browser);
        return browser;
    }

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private Task<List<PushSubscription>> SubscriptionsAsync() =>
        UseDbAsync(db => db.PushSubscriptions.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync());

    private async Task<HttpClient> SignInElsewhereAsync(string email = AuthTestExtensions.Email)
    {
        var client = _factory.CreateHttpsClient();
        (await client.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return client;
    }

    private async Task<Guid> AddUserAsync(string email) => await UseDbAsync(async db =>
    {
        var user = new User { Email = email, DisplayName = "Someone", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = Start };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    });

    private static async Task<PushSubscriptionAnswer> SubscribeAsync(HttpClient client, TestPushBrowser browser, string locale = "en")
    {
        var response = await client.PostJsonAsync("/api/push/subscriptions", browser.Subscription(locale));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PushSubscriptionAnswer>())!;
    }

    // ---- the key ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_public_key_is_made_once_and_stays_the_same_after_a_restart()
    {
        var first = (await _jos.GetFromJsonAsync<PushKeyAnswer>("/api/push/key"))!.PublicKey;
        var again = (await _jos.GetFromJsonAsync<PushKeyAnswer>("/api/push/key"))!.PublicKey;

        var key = Base64Url.DecodeFromChars(first);
        PushEncryption.IsPublicKey(key).ShouldBeTrue();
        again.ShouldBe(first);
        (await UseDbAsync(db => db.PushKeys.CountAsync())).ShouldBe(1);

        await using var restarted = new InkpactFactory(_connectionString, keysDirectory: _factory.KeysDirectory, pushService: _pushService);
        using var client = restarted.CreateHttpsClient();
        (await client.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<PushKeyAnswer>("/api/push/key"))!.PublicKey.ShouldBe(first);
    }

    [Fact]
    public async Task Signed_out_nothing_here_answers()
    {
        using var stranger = _factory.CreateHttpsClient();

        (await stranger.GetAsync("/api/push/key")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await stranger.GetAsync("/api/push/subscriptions/current")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await stranger.PostJsonAsync("/api/push/subscriptions", Browser().Subscription())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await stranger.PostJsonAsync("/api/push/test")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SubscriptionsAsync()).ShouldBeEmpty();
    }

    // ---- this session's subscription ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_subscription_is_stored_for_this_session_and_read_back()
    {
        (await _jos.GetAsync("/api/push/subscriptions/current")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var browser = Browser();

        var answer = await SubscribeAsync(_jos, browser, "nl");

        answer.Endpoint.ShouldBe(browser.Endpoint);
        answer.Locale.ShouldBe("nl");
        answer.CreatedAt.ShouldBe(Start);
        answer.LastDeliveredAt.ShouldBeNull();
        (await _jos.GetFromJsonAsync<PushSubscriptionAnswer>("/api/push/subscriptions/current")).ShouldBe(answer);

        var stored = (await SubscriptionsAsync()).ShouldHaveSingleItem();
        stored.P256dh.ShouldBe(browser.PublicKey);
        stored.Auth.ShouldBe(browser.AuthSecret);
        stored.Origin.ShouldBe("https://localhost");
        stored.SessionId.ShouldBe(await UseDbAsync(db => db.Sessions.Select(s => s.Id).SingleAsync()));
    }

    [Fact]
    public async Task Subscribing_again_replaces_this_sessions_subscription()
    {
        await SubscribeAsync(_jos, Browser());
        var renewed = Browser("https://fcm.googleapis.com/fcm/send/device-1-renewed");

        var answer = await SubscribeAsync(_jos, renewed);

        (await SubscriptionsAsync()).ShouldHaveSingleItem().Id.ShouldBe(answer.Id);
        answer.Endpoint.ShouldBe(renewed.Endpoint);
    }

    [Fact]
    public async Task The_same_browser_signed_in_as_someone_else_takes_its_subscription_along()
    {
        var browser = Browser();
        await SubscribeAsync(_jos, browser);
        await AddUserAsync("anne@example.com");
        using var anne = await SignInElsewhereAsync("anne@example.com");

        await SubscribeAsync(anne, browser);

        var stored = (await SubscriptionsAsync()).ShouldHaveSingleItem();
        stored.UserId.ShouldNotBe(await UseDbAsync(db => db.Users.Where(u => u.Email == AuthTestExtensions.Email).Select(u => u.Id).SingleAsync()));
        (await _jos.GetAsync("/api/push/subscriptions/current")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Each_session_of_a_person_has_its_own()
    {
        using var phone = await SignInElsewhereAsync();

        await SubscribeAsync(_jos, Browser());
        await SubscribeAsync(phone, Browser("https://web.push.apple.com/phone"));

        (await SubscriptionsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Turning_reminders_off_deletes_this_sessions_subscription_only()
    {
        using var phone = await SignInElsewhereAsync();
        await SubscribeAsync(_jos, Browser());
        var phones = await SubscribeAsync(phone, Browser("https://web.push.apple.com/phone"));

        (await _jos.DeleteJsonAsync("/api/push/subscriptions/current")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await _jos.DeleteJsonAsync("/api/push/subscriptions/current")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await SubscriptionsAsync()).ShouldHaveSingleItem().Id.ShouldBe(phones.Id);
    }

    [Fact]
    public async Task A_new_subscription_beyond_twenty_replaces_the_one_used_least_recently()
    {
        var clients = new List<HttpClient>();
        for (var i = 0; i < PushEndpoints.MaxPerUser; i++)
        {
            var client = await SignInElsewhereAsync();
            clients.Add(client);
            await SubscribeAsync(client, Browser($"https://fcm.googleapis.com/fcm/send/device-{i}"));
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        // The oldest took a message since, so the second oldest is the one used least recently.
        await UseDbAsync(db => db.PushSubscriptions.Where(s => s.Endpoint.EndsWith("/device-0")).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastDeliveredAt, Start.AddHours(1))));

        await SubscribeAsync(_jos, Browser("https://fcm.googleapis.com/fcm/send/device-new"));

        var endpoints = (await SubscriptionsAsync()).Select(s => s.Endpoint).ToList();
        endpoints.Count.ShouldBe(PushEndpoints.MaxPerUser);
        endpoints.ShouldContain("https://fcm.googleapis.com/fcm/send/device-0");
        endpoints.ShouldNotContain("https://fcm.googleapis.com/fcm/send/device-1");
        endpoints.ShouldContain("https://fcm.googleapis.com/fcm/send/device-new");
        clients.ForEach(c => c.Dispose());
    }

    // ---- what is refused -------------------------------------------------------------------------------------------------

    public static TheoryData<string> NotAllowed =>
    [
        "http://fcm.googleapis.com/fcm/send/x",
        "https://fcm.googleapis.com:8443/fcm/send/x",
        "https://evil.example/fcm/send/x",
        "https://fcm.googleapis.com.evil.example/x",
        "https://127.0.0.1/x",
        "https://localhost/x",
    ];

    [Theory]
    [MemberData(nameof(NotAllowed))]
    public async Task An_endpoint_off_the_list_is_refused(string endpoint)
    {
        var response = await _jos.PostJsonAsync("/api/push/subscriptions", Browser(endpoint).Subscription());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError("push_endpoint_not_allowed", "endpoint"));
        (await SubscriptionsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_host_added_to_the_list_is_allowed_and_the_defaults_are_then_not()
    {
        await using var factory = new InkpactFactory(
            await postgres.CreateMigratedDatabaseAsync(),
            settings: new Dictionary<string, string> { ["Push:AllowedHosts:0"] = "push.example.org" });
        using var client = await factory.SignedInClientAsync();

        (await client.PostJsonAsync("/api/push/subscriptions", Browser("https://push.example.org/device").Subscription())).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PostJsonAsync("/api/push/subscriptions", Browser().Subscription())).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    public static TheoryData<string, object> Invalid
    {
        get
        {
            using var browser = new TestPushBrowser();
            var p256dh = Base64Url.EncodeToString(browser.PublicKey);
            var auth = Base64Url.EncodeToString(browser.AuthSecret);
            var offCurve = browser.PublicKey.ToArray();
            offCurve[^1] ^= 0x01;
            const string endpoint = "https://fcm.googleapis.com/fcm/send/x";
            return new TheoryData<string, object>
            {
                { "endpoint", new { keys = new { p256dh, auth }, locale = "en" } },
                { "endpoint", new { endpoint = "", keys = new { p256dh, auth }, locale = "en" } },
                { "endpoint", new { endpoint = "/relative/path", keys = new { p256dh, auth }, locale = "en" } },
                // Parse as file URIs on every platform, so the check above is tested on Windows too.
                { "endpoint", new { endpoint = "file:///relative/path", keys = new { p256dh, auth }, locale = "en" } },
                { "endpoint", new { endpoint = @"\\server\share\x", keys = new { p256dh, auth }, locale = "en" } },
                { "endpoint", new { endpoint = endpoint + new string('x', PushEndpoints.MaxEndpointLength), keys = new { p256dh, auth }, locale = "en" } },
                { "keys", new { endpoint, locale = "en" } },
                { "keys", new { endpoint, keys = new { auth }, locale = "en" } },
                { "keys", new { endpoint, keys = new { p256dh = "not base64url!", auth }, locale = "en" } },
                { "keys", new { endpoint, keys = new { p256dh = p256dh[..40], auth }, locale = "en" } },
                { "keys", new { endpoint, keys = new { p256dh = Base64Url.EncodeToString(offCurve), auth }, locale = "en" } },
                { "keys", new { endpoint, keys = new { p256dh, auth = Base64Url.EncodeToString(new byte[15]) }, locale = "en" } },
                { "keys", new { endpoint, keys = new { p256dh, auth = Base64Url.EncodeToString(new byte[17]) }, locale = "en" } },
                { "locale", new { endpoint, keys = new { p256dh, auth } } },
                { "locale", new { endpoint, keys = new { p256dh, auth }, locale = "" } },
                { "locale", new { endpoint, keys = new { p256dh, auth }, locale = "nl NL" } },
                { "locale", new { endpoint, keys = new { p256dh, auth }, locale = new string('a', 40) } },
            };
        }
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task A_subscription_that_is_not_one_is_refused_with_the_field(string field, object body)
    {
        var response = await _jos.PostJsonAsync("/api/push/subscriptions", body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError("push_subscription_invalid", field));
        (await SubscriptionsAsync()).ShouldBeEmpty();
    }

    // ---- a subscription ends with its session ----------------------------------------------------------------------------

    [Fact]
    public async Task Signing_out_ends_the_devices_subscription()
    {
        await SubscribeAsync(_jos, Browser());

        (await _jos.PostJsonAsync("/api/auth/logout")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await SubscriptionsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_device_signed_out_from_another_loses_its_subscription()
    {
        using var phone = await SignInElsewhereAsync();
        await SubscribeAsync(phone, Browser("https://web.push.apple.com/phone"));
        var laptops = await SubscribeAsync(_jos, Browser());
        var sessions = (await _jos.GetFromJsonAsync<SessionList>("/api/account/sessions"))!;

        (await _jos.DeleteJsonAsync($"/api/account/sessions/{sessions.Sessions.Single(s => !s.Current).Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await SubscriptionsAsync()).ShouldHaveSingleItem().Id.ShouldBe(laptops.Id);
    }

    [Fact]
    public async Task Signing_out_the_other_devices_ends_their_subscriptions()
    {
        using var phone = await SignInElsewhereAsync();
        await SubscribeAsync(phone, Browser("https://web.push.apple.com/phone"));
        var laptops = await SubscribeAsync(_jos, Browser());

        (await _jos.PostJsonAsync("/api/account/sessions/sign-out-others")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await SubscriptionsAsync()).ShouldHaveSingleItem().Id.ShouldBe(laptops.Id);
    }

    [Fact]
    public async Task A_password_change_ends_the_other_devices_subscriptions()
    {
        using var phone = await SignInElsewhereAsync();
        await SubscribeAsync(phone, Browser("https://web.push.apple.com/phone"));
        var laptops = await SubscribeAsync(_jos, Browser());

        (await _jos.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = "a new passphrase here" }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await SubscriptionsAsync()).ShouldHaveSingleItem().Id.ShouldBe(laptops.Id);
    }

    [Fact]
    public async Task An_expired_session_takes_its_subscription_with_it()
    {
        await SubscribeAsync(_jos, Browser());
        _clock.Advance(AuthenticationSetup.SessionLifetime + TimeSpan.FromMinutes(1));

        (await _factory.Services.GetRequiredService<PostgresTicketStore>().DeleteExpiredAsync()).ShouldBe(1);

        (await SubscriptionsAsync()).ShouldBeEmpty();
    }

    // ---- the test notification -------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_test_notification_reaches_the_device_encrypted_and_signed()
    {
        var browser = Browser();
        await SubscribeAsync(_jos, browser, "nl");
        var key = (await _jos.GetFromJsonAsync<PushKeyAnswer>("/api/push/key"))!.PublicKey;
        _clock.Advance(TimeSpan.FromMinutes(5));

        (await _jos.PostJsonAsync("/api/push/test")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var request = _pushService.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.Uri.ShouldBe(new Uri(browser.Endpoint));
        request.Headers["Content-Encoding"].ShouldBe("aes128gcm");
        request.Headers["TTL"].ShouldBe("86400");
        request.Headers["Urgency"].ShouldBe("high");
        request.Headers["Authorization"].ShouldStartWith("vapid t=");
        request.Headers["Authorization"].ShouldEndWith($", k={key}");
        var message = JsonDocument.Parse(browser.Decrypt(request.Body)).RootElement;
        message.GetProperty("type").GetString().ShouldBe("test");
        message.GetProperty("locale").GetString().ShouldBe("nl");

        (await SubscriptionsAsync()).ShouldHaveSingleItem().LastDeliveredAt.ShouldBe(Start.AddMinutes(5));
    }

    [Fact]
    public async Task A_test_that_arrives_after_its_subscription_was_deleted_still_answers_that_it_went()
    {
        await SubscribeAsync(_jos, Browser());
        _pushService.Answer = _ =>
        {
            // Signed out from another device while the push service was answering.
            UseDbAsync(db => db.PushSubscriptions.ExecuteDeleteAsync()).GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.Created);
        };

        (await _jos.PostJsonAsync("/api/push/test")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await SubscriptionsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_a_subscription_there_is_nothing_to_test()
    {
        var response = await _jos.PostJsonAsync("/api/push/test");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("push_subscription_not_found");
        _pushService.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task A_subscription_the_push_service_no_longer_knows_is_deleted(HttpStatusCode status)
    {
        await SubscribeAsync(_jos, Browser());
        _pushService.Answer = _ => new HttpResponseMessage(status);

        var response = await _jos.PostJsonAsync("/api/push/test");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadErrorAsync()).Code.ShouldBe("push_subscription_not_found");
        (await SubscriptionsAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_test_the_push_service_does_not_take_says_so_and_keeps_the_subscription(HttpStatusCode status)
    {
        await SubscribeAsync(_jos, Browser());
        _pushService.Answer = _ => new HttpResponseMessage(status);

        var response = await _jos.PostJsonAsync("/api/push/test");

        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        (await response.ReadErrorAsync()).Code.ShouldBe("push_failed");
        (await SubscriptionsAsync()).ShouldHaveSingleItem().LastDeliveredAt.ShouldBeNull();
    }

    [Fact]
    public async Task Test_notifications_are_limited_per_person()
    {
        await SubscribeAsync(_jos, Browser());
        for (var i = 0; i < PushEndpoints.TestsPerMinute; i++)
        {
            (await _jos.PostJsonAsync("/api/push/test")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var refused = await _jos.PostJsonAsync("/api/push/test");

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await refused.ReadErrorAsync()).Code.ShouldBe("too_many_requests");
        _pushService.Requests.Count.ShouldBe(PushEndpoints.TestsPerMinute);
    }
}
