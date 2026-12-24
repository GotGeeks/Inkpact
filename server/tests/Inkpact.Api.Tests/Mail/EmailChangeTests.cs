using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Inkpact.Api.Account;
using Inkpact.Api.Auth;
using Inkpact.Api.Mail;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Mail;

/// <summary>
/// Another address for an account (run 2.10): asked with the password, made by whoever has both the new mailbox and the account, and
/// from then on the old mailbox opens nothing.
/// </summary>
public class EmailChangeTests(PostgresFixture postgres) : MailTestBase(postgres)
{
    private const string NewEmail = "robin.new@example.net";
    private const string NewPassword = "a whole new passphrase";

    private Task<HttpResponseMessage> AskAsync(string? newEmail = NewEmail, string? password = AuthTestExtensions.Password, HttpClient? by = null, string language = "en") =>
        (by ?? Robin.User.Http).PostJsonAsync("/api/account/email/change", new { newEmail, password, language });

    private Task<HttpResponseMessage> ConfirmAsync(string? token, HttpClient? by = null, string language = "en") =>
        (by ?? Robin.User.Http).PostJsonAsync("/api/account/email/confirm", new { token, language });

    private static async Task DoneAsync(Task<HttpResponseMessage> request) => (await request).IsSuccessStatusCode.ShouldBeTrue();

    private static Task RefusedAsync(Task<HttpResponseMessage> request) => ExpectAsync(request, HttpStatusCode.NotFound, "email_change_not_found");

    private static string LinkIn(ReceivedMail mail) =>
        Regex.Matches(mail.Text, @"^https://notes\.example\.org/confirm-email#([A-Za-z0-9_-]{43})$", RegexOptions.Multiline).ShouldHaveSingleItem().Groups[1].Value;

    private async Task<string> TokenAsync(string newEmail = NewEmail)
    {
        await DoneAsync(AskAsync(newEmail));
        var mail = (await DeliverAsync()).ShouldHaveSingleItem();
        mail.To.ShouldBe([newEmail]);
        return LinkIn(mail);
    }

