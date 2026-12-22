using System.Net;
using System.Net.WebSockets;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Inkpact.Api.Tests.Testing.SyncTestClient;

namespace Inkpact.Api.Tests.ShareLinks;

/// <summary>
/// The guest's socket at <c>/api/links/{linkId}/sync</c> (run 2.4): the sync hub's rules with a link's role in place of a person's,
/// and how access ends: a revoked, expired or trashed link, a creator who lost the role, a page moved away.
/// </summary>
public class LinkSyncTests(PostgresFixture postgres) : LinkTestBase(postgres)
{
    // A short check, so the ends that come from the clock or the creator's role show within the test's patience.
    protected override IReadOnlyDictionary<string, string>? Settings { get; } =
        new Dictionary<string, string> { ["Sync:SessionCheckInterval"] = "00:00:00.200" };

    private readonly List<IAsyncDisposable> _sockets = [];

    public override async Task DisposeAsync()
    {
        foreach (var socket in _sockets)
        {
            await socket.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    private sealed record Browser(HttpClient Http, System.Net.CookieContainer Cookies, Guid LinkId)
    {
        public string CookieHeader => Cookies.GetCookieHeader(new Uri($"http://localhost/api/links/{LinkId}/sync"));
    }

    private async Task<Browser> BrowserAsync(MadeLink link, string? password = null)
    {
        var cookies = new System.Net.CookieContainer();
        var http = Factory.CreateDefaultClient(new Uri("http://localhost"), new CookieContainerHandler(cookies));
        (await OpenAsync(http, link.Token, password)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return new Browser(http, cookies, link.Id);
    }

    private Task<WebSocket> OpenSocketAsync(Guid linkId, string? cookie, string? origin = "http://localhost")
    {
        var socketClient = Factory.Server.CreateWebSocketClient();
        socketClient.ConfigureRequest = request =>
        {
            if (cookie is { Length: > 0 })
            {
                request.Headers.Cookie = cookie;
            }

            if (origin is not null)
            {
                request.Headers.Origin = origin;
            }
        };
        return socketClient.ConnectAsync(new Uri($"ws://localhost/api/links/{linkId}/sync"), CancellationToken.None);
    }

    private async Task<SyncTestClient> ConnectAsync(Browser guest, string? origin = "http://localhost")
    {
        var client = new SyncTestClient(await OpenSocketAsync(guest.LinkId, guest.CookieHeader, origin));
        _sockets.Add(client);
        return client;
    }

    private async Task<SyncTestClient> ConnectMemberAsync(SyncUser user)
    {
        var client = await user.ConnectAsync();
        _sockets.Add(client);
        return client;
    }

    private Task<List<PageUpdate>> StoredAsync(Guid pageId) =>
        UseDbAsync(db => db.PageUpdates.AsNoTracking().Where(u => u.PageId == pageId).OrderBy(u => u.Seq).ToListAsync());

    private async Task ExpectEndedAsync(SyncTestClient client)
    {
        var close = await client.ExpectCloseAsync();
        close.CloseStatus.ShouldBe((WebSocketCloseStatus)SyncClose.SessionEnded);
        close.CloseReason.ShouldBe(SyncClose.SessionEndedReason);
    }

    /// <summary>
    /// A link that gives nothing any more, because of a change to its creator's membership, is noticed twice: the recheck of the
    /// workspace after the change ends the page (<c>page_not_found</c>), and the socket's own check closes the socket. The
    /// check runs every 200 ms here and may look between the commit and the recheck; then it closes the socket first, and the
    /// recheck's error is never sent. Either way the guest ends with the close.
    /// </summary>
    private async Task ExpectPageEndedAsync(SyncTestClient client, Guid pageId)
    {
        var first = await client.ReceiveAsync();
        if (first.IsClose)
        {
            first.CloseStatus.ShouldBe((WebSocketCloseStatus)SyncClose.SessionEnded);
            first.CloseReason.ShouldBe(SyncClose.SessionEndedReason);
            return;
        }

        (first.Type, first.Code, first.PageId).ShouldBe((MessageType.Error, SyncErrors.PageNotFound, pageId));
        await ExpectEndedAsync(client);
    }

    [Fact]
    public async Task A_guest_with_an_edit_link_reads_and_writes_and_the_update_has_no_user()
    {
        var link = await MakeLinkAsync(Notebook, "editor");
        var guest = await ConnectAsync(await BrowserAsync(link));
        var member = await ConnectMemberAsync(Jos);
        await member.JoinAsync(Child);
        await member.SendUpdateAsync(Child, Bytes("by jos"));
        await member.ExpectSilenceAsync();

        (await guest.JoinAsync(Child)).Select(u => u.ToArray()).ShouldBe([Bytes("by jos")]);
        await guest.SendUpdateAsync(Child, Bytes("by a guest"));

        // The member hears the guest, and the update is stored without an author: a guest is not a user.
        var relayed = await member.ReceiveAsync(MessageType.Update);
        relayed.Payload.ShouldBe(Bytes("by a guest"));
        await guest.ExpectSilenceAsync();
        var stored = await StoredAsync(Child);
        stored.Select(u => u.Data).ShouldBe([Bytes("by jos"), Bytes("by a guest")]);
        stored.Select(u => u.UserId).ShouldBe([(Guid?)Jos.UserId, null]);
    }

    [Fact]
    public async Task A_guest_and_the_members_see_each_other_and_the_guest_gets_no_name_and_no_id()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var member = await ConnectMemberAsync(Jos);
        await member.JoinAsync(Child);
        await member.SendAwarenessAsync(Child, new AwarenessEntry(1, 1, "{}"));
        await member.ExpectSilenceAsync();

        // On opening the page, and live.
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Child);
        var opened = await guest.ReceiveAsync();
        await member.SendAwarenessAsync(Child, new AwarenessEntry(1, 2, $$"""{"cursor":{{SeenPresence.Cursor}}}"""));
        var live = await guest.ReceiveAsync();

        foreach (var received in new[] { opened, live })
        {
            var text = System.Text.Encoding.UTF8.GetString(received.Payload);
            text.ShouldNotContain(Jos.UserId.ToString());
            text.ShouldNotContain("Jos");
            var seen = SeenPresence.Read(received).Single();
            (seen.ClientId, seen.Kind, seen.Name).ShouldBe((1ul, "person", null));
        }

        SeenPresence.Read(live).Single().ShouldSatisfyAllConditions(
            e => e.HasCursor.ShouldBeTrue(), e => e.Key.ShouldBe(SeenPresence.Read(opened).Single().Key));

        // Members are told that it is a guest, also when the guest says otherwise.
        await guest.SendAwarenessAsync(Child, new AwarenessEntry(2, 1, """{"who":{"key":"x","kind":"person","name":"Jos"}}"""));
        var shown = SeenPresence.Read(await member.ReceiveAsync()).Single();
        (shown.ClientId, shown.Kind, shown.Name).ShouldBe((2ul, "guest", null));
        shown.Key.ShouldNotBe("x");

        // Revoking the link takes the guest away.
        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Notebook}/links/{link.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        AwarenessEntry.Parse((await member.ReceiveAsync()).Payload).ShouldBe([new AwarenessEntry(2, 1, AwarenessEntry.Removed)]);
    }

    [Fact]
    public async Task A_guest_with_a_view_link_reads_and_their_update_is_refused_and_not_stored()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var guest = await ConnectAsync(await BrowserAsync(link));

        await guest.JoinAsync(Notebook);
        await guest.SendUpdateAsync(Notebook, Bytes("by a guest"));

        var refusal = await guest.ReceiveAsync();
        (refusal.Type, refusal.Code).ShouldBe((MessageType.Error, SyncErrors.ReadOnly));
        (await StoredAsync(Notebook)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_guest_cannot_subscribe_to_a_page_outside_the_link()
    {
        var link = await MakeLinkAsync(Child, "editor");
        var guest = await ConnectAsync(await BrowserAsync(link));

        foreach (var outside in new[] { Notebook, Sibling, WorkspaceId })
        {
            await guest.SubscribeAsync(outside);
            var answer = await guest.ReceiveAsync();
            (answer.Type, answer.Code, answer.PageId).ShouldBe((MessageType.Error, SyncErrors.PageNotFound, outside));
        }

        (await guest.JoinAsync(Grandchild)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_socket_needs_a_session_of_that_link_and_the_apps_own_origin()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var other = await MakeLinkAsync(Sibling, "viewer");
        var guest = await BrowserAsync(link);

        async Task FailsWithAsync(Task<WebSocket> connect, HttpStatusCode status) =>
            (await Should.ThrowAsync<InvalidOperationException>(connect)).Message.ShouldContain(((int)status).ToString());

        // No cookie, the cookie of a person, another link's cookie, a cross-site page.
        await FailsWithAsync(OpenSocketAsync(link.Id, cookie: null), HttpStatusCode.Unauthorized);
        await FailsWithAsync(OpenSocketAsync(link.Id, Jos.CookieHeader), HttpStatusCode.Unauthorized);
        await FailsWithAsync(OpenSocketAsync(other.Id, guest.CookieHeader), HttpStatusCode.Unauthorized);
        await FailsWithAsync(OpenSocketAsync(link.Id, guest.CookieHeader, origin: "https://evil.example.com"), HttpStatusCode.Forbidden);
        await FailsWithAsync(OpenSocketAsync(link.Id, guest.CookieHeader, origin: null), HttpStatusCode.Forbidden);

        // A link's guest cannot use the person's socket, and a person's cookie opens nothing here.
        var socketClient = Factory.Server.CreateWebSocketClient();
        socketClient.ConfigureRequest = r => { r.Headers.Cookie = guest.CookieHeader; r.Headers.Origin = "http://localhost"; };
        (await Should.ThrowAsync<InvalidOperationException>(socketClient.ConnectAsync(new Uri("ws://localhost" + SyncEndpoints.Path), CancellationToken.None)))
            .Message.ShouldContain("401");
    }

    [Fact]
    public async Task A_guest_has_at_most_five_sockets_open_and_a_link_twenty()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var guests = new List<Browser>();
        for (var i = 0; i < 5; i++)
        {
            guests.Add(await BrowserAsync(link));
        }

        // One guest cannot take the whole link: five each.
        for (var i = 0; i < 5; i++)
        {
            await ConnectAsync(guests[0]);
        }

        (await Should.ThrowAsync<InvalidOperationException>(OpenSocketAsync(link.Id, guests[0].CookieHeader))).Message.ShouldContain("429");

        foreach (var guest in guests.Skip(1).Take(3))
        {
            for (var i = 0; i < 5; i++)
            {
                await ConnectAsync(guest);
            }
        }

        // Twenty in all: a fifth guest with no socket of their own is refused too.
        (await Should.ThrowAsync<InvalidOperationException>(OpenSocketAsync(link.Id, guests[4].CookieHeader))).Message.ShouldContain("429");

        // Another link has its own twenty, and the person's sockets are counted apart.
        var second = await MakeLinkAsync(Sibling, "viewer");
        await ConnectAsync(await BrowserAsync(second));
        await ConnectMemberAsync(Jos);
    }

    [Fact]
    public async Task A_refused_guest_socket_gives_its_slot_back()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var guest = await BrowserAsync(link);
        var hub = Factory.Services.GetRequiredService<SyncHub>();
        var first = await ConnectAsync(guest);
        hub.ConnectionsOf(link.Id).ShouldBe(1);

        await first.DisposeAsync();

        await WaitForAsync(() => hub.ConnectionsOf(link.Id) == 0);
        for (var i = 0; i < 5; i++)
        {
            await ConnectAsync(guest);
        }
    }

    [Fact]
    public async Task An_open_socket_keeps_its_session_alive_as_requests_do()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Notebook);

