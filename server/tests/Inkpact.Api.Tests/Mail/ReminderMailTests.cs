using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using FsCheck;
using FsCheck.Fluent;
using Inkpact.Api.Account;
using Inkpact.Api.Admin;
using Inkpact.Api.Mail;
using Inkpact.Api.Reminders;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Mail;

/// <summary>
/// Reminders by mail (run 2.10): the switch for the account, what is sent and what is not, the tries, and that mail and web push do
/// not get in each other's way.
/// </summary>
public class ReminderMailTests(PostgresFixture postgres) : MailTestBase(postgres)
{
    private readonly FakePushService _push = new();
    private readonly TestPushBrowser _browser = new();

    protected override HttpMessageHandler PushService => _push;

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        _browser.Dispose();
        GC.SuppressFinalize(this);
    }

    private ReminderMail ByMail => Factory.Services.GetRequiredService<ReminderMail>();

    private ReminderDelivery ByPush => Factory.Services.GetRequiredService<ReminderDelivery>();

    private Task<HttpResponseMessage> TurnOnAsync(string? timeZone = "Europe/Amsterdam", string? language = "en", HttpClient? by = null) =>
        (by ?? Robin.User.Http).PutJsonAsync("/api/account/mail/reminders", new { language, timeZone });

    private Task<AccountMail?> MailOfAsync(HttpClient? by = null) => (by ?? Robin.User.Http).GetFromJsonAsync<AccountMail>("/api/account/mail");

    /// <summary>Robin, with reminders by mail on, and a to-do of theirs that is due in an hour.</summary>
    private async Task<Guid> ReadyAsync(string title = "Pay the rent")
    {
        await AddRobinAsync();
        (await TurnOnAsync()).StatusCode.ShouldBe(HttpStatusCode.OK);
        return await TodoAsync(title);
    }

    private async Task<Guid> TodoAsync(string title, TimeSpan? dueIn = null)
    {
        var made = await Robin.User.Http.PostJsonAsync($"/api/workspaces/{RobinsWorkspaceId}/pages", new { title, isTodo = true });
        var id = (await made.Content.ReadFromJsonAsync<Inkpact.Api.Pages.PageChange>())!.Page.Id;
        await DueAsync(id, Time.GetUtcNow() + (dueIn ?? TimeSpan.FromHours(1)));
        return id;
    }

    private async Task DueAsync(Guid pageId, DateTimeOffset due) =>
        (await Robin.User.Http.PatchJsonAsync($"/api/pages/{pageId}/todo", new { dueAt = due })).StatusCode.ShouldBe(HttpStatusCode.OK);

    private Task<Reminder> ReminderAsync(Guid pageId) => UseDbAsync(db => db.Reminders.AsNoTracking().SingleAsync(r => r.PageId == pageId));

    // ---- the switch ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task It_is_off_until_someone_turns_it_on_for_their_own_account()
    {
        await AddRobinAsync();
        (await MailOfAsync()).ShouldBe(new AccountMail(Available: true, Reminders: false, null, null));

        (await TurnOnAsync(language: "nl")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await MailOfAsync()).ShouldBe(new AccountMail(true, true, "nl", "Europe/Amsterdam"));
        (await MailOfAsync(Jos.Http)).ShouldBe(new AccountMail(true, false, null, null));
        (await Robin.User.Http.DeleteJsonAsync("/api/account/mail/reminders")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await MailOfAsync()).ShouldBe(new AccountMail(true, false, null, null), "the language would get old, and is used for other mails too");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mars/Olympus")]
    [InlineData("../../etc/passwd")]
    [InlineData("/etc/localtime")]
    [InlineData("Europe/Amsterdam\n")]
    [InlineData("W. Europe Standard Time")]
    public async Task A_zone_that_does_not_exist_is_refused(string? zone)
    {
        await AddRobinAsync();

        await ExpectAsync(TurnOnAsync(zone), HttpStatusCode.BadRequest, "time_zone_unknown");

        (await MailOfAsync())!.Reminders.ShouldBeFalse();
    }

    [Fact]
    public async Task Without_a_mail_server_there_is_no_switch_and_nothing_is_sent()
    {
        await ReadyAsync();
        await using var factory = new InkpactFactory(Factory.ConnectionString, time: Time);
        var browser = factory.CreateClient();
        await browser.LoginAsync(Robin.Email);

        (await MailOfAsync(browser))!.Available.ShouldBeFalse();
        await ExpectAsync(TurnOnAsync(by: browser), HttpStatusCode.Conflict, "mail_off");
        factory.Services.GetRequiredService<ReminderMail>().Enabled.ShouldBeFalse();
        (await browser.DeleteJsonAsync("/api/account/mail/reminders")).StatusCode.ShouldBe(HttpStatusCode.NoContent, "off always works");
    }

    // ---- the mail --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reminder_comes_once_at_its_time_with_the_title_and_a_link()
    {
        var page = await ReadyAsync();
        (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0, "not yet");
        Time.Advance(TimeSpan.FromHours(1));

        (await ByMail.DeliverDueAsync()).ShouldBe(new ReminderRound(Sent: 1, NotSent: 0, ToTryAgain: 0, GivenUp: 0));

        var mail = Server.Mails.ShouldHaveSingleItem();
        mail.To.ShouldBe([Robin.Email]);
        mail.Message.Subject.ShouldBe("Reminder: Pay the rent");
        mail.Text.ShouldStartWith("Hello Robin,\n\nYou wanted to be reminded of “Pay the rent”.\n\n");
        mail.Text.ShouldContain("(Europe/Amsterdam)");
        mail.Text.ShouldContain($"\n{PublicUrl}/p/{page}\n");
        Time.Advance(TimeSpan.FromHours(1));
        (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0);
        (await ReminderAsync(page)).DeliveredAt.ShouldBeNull("web push has a state of its own");
    }

    [Fact]
    public async Task It_uses_the_language_and_zone_as_they_are_now_and_the_address_too()
    {
        await ReadyAsync();
        Time.Advance(TimeSpan.FromMinutes(61));
        (await TurnOnAsync("Asia/Tokyo", "nl")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.Email, "new@example.net")));

        // Turned on again after it was due, but on since before: that changes the words only.
        (await ByMail.DeliverDueAsync()).Sent.ShouldBe(1);

        var mail = Server.Mails.ShouldHaveSingleItem();
        mail.To.ShouldBe(["new@example.net"]);
        mail.Message.Subject.ShouldBe("Herinnering: Pay the rent");
        mail.Text.ShouldContain("(Asia/Tokyo)");
    }

    [Fact]
    public async Task A_zone_that_does_not_exist_any_more_becomes_utc_and_the_mail_says_so()
    {
        await ReadyAsync();
        await UseDbAsync(db => db.Users.Where(u => u.Id == Robin.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.TimeZone, "Europe/Atlantis")));
        Time.Advance(TimeSpan.FromHours(1));

        (await ByMail.DeliverDueAsync()).Sent.ShouldBe(1);

        Server.Mails.ShouldHaveSingleItem().Text.ShouldContain("(UTC)");
    }

    [Fact]
    public async Task Turning_it_on_sends_nothing_that_was_due_before()
    {
        await AddRobinAsync();
        await TodoAsync("Before", TimeSpan.FromMinutes(10));
        await TodoAsync("After", TimeSpan.FromMinutes(30));
        Time.Advance(TimeSpan.FromMinutes(20));
        (await TurnOnAsync()).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0);

        Time.Advance(TimeSpan.FromMinutes(20));
        await ByMail.DeliverDueAsync();

        Server.Mails.ShouldHaveSingleItem().Message.Subject.ShouldBe("Reminder: After");
    }

    [Theory]
    [InlineData("off")]
    [InlineData("done")]
    [InlineData("trash")]
    [InlineData("access")]
    [InlineData("blocked")]
    [InlineData("day late")]
    public async Task What_is_not_wanted_any_more_is_not_mailed(string why)
    {
        var page = await ReadyAsync();
        switch (why)
        {
            case "off":
                await Robin.User.Http.DeleteJsonAsync("/api/account/mail/reminders");
                break;
            case "done":
                await Robin.User.Http.PatchJsonAsync($"/api/pages/{page}/todo", new { completed = true });
                break;
            case "trash":
                await TrashAsync(Robin.User, page);
                break;
            case "access":
                // The workspace is somebody else's from now on.
                await UseDbAsync(db => db.Workspaces.Where(w => w.Id == RobinsWorkspaceId).ExecuteUpdateAsync(set => set.SetProperty(w => w.OwnerId, Jos.UserId)));
                await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.WorkspaceId == RobinsWorkspaceId).ExecuteDeleteAsync());
                break;
            case "blocked":
                await BlockAsync(Robin.Id);
                break;
            case "day late":
                Time.Advance(ReminderRounds.MaxLate + TimeSpan.FromMinutes(1));
                break;
        }

        Time.Advance(TimeSpan.FromHours(1));
        (await ByMail.DeliverDueAsync()).Sent.ShouldBe(0);

        Server.Connections.ShouldBe(0);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("blocked")]
    public async Task What_changes_after_it_was_claimed_counts_too(string why)
    {
        // Claimed by a round that stopped; the one after its lease asks everything again.
        await ReadyAsync();
        Server.Greeting = "421 not now";
        Time.Advance(TimeSpan.FromHours(1));
        (await ByMail.DeliverDueAsync()).ToTryAgain.ShouldBe(1);
        Server.Greeting = null;
        if (why == "off")
        {
            await Robin.User.Http.DeleteJsonAsync("/api/account/mail/reminders");
        }
        else
        {
            await BlockAsync(Robin.Id);
        }

        Time.Advance(TimeSpan.FromMinutes(1));
        await ByMail.DeliverDueAsync();

        Server.Mails.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_due_date_that_moves_mails_again_at_the_new_time()
    {
        var page = await ReadyAsync();
        Time.Advance(TimeSpan.FromHours(1));
        (await ByMail.DeliverDueAsync()).Sent.ShouldBe(1);

        await DueAsync(page, Time.GetUtcNow().AddHours(2));
        (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0);
        Time.Advance(TimeSpan.FromHours(2));
        (await ByMail.DeliverDueAsync()).Sent.ShouldBe(1);

        // Moved while it is tried again: all the tries are there for the new time.
        await DueAsync(page, Time.GetUtcNow().AddMinutes(1));
        Time.Advance(TimeSpan.FromMinutes(1));
        Server.Greeting = "421 not now";
        (await ByMail.DeliverDueAsync()).ToTryAgain.ShouldBe(1);
        Server.Greeting = null;
        await DueAsync(page, Time.GetUtcNow().AddHours(2));
        (await ReminderAsync(page)).MailAttempts.ShouldBe(0);

        // Into the past: not a reminder any more, whatever it was.
        await DueAsync(page, Time.GetUtcNow().AddHours(1));
        await DueAsync(page, Time.GetUtcNow().AddMinutes(-1));
        (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0);
        (await ReminderAsync(page)).MailDeliveredAt.ShouldNotBeNull();
        Server.Mails.Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_bell_set_again_starts_the_tries_again()
    {
        var page = await ReadyAsync();
        Server.Greeting = "421 not now";
        Time.Advance(TimeSpan.FromHours(1));
        (await ByMail.DeliverDueAsync()).ToTryAgain.ShouldBe(1);

        await UseDbAsync(async db =>
        {
            await ReminderRules.SetAsync(db, page, Robin.Id, Time.GetUtcNow().AddHours(1), Time.GetUtcNow(), CancellationToken.None);
            return 0;
        });

        var again = await ReminderAsync(page);
        (again.MailAttempts, again.MailNextAttemptAt, again.MailDeliveredAt).ShouldBe((0, null, null));
    }

    [Fact]
    public async Task What_is_set_for_a_time_that_is_past_is_not_mailed()
    {
        var page = await ReadyAsync();
        Time.Advance(TimeSpan.FromHours(2));

        // The bell on again for one that is overdue, and a new to-do that is overdue from the start.
        (await Robin.User.Http.PutJsonAsync($"/api/pages/{page}/reminder", new { })).IsSuccessStatusCode.ShouldBeTrue();
        await TodoAsync("Overdue", TimeSpan.FromMinutes(-30));

        (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0);
    }

    [Fact]
    public async Task A_long_title_is_cut()
    {
        await ReadyAsync(new string('x', 300));
        Time.Advance(TimeSpan.FromHours(1));

        await ByMail.DeliverDueAsync();

        Server.Mails.ShouldHaveSingleItem().Message.Subject.ShouldBe($"Reminder: {new string('x', ReminderRounds.MaxTitleLength)}");
    }

    // ---- when mail does not go -------------------------------------------------------------------------------------------------

    private async Task<string?> WarningAsync() =>
        (await GetAsync<ServerStatus>("status")).Attention.SingleOrDefault(a => a.Code == AttentionCodes.MailFailed)?.Reason;

    [Fact]
    public async Task It_is_tried_after_one_five_and_fifteen_minutes_given_up_and_told()
    {
        await ReadyAsync();
        Server.Greeting = "421 not now";
        Time.Advance(TimeSpan.FromHours(1));
        foreach (var minutes in new[] { 1, 5, 15 })
        {
            (await ByMail.DeliverDueAsync()).ToTryAgain.ShouldBe(1);
            (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0);
            (await WarningAsync()).ShouldBeNull("it may still go");
            Time.Advance(TimeSpan.FromMinutes(minutes));
        }

        (await ByMail.DeliverDueAsync()).GivenUp.ShouldBe(1);
        (await WarningAsync()).ShouldBe(MailFailureReasons.Refused);
        Server.Connections.ShouldBe(4);
    }

    [Fact]
    public async Task What_trying_again_does_not_help_is_given_up_and_told_at_once()
    {
        await ReadyAsync();
        Server.SenderAnswer = "550 not for you";
        Time.Advance(TimeSpan.FromHours(1));

        (await ByMail.DeliverDueAsync()).GivenUp.ShouldBe(1);

        (await WarningAsync()).ShouldBe(MailFailureReasons.SenderRefused);
    }

    [Fact]
    public async Task Two_rounds_at_once_mail_each_reminder_once()
    {
        await ReadyAsync("To-do 0");
        for (var i = 1; i < 8; i++)
        {
            await TodoAsync($"To-do {i}");
        }

        Time.Advance(TimeSpan.FromHours(1));

        var rounds = await Task.WhenAll(ByMail.DeliverDueAsync(), ByMail.DeliverDueAsync());

        rounds.Sum(r => r.Sent).ShouldBe(8);
        Server.Mails.Select(m => m.Message.Subject).Order().ShouldBe(Enumerable.Range(0, 8).Select(i => $"Reminder: To-do {i}"));
    }

    [Fact]
    public async Task One_that_something_else_holds_does_not_keep_the_others_waiting()
    {
        var held = await ReadyAsync("Held");
        Time.Advance(TimeSpan.FromSeconds(1));
        await TodoAsync("Free");
        Time.Advance(TimeSpan.FromHours(1));
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Reminders.Where(r => r.PageId == held).ExecuteDeleteAsync();

            var started = Stopwatch.GetTimestamp();
            (await ByMail.DeliverDueAsync()).ShouldBe(new ReminderRound(Sent: 1, 0, 0, 0));

            Server.Mails.ShouldHaveSingleItem().Message.Subject.ShouldBe("Reminder: Free");
            // Not after the database's own limit of half a minute.
            Stopwatch.GetElapsedTime(started).ShouldBeLessThan(TimeSpan.FromSeconds(25));
        }

        // Not deleted after all.
        (await ByMail.DeliverDueAsync()).Sent.ShouldBe(1);
        Server.Mails.Last().Message.Subject.ShouldBe("Reminder: Held");
    }

    [Fact]
    public async Task An_app_that_stops_just_after_a_mail_does_not_send_it_again()
    {
        await ReadyAsync();
        Time.Advance(TimeSpan.FromHours(1));
        Server.HangsAt = "QUIT";
        using var stop = new CancellationTokenSource();
        var round = ByMail.DeliverDueAsync(stop.Token);
        for (var wait = 0; wait < 800 && !Server.Commands.Contains("QUIT"); wait++)
        {
            await Task.Delay(25);
        }

        await stop.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(round);

        Server.HangsAt = null;
        Time.Advance(ReminderRounds.Lease);
        (await ByMail.DeliverDueAsync()).Handled.ShouldBe(0);
        Server.Mails.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_running_app_mails_them_by_itself_also_while_a_notification_hangs()
    {
        await ReadyAsync();
        await SubscribeAsync();
        var released = new TaskCompletionSource();
        _push.WhileSending = _ => released.Task;
        Time.Advance(TimeSpan.FromHours(1));
        await using var factory = new InkpactFactory(Factory.ConnectionString, time: Time, pushService: _push, settings: new Dictionary<string, string>(Settings!)
        {
            ["Mail:DeliveryEnabled"] = "True",
            ["Reminders:DeliveryEnabled"] = "True",
        });
        using var client = factory.CreateClient();
        try
        {
            for (var wait = 0; wait < 800 && (Server.Mails.IsEmpty || _push.Requests.IsEmpty); wait++)
            {
                await Task.Delay(25);
            }

            _push.Requests.ShouldHaveSingleItem();
            Server.Mails.ShouldHaveSingleItem();
        }
        finally
        {
            released.SetResult();
        }
    }

    [Fact]
    public async Task A_round_that_took_too_long_does_not_write_over_the_one_that_took_over()
    {
        await ReadyAsync();
        await SubscribeAsync();
        Time.Advance(TimeSpan.FromHours(1));
        var second = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        Task<ReminderRound>? takesOver = null;
        _push.WhileSending = async _ =>
        {
            if (takesOver is null)
            {
                // The first one is still sending when its lease ends.
                Time.Advance(ReminderRounds.Lease + TimeSpan.FromSeconds(1));
                takesOver = Task.Run(() => ByPush.DeliverDueAsync());
                await second.Task;
                return;
            }

            second.SetResult();
            await release.Task;
        };
        _push.Answer = _ => new HttpResponseMessage(release.Task.IsCompleted ? HttpStatusCode.Created : HttpStatusCode.ServiceUnavailable);

        (await ByPush.DeliverDueAsync()).ToTryAgain.ShouldBe(1);
        Time.Advance(TimeSpan.FromMinutes(1));
        (await ByPush.DeliverDueAsync()).Handled.ShouldBe(0, "the second one is still sending it");

        release.SetResult();
        (await takesOver!).Sent.ShouldBe(1);
    }

    // ---- both ways -------------------------------------------------------------------------------------------------------------

    private async Task SubscribeAsync() =>
        (await Robin.User.Http.PostJsonAsync("/api/push/subscriptions", _browser.Subscription())).StatusCode.ShouldBe(HttpStatusCode.OK);

    private enum Answer
    {
        Taken,
        Later,
        Refused,
    }

    private sealed record Step(bool Mail, Answer Answer, int Minutes);

    /// <summary>One way of sending, as it should go: when it tries, and when it is done.</summary>
    private sealed class Model(DateTimeOffset due)
    {
        private static readonly int[] Waits = [1, 5, 15];
        private DateTimeOffset _next = due;
        private int _failed;

        public int Tries { get; private set; }

        public int Taken { get; private set; }

        public bool Done { get; private set; }

        public void Round(DateTimeOffset now, Answer answer)
        {
            if (Done || now < _next)
            {
                return;
            }

            Tries++;
            if (answer == Answer.Later && _failed < Waits.Length)
            {
                _next = now.AddMinutes(Waits[_failed++]);
                return;
            }

            Taken += answer == Answer.Taken ? 1 : 0;
            Done = true;
        }
    }

    [Fact]
    public async Task Mail_and_web_push_go_their_own_way_in_every_order()
    {
        await ReadyAsync();
        await SubscribeAsync();
        var bothTaken = 0;
        var steps =
            (from mail in Gen.Elements(true, false)
             from answer in Gen.Elements(Answer.Later, Answer.Later, Answer.Taken, Answer.Taken, Answer.Refused)
             from minutes in Gen.Elements(0, 1, 5, 15)
             select new Step(mail, answer, minutes)).ArrayOf(10);

        Check.One(
            Config.QuickThrowOnFailure.WithMaxTest(60).WithQuietOnSuccess(true),
            Prop.ForAll(steps.ToArbitrary(), list => RunAsync(list).GetAwaiter().GetResult()));

        // Or it proves nothing about the two together. About 23 of the 60; 5 or fewer comes by chance once in ten million runs.
        bothTaken.ShouldBeGreaterThan(5);

        async Task RunAsync(Step[] list)
        {
            var due = Time.GetUtcNow();
            due = due.AddTicks(-(due.Ticks % 10));
            var pageId = await UseDbAsync(async db =>
            {
                await db.Reminders.ExecuteDeleteAsync();
                var page = new Page { WorkspaceId = RobinsWorkspaceId, Title = "Both", SortKey = $"z{Guid.NewGuid():N}", IsTodo = true, DueAt = due, CreatedAt = due, UpdatedAt = due };
                db.AddRange(page, new Reminder { PageId = page.Id, UserId = Robin.Id, RemindAt = due, CreatedAt = due });
                await db.SaveChangesAsync();
                return page.Id;
            });
            _push.Requests.Clear();
            Server.Mails.Clear();
            Server.Connections = 0;
            var (mail, push) = (new Model(due), new Model(due));
            foreach (var step in list)
            {
                Time.Advance(TimeSpan.FromMinutes(step.Minutes));
                if (step.Mail)
                {
                    Server.RecipientAnswer = step.Answer switch { Answer.Later => "450 busy", Answer.Refused => "550 no", _ => null };
                    mail.Round(Time.GetUtcNow(), step.Answer);
                    await ByMail.DeliverDueAsync();
                }
                else
                {
                    _push.Answer = _ => new HttpResponseMessage(step.Answer switch
                    {
                        Answer.Later => HttpStatusCode.ServiceUnavailable,
                        Answer.Refused => HttpStatusCode.BadRequest,
                        _ => HttpStatusCode.Created,
                    });
                    push.Round(Time.GetUtcNow(), step.Answer);
                    await ByPush.DeliverDueAsync();
                }

                var reminder = await ReminderAsync(pageId);
                (Server.Connections, Server.Mails.Count, reminder.MailDeliveredAt is not null).ShouldBe((mail.Tries, mail.Taken, mail.Done));
                (_push.Requests.Count, reminder.DeliveredAt is not null).ShouldBe((push.Tries, push.Done));
            }

            bothTaken += mail.Taken == 1 && push.Taken == 1 ? 1 : 0;
        }
    }
}
