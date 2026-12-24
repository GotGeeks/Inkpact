using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Admin;
using Inkpact.Api.Mail;
using Inkpact.Api.Tests.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Mail;

/// <summary>The mails that wait (run 2.10): when they are tried again, when not, and what the administrator hears of it.</summary>
public class MailQueueTests(PostgresFixture postgres) : MailTestBase(postgres)
{
    private static MailJob Job(string to = "robin@example.com") =>
        new(MailKinds.Test, (_, _) => Task.FromResult<OutgoingMail?>(new OutgoingMail(MailKinds.Test, to, "Hello", "A line.\n")));

    private async Task<string?> WarningAsync()
    {
        var status = await GetAsync<ServerStatus>("status");
        status.Mail.ShouldBeTrue();
        return status.Attention.SingleOrDefault(a => a.Code == AttentionCodes.MailFailed)?.Reason;
    }

    private Task<HttpResponseMessage> TestMailAsync(string language = "en") => Jos.Http.PostJsonAsync("/api/admin/mail/test", new { language });

    [Fact]
    public async Task A_mail_is_tried_again_after_one_five_and_fifteen_minutes_and_then_given_up()
    {
        Server.Greeting = "421 not now";
        Queue.TryAdd(Job()).ShouldBeTrue();

        await Queue.SendDueAsync();
        Server.Connections.ShouldBe(1);
        foreach (var (minutes, tries) in new[] { (1, 2), (5, 3), (15, 4) })
        {
            Time.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
            await Queue.SendDueAsync();
            Server.Connections.ShouldBe(tries - 1);
            (await WarningAsync()).ShouldBeNull("it may still go");
            Time.Advance(TimeSpan.FromSeconds(1));
            await Queue.SendDueAsync();
            Server.Connections.ShouldBe(tries);
        }

        Queue.Count.ShouldBe(0);
        (await WarningAsync()).ShouldBe(MailFailureReasons.Refused);
    }