    private Task<string> AddressAsync() => UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).Select(u => u.Email).SingleAsync());

    private Task<HttpResponseMessage> LogInAsync(string email, string password = AuthTestExtensions.Password) => Factory.CreateClient().LoginAsync(email, password);

    // ---- from the question to the new address ----------------------------------------------------------------------------------

    [Fact]
    public async Task The_address_changes_when_the_link_in_the_new_mailbox_is_opened()
    {
        await AddRobinAsync();
        await DoneAsync(AskAsync("  Robin.New@Example.net ", language: "nl"));
        var mail = (await DeliverAsync()).ShouldHaveSingleItem();

        mail.To.ShouldBe(["Robin.New@Example.net"]);
        mail.Message.Subject.ShouldBe("Bevestig je nieuwe adres voor Inkpact");
        mail.Raw.ShouldNotContain(Robin.Email);
        (await AddressAsync()).ShouldBe(Robin.Email, "asking alone changes nothing");

        var answer = await ConfirmAsync(LinkIn(mail));

        (await answer.Content.ReadFromJsonAsync<CurrentUser>()).ShouldBe(new CurrentUser(Robin.Id, "Robin.New@Example.net", "Robin", IsAdmin: false));
        (await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).Select(u => new { u.Email, u.NormalizedEmail }).SingleAsync()))
            .ShouldBe(new { Email = "Robin.New@Example.net", NormalizedEmail = "robin.new@example.net" });
        (await Robin.User.Http.GetStateAsync()).User!.Email.ShouldBe("Robin.New@Example.net");
        (await LogInAsync(NewEmail)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await LogInAsync(Robin.Email)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await EventsAsync(AuditEventTypes.EmailChangeAsked)).ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            e => e.UserId.ShouldBe(Robin.Id), e => e.Email.ShouldBe("Robin.New@Example.net"));
        (await EventsAsync(AuditEventTypes.EmailChanged)).ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            e => e.UserId.ShouldBe(Robin.Id), e => e.Email.ShouldBe(Robin.Email));
    }

    [Fact]
    public async Task The_old_address_hears_of_it_without_the_new_one()
    {
        await AddRobinAsync();
        var token = await TokenAsync();
        await DoneAsync(ConfirmAsync(token));

        var mail = (await DeliverAsync()).ShouldHaveSingleItem();

        mail.To.ShouldBe([Robin.Email]);
        mail.Message.Subject.ShouldBe("Your address for Inkpact was changed");
        mail.Raw.ShouldNotContain(NewEmail);
        mail.Raw.ShouldNotContain("#");
    }

    [Fact]
    public async Task The_mail_to_an_address_that_may_be_somebody_elses_does_not_say_whose_account_it_is()
    {
        await AddRobinAsync();
        await DoneAsync(AskAsync());

        var mail = (await DeliverAsync()).ShouldHaveSingleItem();

        mail.Raw.ShouldNotContain("Robin", Case.Sensitive);
    }

    [Fact]
    public async Task Reset_links_go_to_the_new_mailbox_and_those_from_before_do_not_work()
    {
        await AddRobinAsync();
        var token = await TokenAsync();
        async Task AskResetAsync(string email) =>
            await DoneAsync(Factory.CreateClient().PostJsonAsync("/api/auth/password-reset", new { email, language = "en" }));
        await AskResetAsync(Robin.Email);
        var old = TokenIn((await DeliverAsync()).ShouldHaveSingleItem());

        await DoneAsync(ConfirmAsync(token));

        await ExpectAsync(
            Factory.CreateClient().PostJsonAsync("/api/auth/password-reset/complete", new { token = old, password = NewPassword }),
            HttpStatusCode.NotFound, "password_reset_not_found");
        await DeliverAsync();
        Time.Advance(TimeSpan.FromMinutes(6));
        await AskResetAsync(Robin.Email);
        (await DeliverAsync()).ShouldBeEmpty();
        await AskResetAsync(NewEmail);
        (await DeliverAsync()).ShouldHaveSingleItem().To.ShouldBe([NewEmail]);
    }

    // ---- who can use the link --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Somebody_else_with_the_link_gets_nothing()
    {
        await AddRobinAsync();
        var token = await TokenAsync();

        await RefusedAsync(ConfirmAsync(token, Jos.Http));
        (await ConfirmAsync(token, Factory.CreateClient())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await AskAsync(by: Factory.CreateClient())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await AddressAsync()).ShouldBe(Robin.Email);
        await DoneAsync(ConfirmAsync(token));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Something_else_is_no_link(string? token)
    {
        await AddRobinAsync();
        await RefusedAsync(ConfirmAsync(token));
    }

    [Fact]
    public async Task A_link_works_once_and_for_an_hour()
    {
        await AddRobinAsync();
        var late = await TokenAsync("late@example.net");
        Time.Advance(TimeSpan.FromHours(1));
        await RefusedAsync(ConfirmAsync(late));

        var token = await TokenAsync();
        Time.Advance(TimeSpan.FromMinutes(59));
        await DoneAsync(ConfirmAsync(token));
        await RefusedAsync(ConfirmAsync(token));
        (await AddressAsync()).ShouldBe(NewEmail);
    }

    [Fact]
    public async Task Only_the_last_address_that_was_asked_for_can_be_confirmed()
    {
        await AddRobinAsync();
        var typo = await TokenAsync("robin.nwe@example.net");
        var right = await TokenAsync();

        await RefusedAsync(ConfirmAsync(typo));
        await DoneAsync(ConfirmAsync(right));

        (await AddressAsync()).ShouldBe(NewEmail);
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("reset")]
    public async Task A_new_password_ends_it(string how)
    {
        // Whoever knew the old password may be the one who asked.
        await AddRobinAsync();
        var token = await TokenAsync();
        if (how == "settings")
        {
            await DoneAsync(Robin.User.Http.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = NewPassword }));
        }
        else
        {
            await DoneAsync(Factory.CreateClient().PostJsonAsync("/api/auth/password-reset", new { email = Robin.Email }));
            var reset = TokenIn((await DeliverAsync()).ShouldHaveSingleItem());
            await DoneAsync(Factory.CreateClient().PostJsonAsync("/api/auth/password-reset/complete", new { token = reset, password = NewPassword }));
        }

        var again = Factory.CreateClient();
        await DoneAsync(again.LoginAsync(Robin.Email, NewPassword));
        await RefusedAsync(ConfirmAsync(token, again));
        (await AddressAsync()).ShouldBe(Robin.Email);
    }

    // ---- what is refused -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "email_invalid")]
    [InlineData("robin", "email_invalid")]
    [InlineData("robin@example.net\r\nBcc: eve@example.net", "email_invalid")]
    [InlineData("\"a b\"@example.net", "email_invalid")]
    [InlineData("the same", "email_unchanged")]
    public async Task An_address_that_cannot_be_is_told_before_the_password_counts(string? newEmail, string code)
    {
        await AddRobinAsync();

        await ExpectAsync(AskAsync(newEmail == "the same" ? $" {Robin.Email.ToUpperInvariant()}" : newEmail, "not the password"), HttpStatusCode.BadRequest, code);

        Queue.Count.ShouldBe(0);
        (await UseDbAsync(db => db.LoginThrottles.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task Without_the_right_password_nothing_happens_and_it_counts_as_a_wrong_login()
    {
        await AddRobinAsync();
        for (var i = 0; i < 5; i++)
        {
            // Somebody else's address: that it is taken is not said without the password.
            await ExpectAsync(AskAsync(AuthTestExtensions.Email, "not the password"), HttpStatusCode.BadRequest, "current_password_invalid");
        }

        await ExpectAsync(AskAsync(), HttpStatusCode.TooManyRequests, "login_locked");
        (await LogInAsync(Robin.Email)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        Queue.Count.ShouldBe(0);
        (await EventsAsync(AuditEventTypes.EmailChangeFailed)).Count.ShouldBe(5);
        (await UseDbAsync(db => db.EmailChanges.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task Someone_without_a_password_needs_one_first()
    {
        await AddRobinAsync();
        await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, (string?)null)));

        await ExpectAsync(AskAsync(), HttpStatusCode.Conflict, "password_not_set");
    }

    [Fact]
    public async Task The_address_of_another_account_is_refused()
    {
        await AddRobinAsync();

        await ExpectAsync(AskAsync(AuthTestExtensions.Email.ToUpperInvariant()), HttpStatusCode.Conflict, "email_taken");

        Queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task An_address_that_was_taken_meanwhile_is_refused_and_nothing_changes()
    {
        await AddRobinAsync();
        var token = await TokenAsync();
        await UseDbAsync(db =>
        {
            db.Users.Add(new User { Email = NewEmail.ToUpperInvariant(), DisplayName = "Quicker", CreatedAt = Time.GetUtcNow() });
            return db.SaveChangesAsync();
        });

        await ExpectAsync(ConfirmAsync(token), HttpStatusCode.Conflict, "email_taken");

        (await AddressAsync()).ShouldBe(Robin.Email);
        (await EventsAsync(AuditEventTypes.EmailChanged)).ShouldBeEmpty();
        Queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Five_mails_a_day_go_to_addresses_of_somebodys_choice()
    {
        await AddRobinAsync();
        for (var i = 0; i < EmailChangeEndpoints.MaxPerDay; i++)
        {
            await TokenAsync($"stranger{i}@example.net");
        }

        await ExpectAsync(AskAsync(), HttpStatusCode.TooManyRequests, "email_change_limit");
        Queue.Count.ShouldBe(0);
        await DoneAsync(AskAsync("jos.new@example.net", by: Jos.Http));

        Time.Advance(TimeSpan.FromDays(1));
        await DoneAsync(AskAsync());
        (await UseDbAsync(db => db.EmailChanges.CountAsync())).ShouldBe(1, "older ones are not kept");
    }

    [Fact]
    public async Task A_full_queue_is_told()
    {
        await AddRobinAsync();
        for (var i = 0; i < MailQueue.MaxWaiting; i++)
        {
            Queue.TryAdd(new MailJob(MailKinds.Test, (_, _) => Task.FromResult<OutgoingMail?>(null)));
        }

        await ExpectAsync(AskAsync(), HttpStatusCode.ServiceUnavailable, "mail_busy");
        (await UseDbAsync(db => db.EmailChanges.CountAsync())).ShouldBe(0, "it does not count for the limit");
    }

    [Fact]
    public async Task Mails_that_did_not_go_out_leave_someone_their_five()
    {
        await AddRobinAsync();
        Server.SenderAnswer = "550 not for you";
        for (var i = 0; i < EmailChangeEndpoints.MaxPerDay + 1; i++)
        {
            await DoneAsync(AskAsync());
            (await DeliverAsync()).ShouldBeEmpty();
        }

        Server.SenderAnswer = null;
        await DoneAsync(ConfirmAsync(await TokenAsync()));

        (await AddressAsync()).ShouldBe(NewEmail);
    }

    [Fact]
    public async Task The_password_cannot_become_the_address()
    {
        await AddRobinAsync();
        var hash = Factory.Services.GetRequiredService<IPasswordHasher>().Hash(NewEmail);
        await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, hash)));

        await ExpectAsync(AskAsync(NewEmail.ToUpperInvariant(), NewEmail), HttpStatusCode.BadRequest, "password_same_as_email");

        Queue.Count.ShouldBe(0);
        await ExpectAsync(AskAsync(password: "not the password"), HttpStatusCode.BadRequest, "current_password_invalid");
    }

    [Fact]
    public async Task Without_a_mail_server_an_address_cannot_be_changed()
    {
        await using var factory = new InkpactFactory(Factory.ConnectionString, time: Time);
        var browser = factory.CreateClient();
        await DoneAsync(browser.LoginAsync());

        await ExpectAsync(AskAsync(by: browser), HttpStatusCode.Conflict, "mail_off");
        await ExpectAsync(ConfirmAsync("x", browser), HttpStatusCode.Conflict, "mail_off");
    }

    // ---- two things at once ----------------------------------------------------------------------------------------------------

    /// <summary>Does something in a transaction, and commits only when the request waits for it.</summary>
    private async Task<T> WhileAsync<T>(Func<InkpactDbContext, Task> action, Func<Task<T>> request)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await action(db);
        var running = request();
        await LockWaits.UntilSomethingWaitsAsync(Factory.ConnectionString, running);
        await transaction.CommitAsync();
        return await running;
    }

    [Fact]
    public async Task Of_many_who_open_the_link_at_once_one_wins()
    {
        await AddRobinAsync();
        var token = await TokenAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ConfirmAsync(token)));

        answers.Count(a => a.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        answers.Count(a => a.StatusCode == HttpStatusCode.NotFound).ShouldBe(5);
        (await EventsAsync(AuditEventTypes.EmailChanged)).Count.ShouldBe(1);
        (await DeliverAsync()).ShouldHaveSingleItem().To.ShouldBe([Robin.Email]);
    }

    [Fact]
    public async Task A_link_that_is_ended_while_it_is_used_changes_nothing()
    {
        await AddRobinAsync();
        var token = await TokenAsync();

        var answer = await WhileAsync(
            async db =>
            {
                await db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.DisplayName, "R"));
                await PasswordResets.EndAllAsync(db, Robin.Id, Time.GetUtcNow(), CancellationToken.None);
            },
            () => ConfirmAsync(token));

        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AddressAsync()).ShouldBe(Robin.Email);
    }

    [Fact]
    public async Task Someone_who_is_blocked_while_they_open_the_link_keeps_their_address()
    {
        await AddRobinAsync();
        var token = await TokenAsync();
        DateTimeOffset? now = Time.GetUtcNow();

        var answer = await WhileAsync(
            db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, now)),
            () => ConfirmAsync(token));

        answer.IsSuccessStatusCode.ShouldBeFalse();
        (await AddressAsync()).ShouldBe(Robin.Email);
    }

    [Fact]
    public async Task A_password_that_changes_while_it_is_asked_for_leaves_no_link()
    {
        await AddRobinAsync();

        var answer = await WhileAsync(
            db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, "changed meanwhile")),
            () => AskAsync());

        answer.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await UseDbAsync(db => db.EmailChanges.CountAsync())).ShouldBe(0);
        Queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task A_reset_link_that_is_made_while_the_address_changes_does_not_go_to_the_old_mailbox()
    {
        await AddRobinAsync();
        await DoneAsync(Factory.CreateClient().PostJsonAsync("/api/auth/password-reset", new { email = Robin.Email }));

        var mails = await WhileAsync(
            db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set
                .SetProperty(u => u.Email, NewEmail).SetProperty(u => u.NormalizedEmail, NewEmail)),
            DeliverAsync);

        mails.ShouldBeEmpty();
        (await OpenResetsAsync(Robin.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task A_mail_that_waits_is_not_sent_once_another_address_was_asked_for()
    {
        await AddRobinAsync();
        Server.Greeting = "421 not now";
        await DoneAsync(AskAsync("typo@example.net"));
        (await DeliverAsync()).ShouldBeEmpty();
        Server.Greeting = null;
        await DoneAsync(AskAsync());

        Time.Advance(TimeSpan.FromMinutes(1));

        (await DeliverAsync()).ShouldHaveSingleItem().To.ShouldBe([NewEmail]);
        Queue.Count.ShouldBe(0);
    }
}
