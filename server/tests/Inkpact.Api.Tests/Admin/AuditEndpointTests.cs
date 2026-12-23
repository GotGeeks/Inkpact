using System.Net;
using System.Reflection;
using Inkpact.Api.Admin;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Tests.Admin;

/// <summary>The security log as the administrator reads it (run 2.9).</summary>
public class AuditEndpointTests(PostgresFixture postgres) : AdminTestBase(postgres)
{
    private static readonly string[] AllKinds = [AuditKinds.SigningIn, AuditKinds.Accounts, AuditKinds.Sharing, AuditKinds.Workspaces];

    private Task<AuditPage> LogAsync(string query = "") => GetAsync<AuditPage>($"audit{query}");

    private Task AddAsync(params AuditEvent[] events) => UseDbAsync(async db =>
    {
        foreach (var added in events)
        {
            db.AuditEvents.Add(added); // one at a time, so that they are numbered in this order
            await db.SaveChangesAsync();
        }

        return 0;
    });

    private AuditEvent Event(string type, Guid? person = null, string? email = null, Guid? workspace = null, Guid? page = null) =>
        new() { Type = type, OccurredAt = Time.GetUtcNow(), UserId = person, Email = email, WorkspaceId = workspace, PageId = page };

    [Fact]
    public void Every_type_of_event_has_one_kind()
    {
        var types = typeof(AuditEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).ToList();

        AllKinds.SelectMany(kind => AuditKinds.TypesOf(kind)!).ShouldBe(types, ignoreOrder: true);
    }

    [Fact]
    public async Task The_pages_of_the_log_have_no_gap_and_no_double_also_with_equal_times_and_new_events()
    {
        await AddAsync([.. Enumerable.Range(0, 120).Select(i => Event(i % 2 == 0 ? AuditEventTypes.Logout : AuditEventTypes.LoginSucceeded, Jos.UserId))]);
        var all = await UseDbAsync(db => db.AuditEvents.OrderByDescending(e => e.Id).Select(e => e.Id).ToListAsync());

        var read = new List<long>();
        var sizes = new List<int>();
        long? next = null;
        do
        {
            var page = await LogAsync(next is null ? "" : $"?before={next}");
            sizes.Add(page.Events.Count);
            read.AddRange(page.Events.Select(e => e.Id));
            next = page.Next;
            await AddAsync(Event(AuditEventTypes.Logout, Jos.UserId)); // while they read
        }
        while (next is not null);

        read.ShouldBe(all);
        sizes[..2].ShouldBe([50, 50]);
    }

    [Fact]
    public async Task A_log_that_ends_with_a_full_page_says_that_it_ends()
    {
        await UseDbAsync(db => db.AuditEvents.ExecuteDeleteAsync());
        await AddAsync([.. Enumerable.Range(0, 50).Select(_ => Event(AuditEventTypes.Logout))]);

        var page = await LogAsync();

        (page.Events.Count, page.Next).ShouldBe((50, null));
    }

    [Fact]
    public async Task A_kind_has_only_its_own_events()
    {
        await UseDbAsync(db => db.AuditEvents.ExecuteDeleteAsync());
        await AddAsync(Event(AuditEventTypes.LoginFailed), Event(AuditEventTypes.AccountBlocked), Event(AuditEventTypes.LinkOpened), Event(AuditEventTypes.InviteCreated), Event("from_the_future"));

        foreach (var (kind, type) in AllKinds.Zip([AuditEventTypes.LoginFailed, AuditEventTypes.AccountBlocked, AuditEventTypes.LinkOpened, AuditEventTypes.InviteCreated]))
        {
            (await LogAsync($"?kind={kind}")).Events.Select(e => e.Type).ShouldBe([type]);
        }

        (await LogAsync()).Events.Count.ShouldBe(5); // a type this version does not know is still there
    }

