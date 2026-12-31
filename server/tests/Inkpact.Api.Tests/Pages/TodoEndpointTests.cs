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

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// A page's to-do fields over REST (run 2.5): <c>PATCH /api/pages/{id}/todo</c> changes the fields it names and no others,
/// last write wins per field, and the tree, a page and every change's answer carry them for a to-do only.
/// </summary>
public class TodoEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Due = new(2027, 3, 1, 9, 30, 0, TimeSpan.Zero);

    private readonly MutableTimeProvider _clock = new(MutableTimeProvider.Today(10));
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

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response) => (await response.Content.ReadFromJsonAsync<T>())!;

    private async Task<PageDto> CreateAsync(string title, Guid? parentId = null, bool? isTodo = null, bool folder = false)
    {
        var response = await _owner.PostJsonAsync($"/api/workspaces/{_workspaceId}/pages", new { title, parentId, isTodo, kind = folder ? "folder" : "page" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await ReadAsync<PageChange>(response)).Page;
    }

    private Task<HttpResponseMessage> ChangeAsync(Guid pageId, object body, HttpClient? client = null) =>
        (client ?? _owner).PatchJsonAsync($"/api/pages/{pageId}/todo", body);

    private async Task<PageDto> ChangedAsync(Guid pageId, object body)
    {
        var response = await ChangeAsync(pageId, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var change = await ReadAsync<PageChange>(response);
        change.Conflict.ShouldBeFalse();
        return change.Page;
    }

    private Task<Page> StoredAsync(Guid pageId) => UseDbAsync(db => db.Pages.AsNoTracking().SingleAsync(p => p.Id == pageId));

    private Task<long> TreeVersionAsync() => UseDbAsync(db => db.Workspaces.Where(w => w.Id == _workspaceId).Select(w => w.TreeVersion).SingleAsync());

    /// <summary>Someone signed in on their own client: a member with <paramref name="member"/>, or, with a share, someone with that share only.</summary>
    private async Task<HttpClient> PersonAsync(WorkspaceRole? member = null, (Guid PageId, WorkspaceRole Role)? share = null)
    {
        var email = $"person-{Guid.NewGuid():N}@example.com";
        await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = "Person", PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            if (member is { } role)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = role, CreatedAt = DateTimeOffset.UtcNow });
            }

            if (share is { } given)
            {
                db.PageShares.Add(new PageShare
                {
                    PageId = given.PageId,
                    UserId = user.Id,
                    Role = given.Role,
                    CreatedById = _ownerId,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            }

            await db.SaveChangesAsync();
            return 0;
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return client;
    }

    private async Task AddReminderAsync(Guid pageId, DateTimeOffset at, DateTimeOffset? deliveredAt = null, Guid? userId = null) =>
        await UseDbAsync(async db =>
        {
            db.Reminders.Add(new Reminder { PageId = pageId, UserId = userId ?? _ownerId, RemindAt = at, DeliveredAt = deliveredAt, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

    /// <summary>Another account, only to hold a reminder of its own (one per person per page, run 2.6).</summary>
    private Task<Guid> OtherUserAsync() => UseDbAsync(async db =>
    {
        var user = new User { Email = $"other-{Guid.NewGuid():N}@example.com", DisplayName = "Other", PasswordHash = "x", CreatedAt = DateTimeOffset.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    });

    private Task<List<Reminder>> RemindersAsync(Guid pageId) =>
        UseDbAsync(db => db.Reminders.AsNoTracking().Where(r => r.PageId == pageId).OrderBy(r => r.RemindAt).ToListAsync());

    // ---- changing the fields -------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_page_becomes_a_to_do_gets_a_due_date_is_completed_and_becomes_a_page_again()
    {
        var page = await CreateAsync("Plan");

        var todo = await ChangedAsync(page.Id, new { isTodo = true });
        (todo.IsTodo, todo.CompletedAt, todo.DueAt).ShouldBe((true, null, null));

        var dated = await ChangedAsync(page.Id, new { dueAt = "2027-03-01T10:30:00+01:00" });
        dated.DueAt.ShouldBe(Due);

        var done = await ChangedAsync(page.Id, new { completed = true });
        done.CompletedAt.ShouldBe(_clock.GetUtcNow());
        done.DueAt.ShouldBe(Due);

        var undone = await ChangedAsync(page.Id, new { completed = false });
        (undone.IsTodo, undone.CompletedAt, undone.DueAt).ShouldBe((true, null, Due));

        await ChangedAsync(page.Id, new { completed = true });
        var normal = await ChangedAsync(page.Id, new { isTodo = false });
        (normal.IsTodo, normal.CompletedAt, normal.DueAt).ShouldBe((false, null, null));

        var stored = await StoredAsync(page.Id);
        (stored.IsTodo, stored.CompletedAt, stored.DueAt).ShouldBe((false, null, null));
    }

    [Fact]
    public async Task Several_fields_change_in_one_request()
    {
        var page = await CreateAsync("Plan");

        var changed = await ChangedAsync(page.Id, new { isTodo = true, completed = true, dueAt = "2027-03-01T09:30:00Z" });

        (changed.IsTodo, changed.CompletedAt, changed.DueAt).ShouldBe((true, _clock.GetUtcNow(), Due));
    }

    [Fact]
    public async Task Completing_a_done_to_do_again_keeps_the_time_it_was_done()
    {
        var page = await CreateAsync("Plan", isTodo: true);
        var first = (await ChangedAsync(page.Id, new { completed = true })).CompletedAt;

        _clock.Advance(TimeSpan.FromHours(2));
        var again = await ChangedAsync(page.Id, new { completed = true });

        again.CompletedAt.ShouldBe(first);
    }

    [Fact]
    public async Task A_field_that_is_not_named_stays_and_a_null_due_date_is_cleared()
    {
        var page = await CreateAsync("Plan", isTodo: true);
        await ChangedAsync(page.Id, new { dueAt = "2027-03-01T09:30:00Z" });

        (await ChangedAsync(page.Id, new { completed = true })).DueAt.ShouldBe(Due);
        (await ChangedAsync(page.Id, new { isTodo = true })).DueAt.ShouldBe(Due);

        var cleared = await ChangedAsync(page.Id, new { dueAt = (string?)null });
        cleared.DueAt.ShouldBeNull();
        cleared.CompletedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Two_changes_to_different_fields_both_stay()
    {
        // Two devices that read the page before either change: last write wins per field, not per page.
        var page = await CreateAsync("Plan", isTodo: true);

        await ChangedAsync(page.Id, new { completed = true });
        await ChangedAsync(page.Id, new { dueAt = "2027-03-01T09:30:00Z" });

        var stored = await StoredAsync(page.Id);
        stored.CompletedAt.ShouldBe(_clock.GetUtcNow());
        stored.DueAt.ShouldBe(Due);
    }

    [Fact]
    public async Task A_due_date_is_kept_to_the_millisecond_in_utc()
    {
        var page = await CreateAsync("Plan", isTodo: true);

        var changed = await ChangedAsync(page.Id, new { dueAt = "2027-03-01T10:30:00.1234567+01:00" });

        changed.DueAt.ShouldBe(Due.AddMilliseconds(123));
        changed.DueAt!.Value.Offset.ShouldBe(TimeSpan.Zero);
        (await StoredAsync(page.Id)).DueAt.ShouldBe(Due.AddMilliseconds(123));
    }

    [Fact]
    public async Task A_change_raises_the_tree_version_and_the_time_of_change_but_not_the_pages_version()
    {
        var page = await CreateAsync("Plan");
        var treeVersion = await TreeVersionAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));

        var changed = await ChangedAsync(page.Id, new { isTodo = true, completed = true });

        changed.Version.ShouldBe(page.Version);
        changed.UpdatedAt.ShouldBe(_clock.GetUtcNow());
        (await TreeVersionAsync()).ShouldBeGreaterThan(treeVersion);

        // A rename sent with the version read before the tick is no conflict.
        var renamed = await _owner.PatchJsonAsync($"/api/pages/{page.Id}", new { title = "Plan B", expectedVersion = page.Version });
        (await ReadAsync<PageChange>(renamed)).Conflict.ShouldBeFalse();
    }

    [Fact]
    public async Task A_change_that_changes_nothing_leaves_the_time_of_change()
    {
        var page = await CreateAsync("Plan", isTodo: true);
        _clock.Advance(TimeSpan.FromMinutes(5));

        var unchanged = await ChangedAsync(page.Id, new { isTodo = true, completed = false, dueAt = (string?)null });

        unchanged.UpdatedAt.ShouldBe(page.UpdatedAt);
    }

    // ---- refusals ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{}""", "todo_invalid", null)]
    [InlineData("""{"dueAt":"2027-03-01T09:30:00"}""", "todo_due_invalid", "dueAt")]
    [InlineData("""{"dueAt":"2027-03-01"}""", "todo_due_invalid", "dueAt")]
    [InlineData("""{"dueAt":"next tuesday"}""", "todo_due_invalid", "dueAt")]
    [InlineData("""{"dueAt":"1969-12-31T23:59:59.999Z"}""", "todo_due_invalid", "dueAt")]
    [InlineData("""{"dueAt":"9999-12-31T23:00:00-05:00"}""", "todo_due_invalid", "dueAt")]
    [InlineData("""{"dueAt":"2027-02-30T09:30:00Z"}""", "todo_due_invalid", "dueAt")]
    [InlineData("""{"dueAt":1790000000000}""", "todo_due_invalid", "dueAt")]
    public async Task A_request_that_names_nothing_or_a_due_date_that_is_not_a_time_with_an_offset_is_refused(string body, string code, string? field)
    {
        var page = await CreateAsync("Plan", isTodo: true);

        var response = await SendRawAsync(page.Id, body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).ShouldBe(new ApiError(code, field));
        (await StoredAsync(page.Id)).DueAt.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"dueAt":"1970-01-01T00:00:00Z"}""")]
    [InlineData("""{"dueAt":"9999-12-31T23:59:59.999Z"}""")]
    [InlineData("""{"dueAt":"2027-03-01T10:30+01:00"}""")]
    public async Task The_due_dates_at_the_ends_of_the_range_and_without_seconds_are_taken(string body)
    {
        var page = await CreateAsync("Plan", isTodo: true);

        (await SendRawAsync(page.Id, body)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<HttpResponseMessage> SendRawAsync(Guid pageId, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/pages/{pageId}/todo")
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(CsrfProtection.HeaderName, (await _owner.GetStateAsync()).CsrfToken);
        return await _owner.SendAsync(request);
    }

    [Fact]
    public async Task Completing_or_dating_a_page_that_is_not_a_to_do_is_refused_and_clearing_is_not()
    {
        var page = await CreateAsync("Plan");

        foreach (var body in new object[] { new { completed = true }, new { dueAt = "2027-03-01T09:30:00Z" }, new { isTodo = false, completed = true } })
        {
            var response = await ChangeAsync(page.Id, body);
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await response.ReadErrorAsync()).ShouldBe(new ApiError("page_not_todo"));
        }

        // A tick taken back on one device after another made the page a normal one: what it asks for is there already.
        (await ChangeAsync(page.Id, new { completed = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ChangeAsync(page.Id, new { dueAt = (string?)null })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await StoredAsync(page.Id)).IsTodo.ShouldBeFalse();
    }

    [Fact]
    public async Task A_page_in_the_trash_or_below_one_is_refused()
    {
        var notebook = await CreateAsync("Notebook", folder: true);
        var child = await CreateAsync("Plan", notebook.Id, isTodo: true);
        (await _owner.PostJsonAsync($"/api/pages/{notebook.Id}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var id in new[] { notebook.Id, child.Id })
        {
            var response = await ChangeAsync(id, new { completed = true, isTodo = true });
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await response.ReadErrorAsync()).ShouldBe(new ApiError("page_in_trash"));
        }
    }

    [Fact]
    public async Task A_viewer_is_refused_someone_without_a_role_is_not_told_and_an_editor_through_a_share_may()
    {
        var notebook = await CreateAsync("Household", folder: true);
        var todo = await CreateAsync("Groceries", notebook.Id, isTodo: true);
        var outside = await CreateAsync("Private", isTodo: true);

        var viewer = await PersonAsync(member: WorkspaceRole.Viewer);
        (await ChangeAsync(todo.Id, new { completed = true }, viewer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var shareViewer = await PersonAsync(share: (notebook.Id, WorkspaceRole.Viewer));
        (await ChangeAsync(todo.Id, new { completed = true }, shareViewer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var shareEditor = await PersonAsync(share: (notebook.Id, WorkspaceRole.Editor));
        (await ChangeAsync(todo.Id, new { completed = true }, shareEditor)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ChangeAsync(outside.Id, new { completed = true }, shareEditor)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var stranger = await PersonAsync();
        (await ChangeAsync(todo.Id, new { isTodo = false }, stranger)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ChangeAsync(Guid.NewGuid(), new { isTodo = true })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await StoredAsync(todo.Id)).IsTodo.ShouldBeTrue();
        (await StoredAsync(outside.Id)).CompletedAt.ShouldBeNull();
    }

    // ---- reminders -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_reminder_follows_a_moved_due_date_and_goes_off_again_also_one_that_had_drifted()
    {
        var page = await CreateAsync("Plan", isTodo: true);
        await ChangedAsync(page.Id, new { dueAt = "2027-03-01T09:30:00Z" }); // the owner's reminder, at the due date
        var (delivered, drifted) = (await OtherUserAsync(), await OtherUserAsync());
        await AddReminderAsync(page.Id, Due, deliveredAt: Due, userId: delivered);
        await AddReminderAsync(page.Id, Due.AddHours(-1), userId: drifted);

        await ChangedAsync(page.Id, new { dueAt = "2027-03-02T09:30:00Z" });

        var reminders = await RemindersAsync(page.Id);
        reminders.Single(r => r.UserId == _ownerId).RemindAt.ShouldBe(Due.AddDays(1));
        reminders.Single(r => r.UserId == delivered).ShouldSatisfyAllConditions(
            r => r.RemindAt.ShouldBe(Due.AddDays(1)),
            r => r.DeliveredAt.ShouldBeNull("moved to a time still to come, it goes off again"));
        reminders.Single(r => r.UserId == drifted).RemindAt.ShouldBe(Due.AddDays(1), "not at the due date, its bell would stay on and never ring");
        reminders.ShouldAllBe(r => r.DeliveredAt == null);
    }

    [Fact]
    public async Task A_completion_leaves_the_reminders_and_a_cleared_due_date_deletes_them_delivered_too()
    {
        var page = await CreateAsync("Plan", isTodo: true);
        await ChangedAsync(page.Id, new { dueAt = "2027-03-01T09:30:00Z" });
        await AddReminderAsync(page.Id, Due, deliveredAt: Due, userId: await OtherUserAsync());

        await ChangedAsync(page.Id, new { completed = true });
        (await RemindersAsync(page.Id)).Select(r => r.RemindAt).ShouldBe([Due, Due]);

        await ChangedAsync(page.Id, new { dueAt = (string?)null });
        (await RemindersAsync(page.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_to_do_made_a_normal_page_loses_every_reminder_delivered_too()
    {
        var page = await CreateAsync("Plan", isTodo: true);
        await ChangedAsync(page.Id, new { dueAt = "2027-03-01T09:30:00Z" });
        await AddReminderAsync(page.Id, Due.AddHours(-1), userId: await OtherUserAsync());
        await AddReminderAsync(page.Id, Due.AddDays(-1), deliveredAt: Due.AddDays(-1), userId: await OtherUserAsync());

        await ChangedAsync(page.Id, new { isTodo = false });

        (await RemindersAsync(page.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_to_do_without_a_due_date_made_a_normal_page_loses_its_reminder()
    {
        var page = await CreateAsync("Plan", isTodo: true);
        await AddReminderAsync(page.Id, Due);

        await ChangedAsync(page.Id, new { isTodo = false });

        (await RemindersAsync(page.Id)).ShouldBeEmpty();
    }

    // ---- the fields in answers -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_new_page_can_start_as_a_to_do()
    {
        var todo = await CreateAsync("Plan", isTodo: true);
        var page = await CreateAsync("Notes", isTodo: false);

        todo.IsTodo.ShouldBeTrue();
        page.IsTodo.ShouldBeFalse();
        (await StoredAsync(todo.Id)).IsTodo.ShouldBeTrue();
    }

    [Fact]
    public async Task The_tree_the_trash_and_a_page_carry_the_fields_of_a_to_do_and_none_for_a_page()
    {
        var notebook = await CreateAsync("Notebook", folder: true);
        var todo = await CreateAsync("Plan", notebook.Id, isTodo: true);
        await ChangedAsync(todo.Id, new { completed = true, dueAt = "2027-03-01T09:30:00Z" });
        var trashed = await CreateAsync("Old", isTodo: true);
        (await _owner.PostJsonAsync($"/api/pages/{trashed.Id}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var tree = JsonDocument.Parse(await _owner.GetStringAsync($"/api/workspaces/{_workspaceId}/pages")).RootElement.GetProperty("pages");
        var plan = tree.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == todo.Id);
        plan.GetProperty("isTodo").GetBoolean().ShouldBeTrue();
        plan.GetProperty("completedAt").GetDateTimeOffset().ShouldBe(_clock.GetUtcNow());
        plan.GetProperty("dueAt").GetDateTimeOffset().ShouldBe(Due);
        var plain = tree.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == notebook.Id);
        plain.TryGetProperty("isTodo", out _).ShouldBeFalse();
        plain.TryGetProperty("completedAt", out _).ShouldBeFalse();
        plain.TryGetProperty("dueAt", out _).ShouldBeFalse();

        var trash = await ReadAsync<List<PageDto>>(await _owner.GetAsync($"/api/workspaces/{_workspaceId}/trash"));
        trash.Single().IsTodo.ShouldBeTrue();

        var detail = await ReadAsync<PageDetail>(await _owner.GetAsync($"/api/pages/{todo.Id}"));
        (detail.Page.IsTodo, detail.Page.CompletedAt, detail.Page.DueAt).ShouldBe((true, _clock.GetUtcNow(), Due));
    }

    [Fact]
    public async Task Someone_with_a_share_sees_the_fields_in_their_tree()
    {
        var notebook = await CreateAsync("Household", folder: true);
        var todo = await CreateAsync("Groceries", notebook.Id, isTodo: true);
        await ChangedAsync(todo.Id, new { dueAt = "2027-03-01T09:30:00Z" });
        var person = await PersonAsync(share: (notebook.Id, WorkspaceRole.Viewer));

        var tree = await ReadAsync<TreeDto>(await person.GetAsync($"/api/workspaces/{_workspaceId}/pages"));

        var page = tree.Pages.Single(p => p.Id == todo.Id);
        (page.IsTodo, page.DueAt).ShouldBe((true, Due));
    }
}
