using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Reminders;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Reminders;

/// <summary>
/// The reminder job (run 2.6, decisions 2 and 6), a round at a time on a clock of the test's own: what is sent and to which
/// devices, what goes without a message and why, the tries after a failure, and two rounds at once.
/// </summary>
public class ReminderDeliveryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Start = MutableTimeProvider.Today(9);
    private static readonly DateTimeOffset Due = Start.AddHours(1);

    private readonly MutableTimeProvider _clock = new(Start);
    private readonly FakePushService _pushService = new();
    private readonly List<TestPushBrowser> _browsers = [];
    private InkpactFactory _factory = null!;
    private HttpClient _owner = null!;
    private Guid _ownerId;
    private Guid _workspaceId;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), time: _clock, pushService: _pushService);
        _owner = _factory.CreateHttpsClient();
        (await _owner.SetupAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _ownerId = await UseDbAsync(db => db.Users.Select(u => u.Id).SingleAsync());
    }

    public async Task DisposeAsync()
    {
        _browsers.ForEach(b => b.Dispose());
        await _factory.DisposeAsync();
    }

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private Task<ReminderRound> RoundAsync() => _factory.Services.GetRequiredService<ReminderDelivery>().DeliverDueAsync();

    private static string Iso(DateTimeOffset time) => time.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private async Task<TestPushBrowser> DeviceAsync(HttpClient client, string name, string locale = "en")
    {
        var browser = new TestPushBrowser($"https://fcm.googleapis.com/fcm/send/{name}");
        _browsers.Add(browser);
        (await client.PostJsonAsync("/api/push/subscriptions", browser.Subscription(locale))).StatusCode.ShouldBe(HttpStatusCode.OK);
        return browser;
    }

    /// <summary>A to-do due at <paramref name="due"/>, set by the owner, who is reminded of it.</summary>
    private async Task<PageDto> TodoAsync(string title = "Pay the rent", DateTimeOffset? due = null, Guid? parentId = null)
    {
        var made = await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, isTodo = true, parentId });
        made.StatusCode.ShouldBe(HttpStatusCode.Created);
        var page = (await made.Content.ReadFromJsonAsync<PageChange>())!.Page;
        (await _owner.PatchJsonAsync($"/api/pages/{page.Id}/todo", new { dueAt = Iso(due ?? Due) })).StatusCode.ShouldBe(HttpStatusCode.OK);
        return page;
    }

    private async Task<PageDto> FolderAsync(string title)
    {
        var made = await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, kind = "folder" });
        made.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await made.Content.ReadFromJsonAsync<PageChange>())!.Page;
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(WorkspaceRole? member = null, Guid? sharedPage = null)
    {
        var email = $"person-{Guid.NewGuid():N}@example.com";
        var id = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = "Person", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = Start };
            db.Users.Add(user);
            if (member is { } role)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = role, CreatedAt = Start });
            }

            if (sharedPage is { } pageId)
            {
                db.PageShares.Add(new PageShare { PageId = pageId, UserId = user.Id, Role = WorkspaceRole.Viewer, CreatedById = _ownerId, CreatedAt = Start, UpdatedAt = Start });
            }

            await db.SaveChangesAsync();
            return user.Id;
        });
        var client = _factory.CreateHttpsClient();
        (await client.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (client, id);
    }

    private Task<Reminder> ReminderAsync(Guid pageId, Guid? userId = null) =>
        UseDbAsync(db => db.Reminders.AsNoTracking().SingleAsync(r => r.PageId == pageId && r.UserId == (userId ?? _ownerId)));

    private static JsonElement Message(TestPushBrowser browser, PushRequest request) => JsonDocument.Parse(browser.Decrypt(request.Body)).RootElement;

    // ---- sent ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reminder_whose_time_has_come_goes_once_to_every_device_of_its_person_in_its_language()
    {
        var laptop = await DeviceAsync(_owner, "laptop");
        var (phoneClient, _) = await LoginAgainAsync();
        var phone = await DeviceAsync(phoneClient, "phone", "nl");
        var page = await TodoAsync();

        (await RoundAsync()).Handled.ShouldBe(0, "not yet");
        _pushService.Requests.ShouldBeEmpty();

        _clock.Advance(TimeSpan.FromHours(1));
        (await RoundAsync()).ShouldBe(new ReminderRound(Sent: 1, NotSent: 0, ToTryAgain: 0, GivenUp: 0));

        var requests = _pushService.Requests.ToList();
        requests.Count.ShouldBe(2);
        var toLaptop = Message(laptop, requests.Single(r => r.Uri.AbsolutePath.EndsWith("/laptop", StringComparison.Ordinal)));
        toLaptop.GetProperty("type").GetString().ShouldBe("reminder");
        toLaptop.GetProperty("pageId").GetGuid().ShouldBe(page.Id);
        toLaptop.GetProperty("title").GetString().ShouldBe("Pay the rent");
        toLaptop.GetProperty("dueAt").GetDateTimeOffset().ShouldBe(Due);
        toLaptop.GetProperty("locale").GetString().ShouldBe("en");
        Message(phone, requests.Single(r => r.Uri.AbsolutePath.EndsWith("/phone", StringComparison.Ordinal))).GetProperty("locale").GetString().ShouldBe("nl");

        (await ReminderAsync(page.Id)).DeliveredAt.ShouldBe(Due);
        (await UseDbAsync(db => db.PushSubscriptions.Select(s => s.LastDeliveredAt).ToListAsync())).ShouldAllBe(at => at == Due);

        _clock.Advance(TimeSpan.FromMinutes(5));
        (await RoundAsync()).Handled.ShouldBe(0);
        _pushService.Requests.Count.ShouldBe(2, "sent once");
    }

    private async Task<(HttpClient Client, Guid Id)> LoginAgainAsync()
    {
        var client = _factory.CreateHttpsClient();
        (await client.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (client, _ownerId);
    }

    [Fact]
    public async Task Only_the_person_whose_reminder_it_is_gets_it()
    {
        await DeviceAsync(_owner, "owner");
        var (editor, editorId) = await PersonAsync(WorkspaceRole.Editor);
        await DeviceAsync(editor, "editor");
        var page = await TodoAsync();
        _clock.Advance(TimeSpan.FromHours(1));

        await RoundAsync();

        _pushService.Requests.ShouldHaveSingleItem().Uri.AbsolutePath.ShouldEndWith("/owner");
        (await UseDbAsync(db => db.Reminders.AnyAsync(r => r.UserId == editorId))).ShouldBeFalse();
        _ = page;
    }

    [Fact]
    public async Task A_title_is_cut_to_two_hundred_characters_never_through_a_character_made_of_two()
    {
        ReminderDelivery.Cut(new string('a', 200)).Length.ShouldBe(200);
        ReminderDelivery.Cut(new string('a', 250)).Length.ShouldBe(200);
        ReminderDelivery.Cut(new string('a', 199) + "😀" + "bbb").ShouldBe(new string('a', 199));

        var browser = await DeviceAsync(_owner, "laptop");
        await TodoAsync(title: new string('x', 400));
        _clock.Advance(TimeSpan.FromHours(1));
        await RoundAsync();

        Message(browser, _pushService.Requests.Single()).GetProperty("title").GetString()!.Length.ShouldBe(200);
    }

    // ---- not sent ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_done_to_do_does_not_remind()
    {
        await DeviceAsync(_owner, "laptop");
        var page = await TodoAsync();
        (await _owner.PatchJsonAsync($"/api/pages/{page.Id}/todo", new { completed = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).NotSent.ShouldBe(1);

        _pushService.Requests.ShouldBeEmpty();
        (await ReminderAsync(page.Id)).DeliveredAt.ShouldBe(Due);
    }

    [Fact]
    public async Task A_to_do_unticked_before_its_time_still_reminds()
    {
        await DeviceAsync(_owner, "laptop");
        var page = await TodoAsync();
        (await _owner.PatchJsonAsync($"/api/pages/{page.Id}/todo", new { completed = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _owner.PatchJsonAsync($"/api/pages/{page.Id}/todo", new { completed = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).Sent.ShouldBe(1);
    }

    [Fact]
    public async Task A_page_in_the_trash_or_below_one_does_not_remind()
    {
        await DeviceAsync(_owner, "laptop");
        var notebook = await FolderAsync("Notebook");
        var below = await TodoAsync("Below", parentId: notebook.Id);
        (await _owner.PostJsonAsync($"/api/pages/{notebook.Id}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var itself = await TodoAsync("In the trash itself");
        (await _owner.PostJsonAsync($"/api/pages/{itself.Id}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).NotSent.ShouldBe(2);

        _pushService.Requests.ShouldBeEmpty();
        (await ReminderAsync(below.Id)).DeliveredAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_reminder_that_no_longer_matches_its_to_do_is_not_sent()
    {
        await DeviceAsync(_owner, "laptop");
        var normal = await TodoAsync("No longer a to-do");
        var moved = await TodoAsync("Moved");
        // States a person's change never leaves behind (it moves or deletes the reminder), but the job checks them all the same.
        await UseDbAsync(db => db.Pages.Where(p => p.Id == normal.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsTodo, false)));
        await UseDbAsync(db => db.Pages.Where(p => p.Id == moved.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.DueAt, Due.AddDays(1))));
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).NotSent.ShouldBe(2);

        _pushService.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Someone_who_lost_access_is_never_told_the_title()
    {
        var notebook = await FolderAsync("Notebook");
        var page = await TodoAsync("Shared plan", parentId: notebook.Id);
        var (member, memberId) = await PersonAsync(WorkspaceRole.Viewer);
        var (guest, guestId) = await PersonAsync(sharedPage: notebook.Id);
        await DeviceAsync(member, "member");
        await DeviceAsync(guest, "guest");
        (await member.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await guest.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await UseDbAsync(db => db.WorkspaceMembers.Where(m => m.UserId == memberId).ExecuteDeleteAsync());
        await UseDbAsync(db => db.PageShares.Where(s => s.UserId == guestId).ExecuteDeleteAsync());
        _clock.Advance(TimeSpan.FromHours(1));

        var round = await RoundAsync();

        _pushService.Requests.ShouldBeEmpty();
        (await ReminderAsync(page.Id, memberId)).DeliveredAt.ShouldNotBeNull();
        (await ReminderAsync(page.Id, guestId)).DeliveredAt.ShouldNotBeNull();
        round.NotSent.ShouldBe(3, "the owner has no device, and the two who lost access are not told");
    }

    [Fact]
    public async Task A_reminder_more_than_a_day_late_is_not_sent_and_one_less_late_is()
    {
        await DeviceAsync(_owner, "laptop");
        var stale = await TodoAsync("Stale", due: Due);
        var late = await TodoAsync("Late", due: Due.AddHours(2));
        _clock.Advance(TimeSpan.FromHours(1) + ReminderDelivery.MaxLate + TimeSpan.FromMinutes(1));

        (await RoundAsync()).ShouldBe(new ReminderRound(Sent: 1, NotSent: 1, ToTryAgain: 0, GivenUp: 0));

        (await ReminderAsync(stale.Id)).DeliveredAt.ShouldNotBeNull();
        (await ReminderAsync(late.Id)).DeliveredAt.ShouldNotBeNull();
        _pushService.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Without_a_device_the_reminder_goes_and_turning_reminders_on_later_sends_no_old_ones()
    {
        var page = await TodoAsync();
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).NotSent.ShouldBe(1);
        await DeviceAsync(_owner, "laptop");
        (await RoundAsync()).Handled.ShouldBe(0);

        _pushService.Requests.ShouldBeEmpty();
        (await ReminderAsync(page.Id)).DeliveredAt.ShouldNotBeNull();
    }

    // ---- what the push service answers -----------------------------------------------------------------------------------

    [Fact]
    public async Task No_answer_from_any_device_is_tried_again_after_one_five_and_fifteen_minutes_and_then_given_up()
    {
        await DeviceAsync(_owner, "laptop");
        var page = await TodoAsync();
        _pushService.Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        _clock.Advance(TimeSpan.FromHours(1));

        foreach (var (wait, attempts) in new[] { (TimeSpan.Zero, 1), (TimeSpan.FromMinutes(1), 2), (TimeSpan.FromMinutes(5), 3) })
        {
            _clock.Advance(wait);
            (await RoundAsync()).ToTryAgain.ShouldBe(1);
            var waiting = await ReminderAsync(page.Id);
            (waiting.Attempts, waiting.DeliveredAt).ShouldBe((attempts, null));
            waiting.NextAttemptAt.ShouldBe(_clock.GetUtcNow() + ReminderDelivery.RetryAfter[attempts - 1]);

            _clock.Advance(ReminderDelivery.RetryAfter[attempts - 1] - TimeSpan.FromSeconds(1));
            (await RoundAsync()).Handled.ShouldBe(0, "not before its time");
            _clock.Advance(-(ReminderDelivery.RetryAfter[attempts - 1] - TimeSpan.FromSeconds(1)));
        }

        _clock.Advance(TimeSpan.FromMinutes(15));
        (await RoundAsync()).GivenUp.ShouldBe(1);
        (await ReminderAsync(page.Id)).DeliveredAt.ShouldNotBeNull();
        _pushService.Requests.Count.ShouldBe(4);
    }

    [Fact]
    public async Task One_device_that_took_it_is_enough_and_it_is_not_sent_again()
    {
        await DeviceAsync(_owner, "down");
        var (phoneClient, _) = await LoginAgainAsync();
        await DeviceAsync(phoneClient, "up");
        var page = await TodoAsync();
        _pushService.Answer = request => new HttpResponseMessage(request.Uri.AbsolutePath.EndsWith("/down", StringComparison.Ordinal)
            ? HttpStatusCode.ServiceUnavailable
            : HttpStatusCode.Created);
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).Sent.ShouldBe(1);
        _clock.Advance(TimeSpan.FromMinutes(30));
        (await RoundAsync()).Handled.ShouldBe(0);

        _pushService.Requests.Count.ShouldBe(2);
        (await ReminderAsync(page.Id)).Attempts.ShouldBe(0);
    }

    [Fact]
    public async Task A_device_its_push_service_no_longer_knows_is_deleted_and_a_refusal_is_given_up_at_once()
    {
        await DeviceAsync(_owner, "gone");
        var (phoneClient, _) = await LoginAgainAsync();
        await DeviceAsync(phoneClient, "refusing");
        await TodoAsync();
        _pushService.Answer = request => new HttpResponseMessage(request.Uri.AbsolutePath.EndsWith("/gone", StringComparison.Ordinal)
            ? HttpStatusCode.Gone
            : HttpStatusCode.BadRequest);
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).GivenUp.ShouldBe(1);

        (await UseDbAsync(db => db.PushSubscriptions.Select(s => s.Endpoint).ToListAsync())).ShouldBe(["https://fcm.googleapis.com/fcm/send/refusing"]);
    }

    // ---- rounds ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reminder_claimed_by_a_round_that_stopped_is_sent_once_its_lease_ends()
    {
        await DeviceAsync(_owner, "laptop");
        var page = await TodoAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        await UseDbAsync(db => db.Reminders.ExecuteUpdateAsync(s => s.SetProperty(r => r.NextAttemptAt, Due + ReminderDelivery.Lease)));

        (await RoundAsync()).Handled.ShouldBe(0);
        _clock.Advance(ReminderDelivery.Lease);
        (await RoundAsync()).Sent.ShouldBe(1);
        (await ReminderAsync(page.Id)).DeliveredAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Two_rounds_at_once_send_each_reminder_once()
    {
        var browser = await DeviceAsync(_owner, "laptop");
        var pages = new List<Guid>();
        for (var i = 0; i < 12; i++)
        {
            pages.Add((await TodoAsync($"To-do {i}")).Id);
        }

        _clock.Advance(TimeSpan.FromHours(1));

        var rounds = await Task.WhenAll(RoundAsync(), RoundAsync());

        rounds.Sum(r => r.Sent).ShouldBe(12);
        _pushService.Requests.Select(r => Message(browser, r).GetProperty("pageId").GetGuid()).Order().ShouldBe(pages.Order());
    }

    [Fact]
    public async Task A_round_takes_every_reminder_whose_time_has_come()
    {
        var pageIds = new List<Guid>();
        for (var i = 0; i < 30; i++)
        {
            var made = await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title = $"To-do {i}", isTodo = true });
            pageIds.Add((await made.Content.ReadFromJsonAsync<PageChange>())!.Page.Id);
        }

        await UseDbAsync(async db =>
        {
            await db.Pages.Where(p => pageIds.Contains(p.Id)).ExecuteUpdateAsync(s => s.SetProperty(p => p.DueAt, Due));
            db.Reminders.AddRange(pageIds.Select(id => ReminderRules.New(id, _ownerId, Due, Start)));
            return await db.SaveChangesAsync();
        });
        _clock.Advance(TimeSpan.FromHours(1));

        (await RoundAsync()).NotSent.ShouldBe(30, "no device: each goes without a message");

        (await UseDbAsync(db => db.Reminders.CountAsync(r => r.DeliveredAt == null))).ShouldBe(0);
    }

    // ---- changed while it is sent ----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_reminder_moved_while_it_is_sent_keeps_its_new_time_and_goes_off_then()
    {
        await DeviceAsync(_owner, "laptop");
        var page = await TodoAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        _pushService.WhileSending = async _ =>
        {
            _pushService.WhileSending = null;
            (await _owner.PatchJsonAsync($"/api/pages/{page.Id}/todo", new { dueAt = Iso(Due.AddDays(1)) })).StatusCode.ShouldBe(HttpStatusCode.OK);
        };

        (await RoundAsync()).Sent.ShouldBe(1);

        var moved = await ReminderAsync(page.Id);
        (moved.RemindAt, moved.DeliveredAt, moved.NextAttemptAt).ShouldBe((Due.AddDays(1), null, null), "not closed over the new time");
        _clock.Advance(TimeSpan.FromDays(1));
        (await RoundAsync()).Sent.ShouldBe(1);
        _pushService.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_reminder_set_again_while_a_failed_try_is_written_is_not_counted_as_a_try()
    {
        await DeviceAsync(_owner, "laptop");
        var page = await TodoAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        _pushService.Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        _pushService.WhileSending = async _ =>
        {
            _pushService.WhileSending = null;
            (await _owner.PatchJsonAsync($"/api/pages/{page.Id}/todo", new { dueAt = Iso(Due.AddHours(2)) })).StatusCode.ShouldBe(HttpStatusCode.OK);
        };

        (await RoundAsync()).ToTryAgain.ShouldBe(1);

        var again = await ReminderAsync(page.Id);
        (again.RemindAt, again.Attempts, again.NextAttemptAt).ShouldBe((Due.AddHours(2), 0, null));
    }

    [Fact]
    public async Task A_reminder_turned_off_or_deleted_while_it_is_sent_leaves_the_rest_of_the_round()
    {
        var browser = await DeviceAsync(_owner, "laptop");
        var off = await TodoAsync("Turned off", Due);
        var cleared = await TodoAsync("Cleared", Due.AddMinutes(1));
        var kept = await TodoAsync("Kept", Due.AddMinutes(2));
        _clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(2));
        _pushService.WhileSending = async request =>
        {
            var pageId = Message(browser, request).GetProperty("pageId").GetGuid();
            if (pageId == off.Id)
            {
                (await _owner.DeleteJsonAsync($"/api/pages/{off.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }
            else if (pageId == cleared.Id)
            {
                (await _owner.PatchJsonAsync($"/api/pages/{cleared.Id}/todo", new { dueAt = (string?)null })).StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        };

        (await RoundAsync()).Sent.ShouldBe(3, "each was sent before it went");

        (await ReminderAsync(kept.Id)).DeliveredAt.ShouldNotBeNull("the round went on");
        (await UseDbAsync(db => db.Reminders.CountAsync())).ShouldBe(1);
    }

    [Fact]
    public async Task A_reminder_that_fails_unexpectedly_is_tried_again_later_and_the_others_still_go()
    {
        await DeviceAsync(_owner, "laptop");
        var first = await TodoAsync("First", Due);
        var second = await TodoAsync("Second", Due.AddMinutes(1));
        _clock.Advance(TimeSpan.FromHours(2));
        _pushService.WhileSending = _ =>
        {
            _pushService.WhileSending = null;
            throw new InvalidOperationException("broken");
        };

        (await RoundAsync()).ShouldBe(new ReminderRound(Sent: 1, NotSent: 0, ToTryAgain: 1, GivenUp: 0));
        (await ReminderAsync(first.Id)).ShouldSatisfyAllConditions(
            r => r.Attempts.ShouldBe(1),
            r => r.DeliveredAt.ShouldBeNull());
        (await ReminderAsync(second.Id)).DeliveredAt.ShouldNotBeNull();

        _clock.Advance(ReminderDelivery.RetryAfter[0]);
        (await RoundAsync()).Sent.ShouldBe(1);
        (await ReminderAsync(first.Id)).DeliveredAt.ShouldNotBeNull();
    }
}