    [Fact]
    public async Task A_person_has_what_was_about_them_and_the_logins_that_were_tried_with_their_address()
    {
        await AddRobinAsync();
        await UseDbAsync(db => db.AuditEvents.ExecuteDeleteAsync());
        await AddAsync(
            Event(AuditEventTypes.LoginSucceeded, Robin.Id),
            Event(AuditEventTypes.LoginLocked, email: Robin.Email.ToUpperInvariant()),
            Event(AuditEventTypes.LoginLocked, email: "someone@example.com"),
            Event(AuditEventTypes.InviteCreated, Jos.UserId, email: Robin.Email), // Jos did that
            Event(AuditEventTypes.LoginSucceeded, Jos.UserId),
            Event(AuditEventTypes.LinkOpened));

        (await LogAsync($"?person={Robin.Id}")).Events.Select(e => e.Type).ShouldBe([AuditEventTypes.LoginLocked, AuditEventTypes.LoginSucceeded]);
        (await LogAsync($"?person={Jos.UserId}&kind={AuditKinds.Workspaces}")).Events.Select(e => e.Type).ShouldBe([AuditEventTypes.InviteCreated]);
        (await LogAsync($"?person={Guid.NewGuid()}")).Events.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_line_has_who_where_and_with_what_and_names_only_what_the_administrator_can_see()
    {
        await AddRobinAsync();
        await AddAsync(
            new AuditEvent
            {
                Type = AuditEventTypes.ShareCreated,
                OccurredAt = Time.GetUtcNow(),
                UserId = Robin.Id,
                Email = "friend@example.com",
                Ip = "10.0.0.7",
                UserAgent = "Firefox",
                WorkspaceId = RobinsWorkspaceId,
                PageId = RobinsPageId,
            },
            Event(AuditEventTypes.ShareCreated, Jos.UserId, workspace: WorkspaceId, page: Notebook));

        var lines = (await LogAsync()).Events;

        lines[0].Page.ShouldBe(new PageRef(Notebook, "Household"));
        lines[0].Workspace!.Name.ShouldNotBeNull();
        var theirs = lines[1];
        (theirs.Person, theirs.Email, theirs.Ip, theirs.UserAgent).ShouldBe((new PersonRef(Robin.Id, "Robin"), "friend@example.com", "10.0.0.7", "Firefox"));
        theirs.Workspace.ShouldBe(new WorkspaceRef(RobinsWorkspaceId, null, new PersonRef(Robin.Id, "Robin")));
        theirs.Page.ShouldBe(new PageRef(RobinsPageId, null));
        theirs.At.ShouldBe(Time.GetUtcNow(), TimeSpan.FromMilliseconds(1));

        await ShareWithJosAsync(RobinsPageId);
        (await LogAsync()).Events.Single(e => e.Id == theirs.Id).Page.ShouldBe(new PageRef(RobinsPageId, RobinsPage));
    }

    [Fact]
    public async Task An_event_outlives_the_page_and_the_person_it_was_about()
    {
        var gone = await PersonAsync("Gone");
        var page = await PageAsync(null, "Gone too");
        await AddAsync(Event(AuditEventTypes.ShareLeft, gone.Id, workspace: WorkspaceId, page: page));
        await UseDbAsync(async db => await db.Pages.Where(p => p.Id == page).ExecuteDeleteAsync() + await db.Users.Where(u => u.Id == gone.Id).ExecuteDeleteAsync());

        var line = (await LogAsync()).Events[0];

        (line.Type, line.Person, line.Page).ShouldBe((AuditEventTypes.ShareLeft, null, null));
        line.Workspace!.Id.ShouldBe(WorkspaceId);
    }

    [Fact]
    public async Task Reading_the_log_is_not_an_event()
    {
        var before = await UseDbAsync(db => db.AuditEvents.CountAsync());

        await LogAsync();

        (await UseDbAsync(db => db.AuditEvents.CountAsync())).ShouldBe(before);
    }

    [Theory]
    [InlineData("before=x", "cursor_invalid")]
    [InlineData("before=-1", "cursor_invalid")]
    [InlineData("before=99999999999999999999", "cursor_invalid")]
    [InlineData("kind=cooking", "kind_invalid")]
    [InlineData("person=robin", "person_invalid")]
    public async Task A_question_that_makes_no_sense_is_refused(string query, string code) =>
        await ExpectAsync(Jos.Http.GetAsync($"/api/admin/audit?{query}"), HttpStatusCode.BadRequest, code);
}
