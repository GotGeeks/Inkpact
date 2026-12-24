using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Mail;
using Inkpact.Api.Security;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Mail;

/// <summary>
/// A forgotten password (run 2.10): the mail with a link, which says nothing to whoever asks and goes only to the mailbox of an
/// account, and the new password that is chosen with it, which ends everything the old one opened.
/// </summary>
public class PasswordResetTests(PostgresFixture postgres) : MailTestBase(postgres)
{
    private const string NewPassword = "a whole new passphrase";

    private HttpClient Stranger() => Factory.CreateClient();

    private Task<HttpResponseMessage> AskAsync(string? email, string? language = "en", HttpClient? by = null) =>
        (by ?? Stranger()).PostJsonAsync("/api/auth/password-reset", new { email, language });

    private Task<HttpResponseMessage> CompleteAsync(string? token, string? password = NewPassword, string? language = "en", HttpClient? by = null) =>
        (by ?? Stranger()).PostJsonAsync("/api/auth/password-reset/complete", new { token, password, language });

    private static Task RefusedAsync(Task<HttpResponseMessage> request) =>
        ExpectAsync(request, HttpStatusCode.NotFound, "password_reset_not_found");

    private static async Task DoneAsync(Task<HttpResponseMessage> request) => (await request).StatusCode.ShouldBe(HttpStatusCode.NoContent);

    private async Task<string> TokenForAsync(string email)
    {
        await DoneAsync(AskAsync(email));
        return TokenIn((await DeliverAsync()).ShouldHaveSingleItem());
    }

    private Task<HttpResponseMessage> LogInAsync(string email, string password) => Stranger().LoginAsync(email, password);

    // ---- from the first question to signing in again ------------------------------------------------------------------------

    [Fact]
    public async Task Whoever_forgot_their_password_chooses_a_new_one_with_the_link_in_the_mail()
    {
        await AddRobinAsync();
        var phone = await Robin.User.LogInAgainAsync(Robin.Email);
        await using var socket = await phone.ConnectAsync();
        (await LogInAsync(Robin.Email, "not the password")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await DoneAsync(AskAsync($"  {Robin.Email.ToUpperInvariant()} "));
        var mail = (await DeliverAsync()).ShouldHaveSingleItem();

        mail.To.ShouldBe([Robin.Email]);
        mail.Message.Subject.ShouldBe("A new password for Inkpact");
        mail.Text.ShouldStartWith($"Hello Robin,\n\nSomeone asked for a new password for the account {Robin.Email} on {PublicUrl}.\n\n");
        var token = TokenIn(mail);
        // Asking alone changes nothing.
        (await phone.Http.GetStateAsync()).User.ShouldNotBeNull();

        await DoneAsync(CompleteAsync(token));

        (await phone.Http.GetStateAsync()).User.ShouldBeNull();
        (await Robin.User.Http.GetStateAsync()).User.ShouldBeNull();
        await socket.ExpectCloseAsync();
        (await UseDbAsync(db => db.LoginThrottles.CountAsync())).ShouldBe(0);
        (await LogInAsync(Robin.Email, AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await LogInAsync(Robin.Email, NewPassword)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Jos.Http.GetStateAsync()).User.ShouldNotBeNull("nobody else is signed out");
    }

    [Fact]
    public async Task The_link_itself_signs_nobody_in()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        var browser = Stranger();

        var response = await CompleteAsync(token, by: browser);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await browser.GetStateAsync()).User.ShouldBeNull();
        (await UseDbAsync(db => db.Sessions.CountAsync(s => s.UserId == Robin.Id))).ShouldBe(0);
    }

    [Fact]
    public async Task The_database_has_the_hash_of_the_token_only_and_the_log_says_who_asked()
    {
        await AddRobinAsync();
        var browser = Stranger();
        browser.DefaultRequestHeaders.UserAgent.ParseAdd("Phone/1.0");
        await DoneAsync(AskAsync(Robin.Email, by: browser));
        var askedAt = Time.GetUtcNow();
        Time.Advance(TimeSpan.FromSeconds(30));

        var token = TokenIn((await DeliverAsync()).Single());

        var row = await UseDbAsync(db => db.PasswordResets.SingleAsync());
        (row.UserId, row.TokenHash.SequenceEqual(HashOf(token))).ShouldBe((Robin.Id, true));
        (row.ExpiresAt - row.CreatedAt).ShouldBe(TimeSpan.FromHours(1));
        var asked = (await EventsAsync(AuditEventTypes.PasswordResetAsked)).ShouldHaveSingleItem();
        (asked.UserId, asked.Email, asked.UserAgent).ShouldBe((Robin.Id, null, "Phone/1.0"));
        asked.OccurredAt.ShouldBe(askedAt, TimeSpan.FromMilliseconds(1));

        await DoneAsync(CompleteAsync(token));
        (await EventsAsync(AuditEventTypes.PasswordResetCompleted)).ShouldHaveSingleItem().UserId.ShouldBe(Robin.Id);
    }

