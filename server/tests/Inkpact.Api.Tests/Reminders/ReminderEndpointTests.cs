using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Reminders;

/// <summary>
/// A person's reminder of a to-do (run 2.6, decision 1): made for whoever sets a due date, turned on and off with
/// <c>PUT</c> and <c>DELETE /api/pages/{id}/reminder</c> by anyone who may see the to-do, never set off for a time already
/// past, and shown in that person's tree only.
/// </summary>
public class ReminderEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = MutableTimeProvider.Today(10);
    private static readonly DateTimeOffset Tomorrow = Now.AddDays(1);

    private readonly MutableTimeProvider _clock = new(Now);
    private InkpactFactory _factory = null!;
    private HttpClient _owner = null!;
    private Guid _ownerId;
    private Guid _workspaceId;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), time: _clock);
        _owner = await _factory.SignedInClientAsync();
        _workspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        _ownerId = await UseDbAsync(db => db.Users.Select(u => u.Id).SingleAsync());
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    private static string Iso(DateTimeOffset time) => time.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<PageDto> CreateAsync(string title = "Plan", bool isTodo = true, Guid? parentId = null, bool folder = false)
    {
        var response = await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, isTodo, parentId, kind = folder ? "folder" : "page" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page;
    }

    private static async Task<PageDto> ChangeTodoAsync(HttpClient client, Guid pageId, object body)
    {
        var response = await client.PatchJsonAsync($"/api/pages/{pageId}/todo", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page;
    }

    private Task<List<Reminder>> RemindersAsync(Guid pageId) =>
        UseDbAsync(db => db.Reminders.AsNoTracking().Where(r => r.PageId == pageId).ToListAsync());

    private Task<Reminder?> ReminderOfAsync(Guid pageId, Guid userId) =>
        UseDbAsync(db => db.Reminders.AsNoTracking().SingleOrDefaultAsync(r => r.PageId == pageId && r.UserId == userId));

    private Task<long> TreeVersionAsync() => UseDbAsync(db => db.Workspaces.Where(w => w.Id == _workspaceId).Select(w => w.TreeVersion).SingleAsync());

    /// <summary>Someone signed in on their own client: a member with a role, or someone with a share on one page only.</summary>
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(WorkspaceRole? member = null, (Guid PageId, WorkspaceRole Role)? share = null)
    {
        var email = $"person-{Guid.NewGuid():N}@example.com";
        var id = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = "Person", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = Now };
            db.Users.Add(user);
            if (member is { } role)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = role, CreatedAt = Now });
            }

            if (share is { } given)
            {
                db.PageShares.Add(new PageShare { PageId = given.PageId, UserId = user.Id, Role = given.Role, CreatedById = _ownerId, CreatedAt = Now, UpdatedAt = Now });
            }

            await db.SaveChangesAsync();
            return user.Id;
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (client, id);
    }

    private async Task<JsonElement?> TreeEntryAsync(HttpClient client, Guid pageId)
    {
        var tree = await client.GetFromJsonAsync<JsonElement>($"/api/workspaces/{_workspaceId}/pages");
        return tree.GetProperty("pages").EnumerateArray().Cast<JsonElement?>().SingleOrDefault(p => p!.Value.GetProperty("id").GetGuid() == pageId);
    }

    private static bool HasReminder(JsonElement? page) => page!.Value.TryGetProperty("reminder", out var value) && value.GetBoolean();

    // ---- a due date reminds whoever sets it ------------------------------------------------------------------------------

    [Fact]
    public async Task Setting_a_due_date_reminds_the_one_who_sets_it_and_nobody_else()
    {
        var page = await CreateAsync();
        var (editor, editorId) = await PersonAsync(WorkspaceRole.Editor);

        var answered = await ChangeTodoAsync(editor, page.Id, new { dueAt = Iso(Tomorrow) });

        answered.Reminder.ShouldBeTrue();
        var reminder = (await RemindersAsync(page.Id)).ShouldHaveSingleItem();
        (reminder.UserId, reminder.RemindAt, reminder.DeliveredAt).ShouldBe((editorId, Tomorrow, null));
        HasReminder(await TreeEntryAsync(editor, page.Id)).ShouldBeTrue();
        HasReminder(await TreeEntryAsync(_owner, page.Id)).ShouldBeFalse("the owner did not ask");
    }

    [Fact]
    public async Task A_normal_page_made_a_to_do_with_a_due_date_in_one_change_reminds_the_one_who_made_it()
    {
        var page = await CreateAsync(isTodo: false);

        (await ChangeTodoAsync(_owner, page.Id, new { isTodo = true, dueAt = Iso(Tomorrow) })).Reminder.ShouldBeTrue();

        (await ReminderOfAsync(page.Id, _ownerId)).ShouldNotBeNull().RemindAt.ShouldBe(Tomorrow);
    }

    [Fact]
    public async Task A_due_date_set_in_the_past_is_stored_as_delivered_so_it_never_goes_off()
    {
        var page = await CreateAsync();

        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Now.AddHours(-2)) });

        var reminder = (await ReminderOfAsync(page.Id, _ownerId)).ShouldNotBeNull();
        reminder.DeliveredAt.ShouldBe(Now);
        HasReminder(await TreeEntryAsync(_owner, page.Id)).ShouldBeTrue("the bell is on: moving the date sets it off again");
    }

    [Fact]
    public async Task A_due_date_moved_into_the_past_does_not_set_a_reminder_off()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });

        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Now.AddMinutes(-5)) });

        var reminder = (await ReminderOfAsync(page.Id, _ownerId)).ShouldNotBeNull();
        (reminder.RemindAt, reminder.DeliveredAt).ShouldBe((Now.AddMinutes(-5), Now));
    }

    [Fact]
    public async Task Someone_who_turned_the_reminder_off_is_not_reminded_again_when_the_due_date_moves()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });
        (await _owner.DeleteJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow.AddDays(1)) })).Reminder.ShouldBeFalse();

        (await RemindersAsync(page.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_tick_answers_whether_the_one_who_ticks_has_a_reminder()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });
        var (editor, _) = await PersonAsync(WorkspaceRole.Editor);

        (await ChangeTodoAsync(_owner, page.Id, new { completed = true })).Reminder.ShouldBeTrue();
        (await ChangeTodoAsync(editor, page.Id, new { completed = false })).Reminder.ShouldBeFalse();
    }

    // ---- the bell ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_viewer_turns_their_own_reminder_on_and_off()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });
        var (viewer, viewerId) = await PersonAsync(WorkspaceRole.Viewer);
        var before = await TreeVersionAsync();

        (await viewer.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ReminderOfAsync(page.Id, viewerId)).ShouldNotBeNull().ShouldSatisfyAllConditions(
            r => r.RemindAt.ShouldBe(Tomorrow),
            r => r.DeliveredAt.ShouldBeNull());
        HasReminder(await TreeEntryAsync(viewer, page.Id)).ShouldBeTrue();
        (await TreeVersionAsync()).ShouldBeGreaterThan(before, "the tree says who has a reminder");

        (await viewer.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RemindersAsync(page.Id)).Count.ShouldBe(2, "on twice is still one each");

        (await viewer.DeleteJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await viewer.DeleteJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ReminderOfAsync(page.Id, viewerId)).ShouldBeNull();
        (await ReminderOfAsync(page.Id, _ownerId)).ShouldNotBeNull("the owner's own is not touched");
        HasReminder(await TreeEntryAsync(viewer, page.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task Someone_with_a_share_only_may_be_reminded_of_a_shared_to_do()
    {
        var notebook = await CreateAsync("Notebook", isTodo: false, folder: true);
        var page = await CreateAsync(parentId: notebook.Id);
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });
        var (guest, guestId) = await PersonAsync(share: (notebook.Id, WorkspaceRole.Viewer));

        (await guest.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ReminderOfAsync(page.Id, guestId)).ShouldNotBeNull();
        HasReminder(await TreeEntryAsync(guest, page.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task Someone_who_may_not_see_the_page_is_told_it_is_not_there()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });
        var (stranger, _) = await PersonAsync();

        (await stranger.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.DeleteJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _owner.PutJsonAsync($"/api/pages/{Guid.NewGuid()}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_reminder_is_refused_for_a_page_that_is_no_to_do_has_no_due_date_or_is_in_the_trash()
    {
        var normal = await CreateAsync(isTodo: false);
        var undated = await CreateAsync();
        var trashed = await CreateAsync();
        await ChangeTodoAsync(_owner, trashed.Id, new { dueAt = Iso(Tomorrow) });
        (await _owner.DeleteJsonAsync($"/api/pages/{trashed.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await _owner.PostJsonAsync($"/api/pages/{trashed.Id}/trash", new { expectedVersion = trashed.Version })).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var (pageId, code) in new[] { (normal.Id, "page_not_todo"), (undated.Id, "reminder_no_due"), (trashed.Id, "page_in_trash") })
        {
            var response = await _owner.PutJsonAsync($"/api/pages/{pageId}/reminder");
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await response.ReadErrorAsync()).Code.ShouldBe(code);
        }

        (await UseDbAsync(db => db.Reminders.CountAsync())).ShouldBe(0);
        (await _owner.DeleteJsonAsync($"/api/pages/{normal.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Turning_on_a_reminder_that_went_off_sets_it_off_again_only_for_a_time_still_to_come()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });
        await UseDbAsync(db => db.Reminders.ExecuteUpdateAsync(s => s
            .SetProperty(r => r.DeliveredAt, Now)
            .SetProperty(r => r.Attempts, 2)
            .SetProperty(r => r.NextAttemptAt, Now)));

        (await _owner.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var again = (await ReminderOfAsync(page.Id, _ownerId)).ShouldNotBeNull();
        (again.DeliveredAt, again.Attempts, again.NextAttemptAt).ShouldBe((null, 0, null));

        _clock.Advance(TimeSpan.FromDays(2)); // the due date has passed
        await UseDbAsync(db => db.Reminders.ExecuteUpdateAsync(s => s.SetProperty(r => r.DeliveredAt, Tomorrow)));
        (await _owner.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ReminderOfAsync(page.Id, _ownerId)).ShouldNotBeNull().DeliveredAt.ShouldBe(Tomorrow, "a time that has passed sets nothing off");
    }

    [Fact]
    public async Task An_overdue_to_do_whose_bell_is_turned_on_is_stored_as_delivered()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Now.AddHours(-1)) });
        var (editor, editorId) = await PersonAsync(WorkspaceRole.Editor);

        (await editor.PutJsonAsync($"/api/pages/{page.Id}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ReminderOfAsync(page.Id, editorId)).ShouldNotBeNull().DeliveredAt.ShouldBe(Now);
    }

    // ---- where the flag is, and where it is not ----------------------------------------------------------------------------

    [Fact]
    public async Task Only_a_persons_own_tree_says_they_have_a_reminder_and_never_for_a_normal_page()
    {
        var page = await CreateAsync();
        await ChangeTodoAsync(_owner, page.Id, new { dueAt = Iso(Tomorrow) });

        var json = await _owner.GetStringAsync($"/api/workspaces/{_workspaceId}/pages");
        json.ShouldContain("\"reminder\":true");
        (await _owner.GetStringAsync($"/api/pages/{page.Id}")).ShouldNotContain("\"reminder\"");

        var plain = await CreateAsync(isTodo: false);
        HasReminder(await TreeEntryAsync(_owner, plain.Id)).ShouldBeFalse();
        (await TreeEntryAsync(_owner, plain.Id))!.Value.TryGetProperty("reminder", out _).ShouldBeFalse("written only when true");

        (await _owner.PostJsonAsync($"/api/pages/{page.Id}/trash", new { expectedVersion = page.Version })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _owner.GetStringAsync($"/api/workspaces/{_workspaceId}/trash")).ShouldNotContain("\"reminder\"");
    }
}