        // Ten days without a request: the socket's check marks the session as seen and moves its expiry on.
        Time.Advance(TimeSpan.FromDays(10));
        var now = Time.GetUtcNow();

        await WaitForAsync(async () => await UseDbAsync(db => db.LinkSessions.AnyAsync(s => s.LinkId == link.Id && s.LastSeenAt >= now)));
        var session = await UseDbAsync(db => db.LinkSessions.SingleAsync(s => s.LinkId == link.Id));
        session.ExpiresAt.ShouldBeGreaterThan(now + TimeSpan.FromDays(29));
        await guest.ExpectSilenceAsync();
    }

    [Fact]
    public async Task A_check_that_fails_is_tried_again_and_the_socket_goes_on()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Notebook);

        await MoveSessionsAwayAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(700));
        await guest.ExpectSilenceAsync();
        await BringSessionsBackAsync();

        // Still checking: a session that is gone now closes it.
        await UseDbAsync(db => db.LinkSessions.Where(s => s.LinkId == link.Id).ExecuteDeleteAsync());
        await ExpectEndedAsync(guest);
    }

    [Fact]
    public async Task A_socket_whose_check_fails_past_the_links_expiry_is_closed()
    {
        var link = await MakeLinkAsync(Notebook, "viewer", expiresAt: Time.GetUtcNow().AddDays(1));
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Notebook);
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        await MoveSessionsAwayAsync();
        Time.Advance(TimeSpan.FromDays(2));

        var close = await guest.ExpectCloseAsync();
        close.CloseStatus.ShouldBe(WebSocketCloseStatus.InternalServerError);
        close.CloseReason.ShouldBe(SyncClose.ServerErrorReason);
    }

    // The table out of the way makes every look at a session fail, as a database that is down would.
    private Task MoveSessionsAwayAsync() => UseDbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE link_sessions RENAME TO link_sessions_away"));

    private Task BringSessionsBackAsync() => UseDbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE link_sessions_away RENAME TO link_sessions"));

    private static async Task WaitForAsync(Func<bool> condition) => await WaitForAsync(() => Task.FromResult(condition()));

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + SyncTestClient.Timeout;
        while (!await condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the condition did not come true in time");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task Revoking_a_link_closes_its_sockets_at_once_and_only_its_own()
    {
        var link = await MakeLinkAsync(Notebook, "editor");
        var other = await MakeLinkAsync(Notebook, "viewer");
        var one = await ConnectAsync(await BrowserAsync(link));
        var two = await ConnectAsync(await BrowserAsync(link));
        var untouched = await ConnectAsync(await BrowserAsync(other));
        var member = await ConnectMemberAsync(Jos);
        foreach (var client in new[] { one, two, untouched, member })
        {
            await client.JoinAsync(Notebook);
        }

        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Notebook}/links/{link.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ExpectEndedAsync(one);
        await ExpectEndedAsync(two);
        await untouched.ExpectSilenceAsync();
        await member.ExpectSilenceAsync();
    }

    [Fact]
    public async Task An_expired_link_closes_its_sockets_without_waiting_for_anyone_to_ask()
    {
        var link = await MakeLinkAsync(Notebook, "viewer", expiresAt: Time.GetUtcNow().AddDays(1));
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Notebook);

        Time.Advance(TimeSpan.FromDays(2));

        await ExpectEndedAsync(guest);
    }

    [Fact]
    public async Task A_link_session_that_is_gone_closes_its_socket()
    {
        var link = await MakeLinkAsync(Notebook, "viewer");
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Notebook);

        await UseDbAsync(db => db.LinkSessions.Where(s => s.LinkId == link.Id).ExecuteDeleteAsync());

        await ExpectEndedAsync(guest);
    }

    [Fact]
    public async Task A_creator_who_is_made_a_viewer_ends_the_pages_an_edit_link_gave_and_a_view_link_goes_on()
    {
        var creator = await PersonAsync("Creator", WorkspaceRole.Editor);
        var edit = await MakeLinkAsync(Notebook, "editor", by: creator.User);
        var view = await MakeLinkAsync(Notebook, "viewer", by: creator.User);
        var editing = await ConnectAsync(await BrowserAsync(edit));
        var reading = await ConnectAsync(await BrowserAsync(view));
        await editing.JoinAsync(Child);
        await reading.JoinAsync(Child);

        var response = await Jos.Http.PatchJsonAsync($"/api/workspaces/{WorkspaceId}/members/{creator.Id}", new { role = "viewer" });
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ExpectPageEndedAsync(editing, Child);
        await reading.ExpectSilenceAsync();
    }

    [Fact]
    public async Task A_creator_who_is_removed_closes_the_sockets_of_their_links()
    {
        var creator = await PersonAsync("Creator", WorkspaceRole.Editor);
        var link = await MakeLinkAsync(Notebook, "viewer", by: creator.User);
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Notebook);

        (await Jos.Http.DeleteJsonAsync($"/api/workspaces/{WorkspaceId}/members/{creator.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ExpectPageEndedAsync(guest, Notebook);
    }

    [Fact]
    public async Task Trashing_the_page_ends_it_for_the_guest_and_the_pages_below_it_too()
    {
        var link = await MakeLinkAsync(Notebook, "editor");
        var guest = await ConnectAsync(await BrowserAsync(link));
        var member = await ConnectMemberAsync(Jos);
        await guest.JoinAsync(Child);
        await guest.JoinAsync(Grandchild);
        await member.JoinAsync(Child);

        (await Jos.Http.PostJsonAsync($"/api/pages/{Child}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var ends = new[] { await guest.ReceiveAsync(), await guest.ReceiveAsync() };
        ends.ShouldAllBe(e => e.Type == MessageType.Error && e.Code == SyncErrors.PageNotFound);
        ends.Select(e => e.PageId).ShouldBe([Child, Grandchild], ignoreOrder: true);
        await member.ExpectSilenceAsync();

        // The guest cannot open it again.
        await guest.SubscribeAsync(Child);
        (await guest.ReceiveAsync()).Code.ShouldBe(SyncErrors.PageNotFound);
    }

    [Fact]
    public async Task Moving_the_page_out_of_the_link_ends_it_for_the_guest()
    {
        var link = await MakeLinkAsync(Child, "viewer");
        var guest = await ConnectAsync(await BrowserAsync(link));
        await guest.JoinAsync(Grandchild);

        (await Jos.Http.PostJsonAsync($"/api/pages/{Grandchild}/move", new { parentId = Sibling, version = 1 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var end = await guest.ReceiveAsync();
        (end.Code, end.PageId).ShouldBe((SyncErrors.PageNotFound, Grandchild));
    }

    [Fact]
    public async Task Members_on_the_same_page_are_not_touched_when_a_link_ends()
    {
        var link = await MakeLinkAsync(Notebook, "editor");
        var guest = await ConnectAsync(await BrowserAsync(link));
        var member = await ConnectMemberAsync(Jos);
        await guest.JoinAsync(Notebook);
        await member.JoinAsync(Notebook);

        (await Jos.Http.DeleteJsonAsync($"/api/pages/{Notebook}/links/{link.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ExpectEndedAsync(guest);

        await member.SendUpdateAsync(Notebook, Bytes("still here"));
        await member.ExpectSilenceAsync();
        (await StoredAsync(Notebook)).Select(u => u.Data).ShouldBe([Bytes("still here")]);
    }
}