    [Fact]
    public async Task The_same_mail_is_sent_when_the_server_is_there_again()
    {
        var made = 0;
        Queue.TryAdd(new MailJob(MailKinds.Test, (_, _) => Task.FromResult<OutgoingMail?>(new OutgoingMail(MailKinds.Test, "robin@example.com", $"Mail {++made}", "A line.\n"))));
        Server.DropsAt = "DATA";
        (await DeliverAsync()).ShouldBeEmpty();

        Server.DropsAt = null;
        Time.Advance(TimeSpan.FromMinutes(1));

        (await DeliverAsync()).ShouldHaveSingleItem().Message.Subject.ShouldBe("Mail 1");
        (await WarningAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task What_trying_again_does_not_help_is_told_at_once()
    {
        Server.SenderAnswer = "550 not for you";
        Queue.TryAdd(Job());
        await Queue.SendDueAsync();

        Queue.Count.ShouldBe(0);
        (await WarningAsync()).ShouldBe(MailFailureReasons.SenderRefused);

        // Until one goes out again. An address that is not there says nothing of the others, one way or the other.
        Server.SenderAnswer = null;
        Server.RecipientAnswer = "550 nobody here";
        Queue.TryAdd(Job());
        await Queue.SendDueAsync();
        (await WarningAsync()).ShouldBe(MailFailureReasons.SenderRefused);
        Server.RecipientAnswer = null;
        Queue.TryAdd(Job());
        (await DeliverAsync()).Count.ShouldBe(1);
        (await WarningAsync()).ShouldBeNull();

        Server.RecipientAnswer = "550 nobody here";
        Queue.TryAdd(Job());
        await Queue.SendDueAsync();
        (await WarningAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Refused_receivers_make_a_warning_when_they_are_two_and_none_was_taken_between()
    {
        async Task<string?> AfterAsync(string to, string? answer)
        {
            Server.RecipientAnswer = answer;
            Queue.TryAdd(Job(to));
            await Queue.SendDueAsync();
            return await WarningAsync();
        }

        const string No = "554 5.7.1 relay access denied";
        (await AfterAsync("robin@example.com", No)).ShouldBeNull();
        (await AfterAsync("Robin@example.com", No)).ShouldBeNull("the same one again");
        (await AfterAsync("kim@example.com", null)).ShouldBeNull();
        (await AfterAsync("sam@example.com", No)).ShouldBeNull("one was taken since the last");
        (await AfterAsync("robin@example.com", No)).ShouldBe(MailFailureReasons.RecipientRefused);
        (await AfterAsync("kim@example.com", null)).ShouldBeNull();
    }

    [Fact]
    public async Task A_mail_is_not_sent_while_it_is_unknown_whether_it_still_may_be()
    {
        var (made, asked) = (0, 0);
        var ends = new List<bool>();
        Queue.TryAdd(new MailJob(
            MailKinds.Test,
            (_, _) => Task.FromResult<OutgoingMail?>(new OutgoingMail(MailKinds.Test, "robin@example.com", $"Mail {++made}", "A line.\n")),
            (_, _) => ++asked == 1 ? throw new InvalidOperationException("no database") : Task.FromResult(true),
            (_, sent) =>
            {
                ends.Add(sent);
                return Task.CompletedTask;
            }));
        Server.Greeting = "421 not now";
        await DeliverAsync();
        Server.Greeting = null;

        Time.Advance(TimeSpan.FromMinutes(1));
        (await DeliverAsync()).ShouldBeEmpty();
        ends.ShouldBeEmpty();
        Time.Advance(TimeSpan.FromMinutes(5));

        (await DeliverAsync()).ShouldHaveSingleItem().Message.Subject.ShouldBe("Mail 1");
        ends.ShouldBe([true]);
    }

    [Theory]
    [InlineData(null, true, true)]
    [InlineData("550 no", true, false)]
    [InlineData("450 not now", true, false)]
    [InlineData("450 not now", false, false)]
    public async Task What_became_of_a_mail_is_told_once(string? answer, bool wanted, bool expected)
    {
        var ends = new List<bool>();
        Server.SenderAnswer = answer;
        Queue.TryAdd(new MailJob(MailKinds.Test, Job().Prepare, (_, _) => Task.FromResult(wanted), (_, sent) =>
        {
            ends.Add(sent);
            throw new InvalidOperationException("no database");
        }));
        Queue.TryAdd(new MailJob(MailKinds.Test, (_, _) => Task.FromResult<OutgoingMail?>(null), Done: (_, _) => throw new InvalidOperationException("there was none")));

        for (var i = 0; i < 5; i++)
        {
            await Queue.SendDueAsync();
            Time.Advance(TimeSpan.FromMinutes(15));
        }

        ends.ShouldBe([expected]);
        Queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task A_mail_that_cannot_be_made_is_tried_again_and_holds_up_no_other()
    {
        var tries = 0;
        Queue.TryAdd(new MailJob(MailKinds.Test, (_, _) => ++tries < 2 ? throw new InvalidOperationException("no database") : Job("late@example.com").Prepare(null!, default)));
        Queue.TryAdd(Job());

        (await DeliverAsync()).SelectMany(m => m.To).ShouldBe(["robin@example.com"]);
        Time.Advance(TimeSpan.FromMinutes(1));
        (await DeliverAsync()).SelectMany(m => m.To).ShouldBe(["late@example.com"]);
    }

    [Fact]
    public void A_full_queue_takes_no_more()
    {
        for (var i = 0; i < MailQueue.MaxWaitingForStrangers; i++)
        {
            Queue.TryAdd(Job(), fromStranger: true).ShouldBeTrue();
        }

        Queue.TryAdd(Job(), fromStranger: true).ShouldBeFalse();
        for (var i = MailQueue.MaxWaitingForStrangers; i < MailQueue.MaxWaiting; i++)
        {
            Queue.TryAdd(Job()).ShouldBeTrue();
        }

        Queue.TryAdd(Job()).ShouldBeFalse();
        Queue.Count.ShouldBe(MailQueue.MaxWaiting);
    }

    [Fact]
    public async Task The_running_app_sends_them_by_itself()
    {
        await using var factory = new InkpactFactory(
            await CreateDatabaseAsync(), settings: new Dictionary<string, string>(Settings!) { ["Mail:DeliveryEnabled"] = "True" });
        using var client = await factory.SignedInClientAsync();
        var queue = factory.Services.GetRequiredService<MailQueue>();

        // One, and one more when the worker is waiting again.
        for (var i = 1; i <= 2; i++)
        {
            queue.TryAdd(Job()).ShouldBeTrue();
            for (var wait = 0; wait < 400 && Server.Mails.Count < i; wait++)
            {
                await Task.Delay(25);
            }

            Server.Mails.Count.ShouldBe(i);
        }
    }

    // ---- the administrator's test mail -----------------------------------------------------------------------------------------

    [Fact]
    public async Task The_test_mail_goes_to_the_administrators_own_address()
    {
        var response = await TestMailAsync("nl");

        (await response.Content.ReadFromJsonAsync<MailTestResult>()).ShouldBe(new MailTestResult(true, null, null));
        var mail = Server.Mails.ShouldHaveSingleItem();
        mail.To.ShouldBe([AuthTestExtensions.Email]);
        mail.Message.Subject.ShouldBe("Een testmail van Inkpact");
        mail.Text.ShouldBe($"Deze mail komt van Inkpact op {PublicUrl}. Mail versturen werkt.\n");
    }

    [Fact]
    public async Task It_says_at_once_what_is_wrong_and_the_warning_goes_when_it_works()
    {
        Server.DataAnswer = $"554 no mail for {AuthTestExtensions.Email}";
        var response = await TestMailAsync();

        var text = await response.Content.ReadAsStringAsync();
        text.ShouldBe("""{"sent":false,"reason":"refused","code":554}""");
        (await WarningAsync()).ShouldBe(MailFailureReasons.Refused);
        Queue.Count.ShouldBe(0);

        Server.DataAnswer = null;
        (await TestMailAsync()).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WarningAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Without_a_mail_server_there_is_nothing_to_test()
    {
        await using var factory = new InkpactFactory(await CreateDatabaseAsync());
        using var client = await factory.SignedInClientAsync();

        await ExpectAsync(client.PostJsonAsync("/api/admin/mail/test", new { language = "en" }), HttpStatusCode.Conflict, "mail_off");
        (await client.GetFromJsonAsync<ServerStatus>("/api/admin/status"))!.Mail.ShouldBeFalse();
    }
}