    [Fact]
    public async Task A_mail_says_that_the_password_was_changed()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        await DoneAsync(CompleteAsync(token, language: "nl"));

        var mail = (await DeliverAsync()).ShouldHaveSingleItem();

        mail.To.ShouldBe([Robin.Email]);
        mail.Message.Subject.ShouldBe("Je wachtwoord voor Inkpact is gewijzigd");
        mail.Text.ShouldContain($"Het wachtwoord van het account {Robin.Email} op {PublicUrl} is gewijzigd.");
        mail.Text.ShouldNotContain("#");
    }

    [Fact]
    public async Task Someone_who_only_signs_in_with_the_provider_gets_a_first_password()
    {
        await AddRobinAsync();
        await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set
            .SetProperty(u => u.PasswordHash, (string?)null).SetProperty(u => u.OidcIssuer, "https://auth.example.org").SetProperty(u => u.OidcSubject, "robin")));

        await DoneAsync(CompleteAsync(await TokenForAsync(Robin.Email)));

        (await LogInAsync(Robin.Email, NewPassword)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).Select(u => u.OidcSubject).SingleAsync())).ShouldBe("robin");
    }

    [Fact]
    public async Task The_mail_is_in_the_persons_own_language_where_that_is_known()
    {
        await AddRobinAsync();
        await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.Locale, "nl")));

        await DoneAsync(AskAsync(Robin.Email));

        (await DeliverAsync()).ShouldHaveSingleItem().Message.Subject.ShouldBe("Een nieuw wachtwoord voor Inkpact");
    }

    // ---- what a stranger learns ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_answer_is_the_same_whether_or_not_there_is_an_account()
    {
        await AddRobinAsync();
        var blocked = await PersonAsync("Blocked");
        await BlockAsync(blocked.Id);
        var noPassword = await PersonAsync("Provider");
        await UseDbAsync(db => db.Users.Where(u => u.Id == noPassword.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, (string?)null)));
        await TokenForAsync(Robin.Email);

        var answers = new List<string>();
        // Robin had a mail a moment ago, so gets none now.
        foreach (var email in new[] { Robin.Email, blocked.Email, noPassword.Email, "nobody@example.com" })
        {
            var before = Queue.Count;
            var response = await AskAsync(email);
            answers.Add($"{response.StatusCode} {string.Join(",", response.Headers.Select(h => h.Key).Order())} {await response.Content.ReadAsStringAsync()}");
            // Nothing was looked up yet: one question more in the queue, whoever it is about.
            Queue.Count.ShouldBe(before + 1);
        }

        answers.Distinct().ShouldHaveSingleItem().ShouldStartWith("NoContent");
        (await UseDbAsync(db => db.PasswordResets.CountAsync())).ShouldBe(1);
        (await DeliverAsync()).SelectMany(m => m.To).ShouldBe([noPassword.Email]);
        (await UseDbAsync(db => db.AuditEvents.CountAsync(e => e.Email == "nobody@example.com"))).ShouldBe(0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("robin")]
    [InlineData("robin@example.com, eve@example.com")]
    [InlineData("robin@example.com\r\nBcc: eve@example.com")]
    public async Task Something_that_is_no_address_is_refused_as_such(string? email)
    {
        await ExpectAsync(AskAsync(email), HttpStatusCode.BadRequest, "email_invalid");

        Queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task No_request_decides_where_the_link_leads()
    {
        await AddRobinAsync();
        var client = Stranger();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password-reset") { Content = JsonContent.Create(new { email = Robin.Email, language = "en" }) };
        request.Headers.Add(CsrfProtection.HeaderName, (await client.GetStateAsync()).CsrfToken);
        request.Headers.Host = "evil.example.net";
        request.Headers.Add("X-Forwarded-Host", "evil.example.net");
        request.Headers.Add("X-Forwarded-Proto", "ftp");
        request.Headers.Add("X-Forwarded-Prefix", "/evil");
        request.Headers.Add("Forwarded", "host=evil.example.net");
        (await client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var mail = (await DeliverAsync()).ShouldHaveSingleItem();

        TokenIn(mail).Length.ShouldBe(43);
        mail.Raw.ShouldNotContain("evil");
    }

    // ---- turned off ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_a_mail_server_there_is_no_reset_and_the_login_page_knows()
    {
        (await Jos.Http.GetStateAsync()).PasswordReset.ShouldBeTrue();
        await using var factory = new InkpactFactory(Factory.ConnectionString, time: Time);
        var browser = factory.CreateClient();

        (await browser.GetStateAsync()).PasswordReset.ShouldBeFalse();
        await ExpectAsync(AskAsync(AuthTestExtensions.Email, by: browser), HttpStatusCode.Conflict, "mail_off");
        await ExpectAsync(CompleteAsync("x", by: browser), HttpStatusCode.Conflict, "mail_off");

        // And a password still changes, without a mail about it.
        (await browser.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await DoneAsync(browser.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = NewPassword }));
        factory.Services.GetRequiredService<MailQueue>().Count.ShouldBe(0);
    }

    [Fact]
    public async Task With_passwords_turned_off_there_is_none_either()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        await using var factory = new InkpactFactory(Factory.ConnectionString, time: Time, settings: new Dictionary<string, string>(Settings!)
        {
            ["Auth:PasswordLogin"] = "false",
            ["Oidc:Authority"] = "http://127.0.0.1:9/",
            ["Oidc:ClientId"] = "id",
            ["Oidc:ClientSecret"] = "secret",
        });
        var browser = factory.CreateClient();
        var before = await HashOfAsync(Robin.Id);

        (await browser.GetStateAsync()).PasswordReset.ShouldBeFalse();
        await ExpectAsync(AskAsync(Robin.Email, by: browser), HttpStatusCode.Forbidden, "password_login_off");
        await ExpectAsync(CompleteAsync(token, by: browser), HttpStatusCode.Forbidden, "password_login_off");
        (await HashOfAsync(Robin.Id)).ShouldBe(before);
    }

    // ---- the link --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_link_works_once()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        await DoneAsync(CompleteAsync(token));

        await RefusedAsync(CompleteAsync(token, "yet another passphrase"));

        (await LogInAsync(Robin.Email, NewPassword)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_link_works_for_an_hour()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        Time.Advance(TimeSpan.FromMinutes(59));
        await ExpectAsync(CompleteAsync(token, "short"), HttpStatusCode.BadRequest, "password_too_short");
        Time.Advance(TimeSpan.FromMinutes(1));

        await RefusedAsync(CompleteAsync(token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a token")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAA")]
    public async Task Something_else_is_no_link(string? token)
    {
        await RefusedAsync(CompleteAsync(token));
        // And says so before it says anything about the password.
        await RefusedAsync(CompleteAsync(token, "short"));
    }

    [Theory]
    [InlineData("short", "password_too_short")]
    [InlineData(null, "password_too_short")]
    [InlineData("the address", "password_same_as_email")]
    public async Task A_password_against_the_rules_leaves_the_link_as_it_is(string? password, string code)
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        var before = await HashOfAsync(Robin.Id);

        await ExpectAsync(CompleteAsync(token, password == "the address" ? Robin.Email : password), HttpStatusCode.BadRequest, code);

        (await HashOfAsync(Robin.Id)).ShouldBe(before);
        await DoneAsync(CompleteAsync(token));
    }

    [Fact]
    public async Task Using_one_link_or_changing_the_password_ends_the_others()
    {
        await AddRobinAsync();
        var first = await TokenForAsync(Robin.Email);
        Time.Advance(TimeSpan.FromMinutes(6));
        var second = await TokenForAsync(Robin.Email);
        var josToken = await TokenForAsync(AuthTestExtensions.Email);

        await DoneAsync(CompleteAsync(second));
        await RefusedAsync(CompleteAsync(first));
        (await OpenResetsAsync(Jos.UserId)).ShouldBe(1, "somebody else's link stays");

        // The same after a change under Settings.
        await DoneAsync(Jos.Http.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = NewPassword }));
        await RefusedAsync(CompleteAsync(josToken));
    }

    [Fact]
    public async Task The_link_of_a_blocked_account_does_not_work()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        var before = await HashOfAsync(Robin.Id);
        await BlockAsync(Robin.Id);

        await RefusedAsync(CompleteAsync(token));

        (await HashOfAsync(Robin.Id)).ShouldBe(before);
        await BlockAsync(Robin.Id, blocked: false);
        await DoneAsync(CompleteAsync(token));
    }

    [Fact]
    public async Task Deleting_an_account_takes_its_links_along()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        (await Jos.Http.DeleteJsonAsync($"/api/admin/people/{Robin.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await RefusedAsync(CompleteAsync(token));
        (await UseDbAsync(db => db.PasswordResets.CountAsync())).ShouldBe(0);
    }

    // ---- two things at once ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Of_many_who_use_links_of_one_account_at_once_one_wins()
    {
        await AddRobinAsync();
        var first = await TokenForAsync(Robin.Email);
        Time.Advance(TimeSpan.FromMinutes(6));
        var second = await TokenForAsync(Robin.Email);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => CompleteAsync(i % 2 == 0 ? first : second, $"passphrase number {i}")));

        var winner = answers.Select((answer, i) => (answer.StatusCode, i)).Where(a => a.StatusCode == HttpStatusCode.NoContent).ShouldHaveSingleItem().i;
        answers.Count(a => a.StatusCode == HttpStatusCode.NotFound).ShouldBe(7);
        (await LogInAsync(Robin.Email, $"passphrase number {winner}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await EventsAsync(AuditEventTypes.PasswordResetCompleted)).Count.ShouldBe(1);
    }

    /// <summary>Does something to Robin's account in a transaction, and commits only when the reset waits for it.</summary>
    private async Task<HttpResponseMessage> CompleteWhileAsync(string token, Func<InkpactDbContext, Task> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await action(db);
        var complete = CompleteAsync(token);
        await LockWaits.UntilSomethingWaitsAsync(Factory.ConnectionString, complete);
        await transaction.CommitAsync();
        return await complete;
    }

    [Fact]
    public async Task A_link_that_is_ended_while_it_is_used_changes_nothing()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);

        // As a change of the password does it: the account first, then the links.
        var response = await CompleteWhileAsync(token, async db =>
        {
            await db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, "changed meanwhile"));
            await PasswordResets.EndAllAsync(db, Robin.Id, Time.GetUtcNow(), CancellationToken.None);
        });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await HashOfAsync(Robin.Id)).ShouldBe("changed meanwhile");
        (await Robin.User.Http.GetStateAsync()).User.ShouldNotBeNull("nothing of it is done");
        (await EventsAsync(AuditEventTypes.PasswordResetCompleted)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_account_that_is_blocked_while_the_link_is_used_keeps_its_password()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        var before = await HashOfAsync(Robin.Id);

        var response = await CompleteWhileAsync(token, db =>
            db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, Time.GetUtcNow())));

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await HashOfAsync(Robin.Id)).ShouldBe(before);
    }

    [Fact]
    public async Task A_login_under_way_with_the_old_password_keeps_no_session()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);

        // As a login does it: it holds the account while it stores its session.
        var response = await CompleteWhileAsync(token, async db =>
        {
            await db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, u => u.PasswordHash));
            db.Sessions.Add(new Session
            {
                Id = "just now",
                UserId = Robin.Id,
                Ticket = [1],
                CreatedAt = Time.GetUtcNow(),
                LastSeenAt = Time.GetUtcNow(),
                ExpiresAt = Time.GetUtcNow().AddDays(1),
            });
            await db.SaveChangesAsync();
        });

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await UseDbAsync(db => db.Sessions.CountAsync(s => s.UserId == Robin.Id))).ShouldBe(0);
    }

    [Fact]
    public async Task A_login_that_checked_the_old_password_before_the_reset_is_refused()
    {
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        var hasher = new CountingHasher();
        await using var factory = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IPasswordHasher>(hasher)));
        var client = factory.CreateClient();
        hasher.AfterVerify = async () =>
        {
            hasher.AfterVerify = null;
            await DoneAsync(CompleteAsync(token));
        };

        (await client.LoginAsync(Robin.Email)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await UseDbAsync(db => db.Sessions.CountAsync(s => s.UserId == Robin.Id))).ShouldBe(0);
    }

    // ---- the limits ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_mailbox_has_five_minutes_rest_and_gets_five_a_day()
    {
        await AddRobinAsync();
        async Task<int> AskedAgainAsync()
        {
            await DoneAsync(AskAsync(Robin.Email));
            return (await DeliverAsync()).Count;
        }

        (await AskedAgainAsync()).ShouldBe(1);
        Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        (await AskedAgainAsync()).ShouldBe(0);
        for (var i = 2; i <= 5; i++)
        {
            Time.Advance(TimeSpan.FromMinutes(5));
            (await AskedAgainAsync()).ShouldBe(1, $"mail {i}");
        }

        Time.Advance(TimeSpan.FromHours(20));
        (await AskedAgainAsync()).ShouldBe(0);
        await DoneAsync(AskAsync(AuthTestExtensions.Email));
        (await DeliverAsync()).Count.ShouldBe(1, "somebody else has their own five");

        // A day after the first of the five there is room for one again.
        Time.Advance(TimeSpan.FromHours(4) - TimeSpan.FromMinutes(20));
        (await AskedAgainAsync()).ShouldBe(1);
        (await AskedAgainAsync()).ShouldBe(0);
        (await UseDbAsync(db => db.PasswordResets.CountAsync(r => r.UserId == Robin.Id))).ShouldBe(5, "older ones are not kept");
    }

    [Fact]
    public async Task One_address_may_ask_so_often_which_does_not_count_as_logins()
    {
        await using var factory = new InkpactFactory(Factory.ConnectionString, time: Time, settings: Settings, perAddressPerMinute: 3);
        var browser = factory.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            await DoneAsync(AskAsync($"nobody{i}@example.com", by: browser));
        }

        var refused = await AskAsync("nobody@example.com", by: browser);

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await refused.ReadErrorAsync()).Code.ShouldBe("too_many_requests");
        (await CompleteAsync("x", by: browser)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await browser.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Without_the_token_of_the_page_nothing_is_asked()
    {
        await AddRobinAsync();
        var client = Stranger();

        (await client.PostJsonWithoutTokenAsync("/api/auth/password-reset", new { email = Robin.Email })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostJsonWithoutTokenAsync("/api/auth/password-reset/complete", new { token = "x" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        Queue.Count.ShouldBe(0);
    }

    // ---- by the administrator ------------------------------------------------------------------------------------------------

    private Task<HttpResponseMessage> SendToAsync(string userId, string language = "en") =>
        Jos.Http.PostJsonAsync($"/api/admin/people/{userId}/password-reset", new { language });

    [Fact]
    public async Task The_administrator_has_a_link_sent_to_someone_and_does_not_see_it()
    {
        await AddRobinAsync();

        var response = await SendToAsync(Robin.Id.ToString(), "nl");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await response.Content.ReadAsStringAsync()).ShouldBeEmpty();
        var mail = (await DeliverAsync()).ShouldHaveSingleItem();
        mail.To.ShouldBe([Robin.Email]);
        mail.Text.ShouldContain($"De beheerder van {PublicUrl} liet je deze mail sturen");
        (await EventsAsync(AuditEventTypes.PasswordResetSent)).ShouldHaveSingleItem().UserId.ShouldBe(Robin.Id);
        (await EventsAsync(AuditEventTypes.PasswordResetAsked)).ShouldBeEmpty();
        await DoneAsync(CompleteAsync(TokenIn(mail)));
    }

    [Fact]
    public async Task A_stranger_who_uses_up_the_limit_does_not_keep_the_administrator_from_helping()
    {
        await AddRobinAsync();
        for (var i = 0; i < 6; i++)
        {
            await DoneAsync(AskAsync(Robin.Email));
            await DeliverAsync();
            Time.Advance(TimeSpan.FromMinutes(5));
        }

        await DoneAsync(SendToAsync(Robin.Id.ToString()));

        (await DeliverAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_administrator_is_told_when_there_is_nobody_to_send_it_to()
    {
        await AddRobinAsync();
        await BlockAsync(Robin.Id);

        await ExpectAsync(SendToAsync(Robin.Id.ToString()), HttpStatusCode.Conflict, "account_is_blocked");
        await ExpectAsync(SendToAsync(Guid.NewGuid().ToString()), HttpStatusCode.NotFound, "account_not_found");
        await ExpectAsync(SendToAsync("robin"), HttpStatusCode.NotFound, "account_not_found");
        Queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Strangers_leave_room_in_the_queue_for_the_administrator()
    {
        await AddRobinAsync();
        for (var i = 0; i < MailQueue.MaxWaitingForStrangers + 5; i++)
        {
            await DoneAsync(AskAsync($"nobody{i}@example.com"));
        }

        Queue.Count.ShouldBe(MailQueue.MaxWaitingForStrangers);
        await DoneAsync(SendToAsync(Robin.Id.ToString()));
        (await DeliverAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Only_a_mail_that_someone_asked_for_and_that_went_out_counts()
    {
        await AddRobinAsync();
        async Task<int> AskedAsync()
        {
            await DoneAsync(AskAsync(Robin.Email));
            return (await DeliverAsync()).Count;
        }

        // A wrong setting for an hour: six that were given up at once.
        Server.SenderAnswer = "550 not for you";
        for (var i = 0; i < 6; i++)
        {
            (await AskedAsync()).ShouldBe(0);
        }

        Server.SenderAnswer = null;
        await DoneAsync(SendToAsync(Robin.Id.ToString()));
        (await DeliverAsync()).Count.ShouldBe(1);

        (await AskedAsync()).ShouldBe(1);
        (await AskedAsync()).ShouldBe(0, "that one did go out");
    }

    [Fact]
    public async Task While_a_mail_waits_no_second_one_is_made_until_its_link_is_ended_or_the_app_starts_again()
    {
        await AddRobinAsync();
        async Task<int> LinksAfterAskingAsync(MailQueue queue, HttpClient by)
        {
            await DoneAsync(AskAsync(Robin.Email, by: by));
            await queue.SendDueAsync();
            return await UseDbAsync(db => db.PasswordResets.CountAsync());
        }

        Server.Greeting = "421 not now";
        (await LinksAfterAskingAsync(Queue, Stranger())).ShouldBe(1);
        (await LinksAfterAskingAsync(Queue, Stranger())).ShouldBe(1);
        await UseDbAsync(async db =>
        {
            await PasswordResets.EndAllAsync(db, Robin.Id, Time.GetUtcNow(), CancellationToken.None);
            return 0;
        });
        (await LinksAfterAskingAsync(Queue, Stranger())).ShouldBe(2);

        // A restart loses what waits, and asking again has to help at once.
        await using var restarted = new InkpactFactory(Factory.ConnectionString, time: Time, settings: Settings);
        (await LinksAfterAskingAsync(restarted.Services.GetRequiredService<MailQueue>(), restarted.CreateClient())).ShouldBe(3);

        // The first mail here is left, as its link ended; the second one goes, and only that one counts.
        Server.Greeting = null;
        Time.Advance(TimeSpan.FromMinutes(1));
        (await DeliverAsync()).Count.ShouldBe(1);
        (await UseDbAsync(db => db.PasswordResets.CountAsync(r => r.CountedAt != null))).ShouldBe(1);
    }

    [Fact]
    public void The_requests_of_strangers_are_small()
    {
        // The test server does not enforce a body limit, so what is checked is the limit Kestrel is told to enforce.
        var limits = Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/auth/password-reset", StringComparison.Ordinal))
            .Select(e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);

        limits.ShouldBe([PasswordResetEndpoints.MaxBodyBytes, PasswordResetEndpoints.MaxBodyBytes]);
    }

    // ---- when the caller goes away -------------------------------------------------------------------------------------------

    /// <summary>Keeps whether the last commit could have been given up.</summary>
    private sealed class CommitWatch : DbTransactionInterceptor
    {
        public bool? CouldBeGivenUp { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            CouldBeGivenUp = cancellationToken.CanBeCanceled;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_new_password_that_is_stored_is_always_told()
    {
        // Were the commit given up with the request, the password could be new and nobody hear of it.
        await AddRobinAsync();
        var token = await TokenForAsync(Robin.Email);
        var watch = new CommitWatch();
        await using var factory = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.ConfigureDbContext<InkpactDbContext>(options => options.AddInterceptors(watch))));
        var browser = factory.CreateClient();

        await DoneAsync(CompleteAsync(token, by: browser));
        watch.CouldBeGivenUp.ShouldBe(false);

        (await browser.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        watch.CouldBeGivenUp = null;
        await DoneAsync(browser.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = NewPassword }));
        watch.CouldBeGivenUp.ShouldBe(false);
    }

    // ---- when mail does not go -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_mail_that_waits_is_not_sent_once_its_link_does_not_work()
    {
        await AddRobinAsync();
        Server.Greeting = "421 not now";
        await DoneAsync(AskAsync(Robin.Email));
        await DoneAsync(AskAsync(AuthTestExtensions.Email));
        (await DeliverAsync()).ShouldBeEmpty();
        Queue.Count.ShouldBe(2);

        Server.Greeting = null;
        await BlockAsync(Robin.Id);
        Time.Advance(TimeSpan.FromMinutes(1));

        (await DeliverAsync()).SelectMany(m => m.To).ShouldBe([AuthTestExtensions.Email]);
        Queue.Count.ShouldBe(0);
    }
}
