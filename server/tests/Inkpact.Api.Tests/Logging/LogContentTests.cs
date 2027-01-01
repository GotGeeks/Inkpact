using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.History;
using Inkpact.Api.Mail;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Import;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Inkpact.Api.Tests.Logging;

/// <summary>
/// The rule of run B.7: a log line holds ids, counts, codes and durations, never what a person wrote or typed. Each flow
/// below puts a marker where content goes, and no log entry of any category or level may hold one.
/// </summary>
public class LogContentTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Marker = "ZQXMARKER";

    [Fact]
    public async Task No_log_entry_holds_what_a_person_wrote_or_typed()
    {
        var pushService = new FakePushService();
        await using var provider = await FakeOidcProvider.StartAsync();
        await using var mailServer = new FakeMailServer { Login = ($"{Marker}-mail user", $"{Marker}-mail password") };
        await using var factory = new InkpactFactory(
            await postgres.CreateMigratedDatabaseAsync(pooled: true),
            sidecar: true,
            pushService: pushService,
            pgDump: new FakePgDumpRunner { Run = (_, _) => throw new Inkpact.Data.Upgrade.BackupFailedException($"pg_dump: error: {Marker} in a row") { ExitCode = 1 } },
            // Everything the app can log, not only what the shipped levels let through.
            settings: new Dictionary<string, string>(provider.Settings($"{Marker} provider"))
            {
                ["Mail:Host"] = "127.0.0.1",
                ["Mail:Port"] = $"{mailServer.Port}",
                ["Mail:From"] = $"{Marker}-sender@example.org",
                ["Mail:Username"] = $"{Marker}-mail user",
                ["Mail:Password"] = $"{Marker}-mail password",
                ["App:PublicUrl"] = $"https://{Marker}.example.org",
                ["Metrics:Token"] = $"{Marker}-metrics-token",
                ["Logging:LogLevel:Default"] = "Debug",
                ["Logging:LogLevel:Inkpact"] = "Trace",
                ["Logging:LogLevel:Microsoft.AspNetCore.Authentication"] = "Trace",
                ["Logging:LogLevel:Microsoft.IdentityModel"] = "Trace",
            });
        using var owner = await factory.SignedInClientAsync();
        await factory.Services.GetRequiredService<YjsSidecar>().WaitUntilReadyAsync(new CancellationTokenSource(YjsSidecars.StartTimeout).Token);
        Guid workspaceId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            workspaceId = await scope.ServiceProvider.GetRequiredService<InkpactDbContext>().Workspaces.Select(w => w.Id).SingleAsync();
        }

        // A failed login, with something typed where the address goes and a password.
        using (var stranger = factory.CreateClient())
        {
            (await stranger.LoginAsync(email: $"{Marker}-typed@example.com", password: $"{Marker}-password")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await stranger.LoginAsync(email: $"{Marker} not an address", password: $"{Marker}-password")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // The person's own display name (run B.9), and a name that is refused.
        (await owner.PatchJsonAsync("/api/account", new { displayName = $"{Marker} name" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PatchJsonAsync("/api/account", new { displayName = $"{Marker}{new string('x', 300)}" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Presence (run 2.7): the display name the server adds, a caret, a state that is dropped, and one that is no JSON.
        var presencePage = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = $"{Marker} presence" });
        var presencePageId = (await presencePage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("page").GetProperty("id").GetGuid();
        var device = await SyncUser.LogInAsync(factory, AuthTestExtensions.Email);
        await using (var here = await device.ConnectAsync())
        await using (var watching = await device.ConnectAsync())
        {
            await here.JoinAsync(presencePageId);
            await watching.JoinAsync(presencePageId);
            await here.SendAwarenessAsync(presencePageId, new AwarenessEntry(1, 1, $"{Marker} is not a state"));
            await here.SendAwarenessAsync(presencePageId, new AwarenessEntry(
                1, 2, SeenPresence.StateWithCaret($"{{\"tname\":\"{Marker}\"}}", $"{{\"tname\":\"{Marker}\"}}")));
            SeenPresence.Read(await watching.ReceiveAsync()).Single().ShouldSatisfyAllConditions(
                e => e.Name.ShouldBe($"{Marker} name"), e => e.HasCursor.ShouldBeTrue());
        }

        // The identity provider (run 2.8): linked with a subject, logins that work, that belong to nobody, that the provider
        // refuses with words of its own, and one with a token that is not right. No token or code is logged either.
        using (var browser = factory.CreateClient(new() { AllowAutoRedirect = false }))
        {
            async Task<string> StartAsync(HttpClient client, string path, object body) =>
                (await (await client.PostJsonAsync(path, body)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;
            async Task ReturnAsync(string address, string page) =>
                (await browser.GetAsync(address)).Headers.Location!.ToString().ShouldStartWith(page);

            (await browser.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            var link = await StartAsync(browser, "/api/account/oidc/link", new { currentPassword = AuthTestExtensions.Password });
            await ReturnAsync(provider.Authorize(link, $"{Marker}-subject"), "/settings?oidc=linked");
            (await browser.PostJsonAsync("/api/auth/logout")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            var login = new { redirect = $"/{Marker}" };
            await ReturnAsync(provider.Authorize(await StartAsync(browser, "/api/auth/oidc/start", login), $"{Marker}-nobody"), "/login?oidc=oidc_not_linked");
            await ReturnAsync(provider.Refuse(await StartAsync(browser, "/api/auth/oidc/start", login), Marker, $"{Marker} error"), "/login?oidc=oidc_failed");
            await ReturnAsync(
                provider.Authorize(await StartAsync(browser, "/api/auth/oidc/start", login), $"{Marker}-subject", new FakeToken(Audience: $"{Marker}-audience")),
                "/login?oidc=oidc_failed");
            await ReturnAsync(provider.Authorize(await StartAsync(browser, "/api/auth/oidc/start", login), $"{Marker}-subject"), "/login?redirect=");

            // Someone new with an invite: a login that has an account already, and one that makes theirs.
            var newcomer = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/invites", new { email = $"{Marker}-oidc@example.com", role = "editor" });
            var names = new { token = await InviteLinks.TokenOfAsync(newcomer), displayName = $"{Marker} newcomer", workspaceName = $"{Marker} notes" };
            await ReturnAsync(provider.Authorize(await StartAsync(browser, "/api/invites/oidc", names), $"{Marker}-subject"), "/invite?oidc=oidc_in_use");
            await ReturnAsync(provider.Authorize(await StartAsync(browser, "/api/invites/oidc", names), $"{Marker}-newcomer"), "/invite?oidc=joined");
        }

        // The administrator's list, and that newcomer signed out, blocked, refused and let in again (run 2.9).
        {
            var people = (await owner.GetFromJsonAsync<JsonElement>("/api/admin/people")).GetProperty("people").EnumerateArray();
            var newcomerId = people.Single(p => p.GetProperty("displayName").GetString() == $"{Marker} newcomer").GetProperty("id").GetGuid();
            using var browser = factory.CreateClient(new() { AllowAutoRedirect = false });
            foreach (var action in new[] { "sign-out", "block" })
            {
                (await owner.PostJsonAsync($"/api/admin/people/{newcomerId}/{action}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }

            var start = await browser.PostJsonAsync("/api/auth/oidc/start", new { redirect = $"/{Marker}" });
            var address = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!;
            (await browser.GetAsync(provider.Authorize(address, $"{Marker}-newcomer"))).Headers.Location!.ToString().ShouldStartWith("/login?oidc=account_blocked");
            (await owner.PostJsonAsync($"/api/admin/people/{newcomerId}/unblock")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            foreach (var list in new[] { "storage", "refused", "status", "audit", $"audit?person={newcomerId}" })
            {
                (await owner.GetAsync($"/api/admin/{list}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            }

            (await owner.GetAsync($"/api/admin/audit?kind={Marker}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // A forgotten password (run 2.10): asked for with and without an account, a mail server that is not trusted, that refuses
        // the login and that repeats the address in its refusals, the mail that is taken, its link refused and used.
        string resetToken;
        string changeToken;
        {
            var sender = factory.Services.GetRequiredService<MailSender>();
            var mails = factory.Services.GetRequiredService<MailQueue>();
            using var stranger = factory.CreateClient();
            async Task<string?> TestMailAsync() =>
                (await (await owner.PostJsonAsync("/api/admin/mail/test", new { language = Marker })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString();

            (await TestMailAsync()).ShouldBe("certificate");
            sender.CertificateCheck = (_, _, _, _) => true;
            var login = mailServer.Login;
            mailServer.Login = ("someone else", "x");
            (await TestMailAsync()).ShouldBe("credentials");
            mailServer.Login = login;
            mailServer.SenderAnswer = $"550 {Marker} may not send";
            (await TestMailAsync()).ShouldBe("sender_refused");
            mailServer.SenderAnswer = null;
            mailServer.DropsAt = "RCPT";
            (await TestMailAsync()).ShouldBe("unreachable");
            mailServer.DropsAt = null;

            foreach (var typed in new[] { $"{Marker}-oidc@example.com", $"{Marker}-nobody@example.com", $"{Marker} not an address" })
            {
                (await stranger.PostJsonAsync("/api/auth/password-reset", new { email = typed, language = Marker })).StatusCode
                    .ShouldBe(typed.Contains(' ') ? HttpStatusCode.BadRequest : HttpStatusCode.NoContent);
            }

            mailServer.RecipientAnswer = $"550 {Marker}-oidc@example.com is not here";
            await mails.SendDueAsync();
            mailServer.Mails.ShouldBeEmpty();
            mailServer.RecipientAnswer = null;
            var people = (await owner.GetFromJsonAsync<JsonElement>("/api/admin/people")).GetProperty("people").EnumerateArray();
            var newcomerId = people.Single(p => p.GetProperty("displayName").GetString() == $"{Marker} newcomer").GetProperty("id").GetGuid();
            (await owner.PostJsonAsync($"/api/admin/people/{newcomerId}/password-reset", new { language = "nl" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            await mails.SendDueAsync();
            var text = mailServer.Mails.ShouldHaveSingleItem().Text;
            text.ShouldContain($"{Marker} newcomer");
            resetToken = text[(text.IndexOf('#') + 1)..].Split('\n')[0];
            resetToken.Length.ShouldBe(43);

            Task<HttpResponseMessage> CompleteAsync(string token, string password) =>
                stranger.PostJsonAsync("/api/auth/password-reset/complete", new { token, password, language = Marker });
            (await CompleteAsync($"{Marker}-not-a-token", $"{Marker}-chosen password")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CompleteAsync(resetToken, $"{Marker}-oidc@example.com")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await CompleteAsync(resetToken, $"{Marker}-chosen password")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            await mails.SendDueAsync();
            mailServer.Mails.Count.ShouldBe(2);
        }

        // Another address for an account (run 2.10), to a mailbox that is refused and to one that is there, and its link.
        {
            var mails = factory.Services.GetRequiredService<MailQueue>();
            Task<HttpResponseMessage> AskAsync(string newEmail, string password) =>
                owner.PostJsonAsync("/api/account/email/change", new { newEmail, password, language = Marker });
            (await AskAsync($"{Marker} not an address", AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await AskAsync($"{Marker}-new@example.com", $"{Marker}-wrong")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            mailServer.RecipientAnswer = $"550 {Marker}-typo@example.com is not here";
            (await AskAsync($"{Marker}-typo@example.com", AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            await mails.SendDueAsync();
            mailServer.RecipientAnswer = null;
            mailServer.Mails.Clear();
            (await AskAsync($"{Marker}-new@example.com", AuthTestExtensions.Password)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            await mails.SendDueAsync();
            var text = mailServer.Mails.ShouldHaveSingleItem().Text;
            changeToken = text[(text.IndexOf('#') + 1)..].Split('\n')[0];
            (await owner.PostJsonAsync("/api/account/email/confirm", new { token = $"{Marker}-not-a-token" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await owner.PostJsonAsync("/api/account/email/confirm", new { token = changeToken })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await mails.SendDueAsync();
            (await owner.PutJsonAsync("/api/account/mail/reminders", new { language = Marker, timeZone = $"{Marker}/Zone" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await owner.PutJsonAsync("/api/account/mail/reminders", new { language = "nl", timeZone = "Europe/Amsterdam" })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await using var scope = factory.Services.CreateAsyncScope();
            // The reminders below are due a minute ago.
            await scope.ServiceProvider.GetRequiredService<InkpactDbContext>().Users
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.ReminderMailSince, u => u.ReminderMailSince!.Value.AddHours(-1)));
        }

        // A dump that fails (run 2.9): pg_dump can quote what is in the database.
        (await owner.PostJsonAsync("/api/admin/backups")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        for (var i = 0; i < 200 && (await owner.GetFromJsonAsync<JsonElement>("/api/admin/backups")).GetProperty("running").GetBoolean(); i++)
        {
            await Task.Delay(50);
        }

        factory.Logs.Entries.ShouldContain(e => e.Message.Contains("No manual dump of the database"));

        // A page deleted for good, and the trash emptied (run 2.9b).
        foreach (var empty in new[] { false, true })
        {
            var doomed = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = $"{Marker} doomed" });
            var doomedId = (await doomed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("page").GetProperty("id").GetGuid();
            (await owner.PostJsonAsync($"/api/pages/{doomedId}/trash", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await owner.DeleteJsonAsync(empty ? $"/api/workspaces/{workspaceId}/trash" : $"/api/pages/{doomedId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        factory.Logs.Entries.Count(e => e.Message.StartsWith("Deleted 1 pages")).ShouldBe(2);

        // A password change (run B.9): a wrong current one, a refused new one, and one that is made. This device stays signed in.
        (await owner.PostJsonAsync("/api/account/password", new { currentPassword = $"{Marker}-wrong", newPassword = $"{Marker}-new passphrase" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = Marker })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PostJsonAsync("/api/account/password", new { currentPassword = AuthTestExtensions.Password, newPassword = $"{Marker}-new passphrase" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // A device that takes reminders (run 2.6): its endpoint is a secret token. Stored, refused, and sent a test notification
        // that arrives, one the push service refuses, and one that finds no connection, with the address in the error.
        using (var browser = new TestPushBrowser($"https://fcm.googleapis.com/fcm/send/{Marker}-device"))
        {
            (await owner.PostJsonAsync("/api/push/subscriptions", new TestPushBrowser($"https://evil.example/{Marker}").Subscription())).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await owner.PostJsonAsync("/api/push/subscriptions", browser.Subscription())).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await owner.PostJsonAsync("/api/push/test")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            pushService.Answer = _ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($"{Marker} unknown") };
            (await owner.PostJsonAsync("/api/push/test")).StatusCode.ShouldBe(HttpStatusCode.BadGateway);
            pushService.Answer = _ => throw new HttpRequestException($"No connection to {browser.Endpoint}");
            (await owner.PostJsonAsync("/api/push/test")).StatusCode.ShouldBe(HttpStatusCode.BadGateway);
            pushService.Requests.Count.ShouldBe(3);

            // A reminder of a to-do (run 2.6), sent to that device; one of a to-do that is done goes without a message.
            pushService.Answer = _ => new HttpResponseMessage(HttpStatusCode.Created);
            (await owner.PostJsonAsync("/api/push/subscriptions", browser.Subscription())).StatusCode.ShouldBe(HttpStatusCode.OK);
            foreach (var done in new[] { false, true })
            {
                var madeTodo = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = $"{Marker} to-do", isTodo = true });
                var todoId = (await madeTodo.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("page").GetProperty("id").GetGuid();
                (await owner.PatchJsonAsync($"/api/pages/{todoId}/todo", new { dueAt = DateTimeOffset.UtcNow.AddHours(1), completed = done })).StatusCode.ShouldBe(HttpStatusCode.OK);
                (await owner.PutJsonAsync($"/api/pages/{todoId}/reminder")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
                var due = DateTimeOffset.UtcNow.AddMinutes(-1);
                await db.Pages.Where(p => p.Id == todoId).ExecuteUpdateAsync(set => set.SetProperty(p => p.DueAt, due));
                await db.Reminders.Where(r => r.PageId == todoId).ExecuteUpdateAsync(set => set.SetProperty(r => r.RemindAt, due));
            }

            var round = await factory.Services.GetRequiredService<Inkpact.Api.Reminders.ReminderDelivery>().DeliverDueAsync();
            (round.Sent, round.NotSent).ShouldBe((1, 1));

            // And by mail (run 2.10), where the title stands in the subject.
            mailServer.Mails.Clear();
            var mailed = await factory.Services.GetRequiredService<Inkpact.Api.Reminders.ReminderMail>().DeliverDueAsync();
            (mailed.Sent, mailed.NotSent).ShouldBe((1, 1));
            mailServer.Mails.ShouldHaveSingleItem().Message.Subject!.ShouldContain(Marker);
        }

        // A workspace (run 2.1): made, renamed, and a name that is refused.
        var made = await owner.PostJsonAsync("/api/workspaces", new { name = $"{Marker} workspace" });
        made.StatusCode.ShouldBe(HttpStatusCode.Created);
        var madeId = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await owner.PatchJsonAsync($"/api/workspaces/{madeId}", new { name = $"{Marker} renamed workspace" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PostJsonAsync("/api/workspaces", new { name = $"{Marker}{new string('x', 300)}" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // And one deleted for good, with a page in it (run 2.9c).
        var goingId = (await (await owner.PostJsonAsync("/api/workspaces", new { name = $"{Marker} going" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        (await owner.PostJsonAsync($"/api/workspaces/{goingId}/pages", new { title = $"{Marker} going too" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await owner.DeleteJsonAsync($"/api/workspaces/{goingId}", new { name = $"{Marker} wrong" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.DeleteJsonAsync($"/api/workspaces/{goingId}", new { name = $"{Marker} going" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Invites (run 2.1): an invited address, a link read and a sign-up through it, and a link that is no token.
        var invited = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/invites", new { email = $"{Marker}-invited@example.com", role = "editor" });
        invited.StatusCode.ShouldBe(HttpStatusCode.OK);
        var inviteUrl = (await invited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("link").GetString()!;
        var inviteToken = InviteLinks.TokenOf(inviteUrl);
        using (var invitee = factory.CreateClient())
        {
            (await invitee.OpenInviteAsync(inviteToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await invitee.PostJsonAsync("/api/invites/sign-up", new { token = inviteToken, displayName = $"{Marker} invitee", password = $"{Marker}-invitee passphrase", workspaceName = $"{Marker} own" })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await invitee.OpenInviteAsync($"{Marker}-not-a-token")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        // Someone who deletes their account again (run 2.9c), after a wrong password.
        var leaving = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/invites", new { email = $"{Marker}-leaving@example.com", role = "editor" });
        var leavingToken = await InviteLinks.TokenOfAsync(leaving);
        using (var leaver = factory.CreateClient())
        {
            (await leaver.PostJsonAsync("/api/invites/sign-up", new { token = leavingToken, displayName = $"{Marker} leaver", password = $"{Marker}-leaver passphrase", workspaceName = $"{Marker} left" })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await leaver.GetAsync("/api/account/deletion")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await leaver.PostJsonAsync("/api/account/delete", new { password = $"{Marker}-wrong" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await leaver.PostJsonAsync("/api/account/delete", new { password = $"{Marker}-leaver passphrase" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        // A page: made, renamed, tagged, searched for.
        var created = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = $"{Marker} title" });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var pageId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("page").GetProperty("id").GetGuid();
        (await owner.PatchJsonAsync($"/api/pages/{pageId}", new { title = $"{Marker} renamed" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Issue 54: an icon is set, on an old version too (which is logged), and one that is no emoji is refused.
        (await owner.PatchJsonAsync($"/api/pages/{pageId}/icon", new { icon = "📁", expectedVersion = 1 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PatchJsonAsync($"/api/pages/{pageId}/icon", new { icon = Marker })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // Run 2.5: a to-do whose title holds the marker is changed, and a due date that is not one is refused.
        (await owner.PatchJsonAsync($"/api/pages/{pageId}/todo", new { isTodo = true, completed = true, dueAt = "2027-03-01T09:30:00Z" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PatchJsonAsync($"/api/pages/{pageId}/todo", new { dueAt = $"{Marker} tomorrow" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.PostJsonAsync($"/api/pages/{pageId}/tags", new { add = new[] { $"{Marker} tag" }, remove = Array.Empty<Guid>() })).IsSuccessStatusCode.ShouldBeTrue();
        // Run 2.7b: what changed is recorded, with the tag's name; moved into a folder whose title holds the marker, and back.
        var folder = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = $"{Marker} folder", kind = "folder" });
        var folderId = (await folder.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("page").GetProperty("id").GetGuid();
        foreach (var parentId in new Guid?[] { folderId, null })
        {
            (await owner.PostJsonAsync($"/api/pages/{pageId}/move", new { parentId })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await owner.GetStringAsync($"/api/pages/{pageId}/versions")).ShouldContain($"{Marker} folder");
        (await owner.GetAsync($"/api/workspaces/{workspaceId}/search?q={Marker}search")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Shares (run 2.2): the page shared with the invitee's address, its role changed, listed, taken away, and an address
        // without an account.
        var shared = await owner.PostJsonAsync($"/api/pages/{pageId}/shares", new { email = $"{Marker}-invited@example.com", role = "viewer" });
        shared.StatusCode.ShouldBe(HttpStatusCode.Created);
        var shareId = (await shared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await owner.PostJsonAsync($"/api/pages/{pageId}/shares", new { email = $"{Marker}-invited@example.com", role = "editor" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.GetAsync($"/api/pages/{pageId}/shares")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.PostJsonAsync($"/api/pages/{pageId}/shares", new { email = $"{Marker}-nobody@example.com", role = "viewer" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await owner.DeleteJsonAsync($"/api/pages/{pageId}/shares/{shareId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Share links (run 2.4): made with a password, one refused for its password, the address with the token, opened by someone
        // without an account with a wrong and a right password and with a token that is none, and a file a guest adds.
        var madeLink = await owner.PostJsonAsync($"/api/pages/{pageId}/links", new { role = "editor", password = $"{Marker}-link password" });
        madeLink.StatusCode.ShouldBe(HttpStatusCode.Created);
        var linkJson = await madeLink.Content.ReadFromJsonAsync<JsonElement>();
        var linkId = linkJson.GetProperty("id").GetGuid();
        var linkUrl = linkJson.GetProperty("url").GetString()!;
        var linkToken = linkUrl[(linkUrl.IndexOf('#') + 1)..];
        (await owner.PostJsonAsync($"/api/pages/{pageId}/links", new { role = $"{Marker} role", password = $"{Marker}-refused password" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.GetAsync($"/api/pages/{pageId}/links")).StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var guest = factory.CreateClient())
        {
            (await guest.PostJsonAsync("/api/links/open", new { token = linkToken, password = $"{Marker}-wrong password" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await guest.PostJsonAsync("/api/links/open", new { token = $"{Marker}-not-a-token" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await guest.PostJsonAsync("/api/links/open", new { token = linkToken, password = $"{Marker}-link password" })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await guest.GetAsync($"/api/links/{linkId}/tree")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await guest.GetAsync($"/api/links/{linkId}/pages/{pageId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            var guestUpload = new HttpRequestMessage(HttpMethod.Post, $"/api/links/{linkId}/pages/{pageId}/attachments?name={Marker}-guest-file.txt")
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes($"{Marker} in a guest's file")),
            };
            guestUpload.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            guestUpload.Headers.Add(CsrfProtection.HeaderName, (await guest.GetStateAsync()).CsrfToken);
            (await guest.SendAsync(guestUpload)).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        (await owner.DeleteJsonAsync($"/api/pages/{pageId}/links/{linkId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // A file, by name and by content.
        var upload = new HttpRequestMessage(HttpMethod.Post, $"/api/pages/{pageId}/attachments?name={Marker}-file.txt")
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes($"{Marker} in a file")),
        };
        upload.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        upload.Headers.Add(CsrfProtection.HeaderName, (await owner.GetStateAsync()).CsrfToken);
        (await owner.SendAsync(upload)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // An import: notebook, note, body, tag, a file, and an item that is refused.
        var jex = new JexBuilder()
            .Folder("f", title: $"{Marker} notebook")
            .Note("n", "f", body: $"# {Marker} heading\n\n{Marker} body ![](:/{JexBuilder.Id("r")})", title: $"{Marker} note")
            .Note("secret", "f", body: $"{Marker} encrypted", title: $"{Marker} secret", extra: new() { ["encryption_applied"] = "1" })
            .Tag("t", title: $"{Marker} joplin tag")
            .NoteTag("n", "t")
            .Resource("r", $"{Marker}-resource.txt", Encoding.UTF8.GetBytes($"{Marker} resource"))
            .ToBytes();
        var import = new HttpRequestMessage(HttpMethod.Post, $"/api/workspaces/{workspaceId}/imports/joplin?name={Marker}-export.jex")
        {
            Content = new ByteArrayContent(jex),
        };
        import.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        import.Headers.Add(CsrfProtection.HeaderName, (await owner.GetStateAsync()).CsrfToken);
        var accepted = await owner.SendAsync(import);
        accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var importId = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var state = (await owner.GetFromJsonAsync<JsonElement>($"/api/imports/{importId}")).GetProperty("state").GetString();
            if (state is "completed" or "failed")
            {
                state.ShouldBe("completed");
                break;
            }

            clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(90), "the import did not end");
            await Task.Delay(100);
        }

        // Versions (run B.5b): every page written and imported above is captured, with the title that waited from the
        // rename, and one is read back. Then a page whose stored content is not a document, which no version can be made of.
        var capture = factory.Services.GetRequiredService<HistoryCapture>();
        Guid brokenId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
            foreach (var id in await db.Pages.Select(p => p.Id).ToListAsync())
            {
                (await capture.CaptureAsync(id, default)).ShouldBe(HistoryCaptureOutcome.Captured);
            }

            (await db.PageVersions.Select(v => v.Title).ToListAsync()).ShouldContain($"{Marker} renamed");
            var broken = await owner.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = $"{Marker} broken" });
            brokenId = (await broken.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("page").GetProperty("id").GetGuid();
            db.PageUpdates.Add(new PageUpdate { PageId = brokenId, UserId = (await owner.GetStateAsync()).User!.Id, Data = Encoding.UTF8.GetBytes($"{Marker} is not an update"), CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        (await capture.CaptureAsync(brokenId, default)).ShouldBe(HistoryCaptureOutcome.Unreadable);
        var versions = await owner.GetFromJsonAsync<VersionList>($"/api/pages/{pageId}/versions");
        (await owner.GetAsync($"/api/pages/{pageId}/versions/{versions!.Versions[0].Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await owner.GetFromJsonAsync<VersionList>($"/api/pages/{brokenId}/versions"))!.State.ShouldBe(HistoryStates.Failed);

        // A restore of the oldest version, which logs that it was made.
        var oldest = versions.Versions[^1];
        var version = await owner.GetFromJsonAsync<JsonElement>($"/api/pages/{pageId}");
        var restored = await owner.PostJsonAsync(
            $"/api/pages/{pageId}/versions/{oldest.Id}/restore",
            new { operationId = Guid.NewGuid(), expectedContent = versions.PageContent, expectedVersion = version.GetProperty("page").GetProperty("version").GetInt32() });
        restored.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Bad updates (run 2.2b): compaction sets the broken page's update aside, and a new page's content that is not an update is refused.
        (await factory.Services.GetRequiredService<Compactor>().CompactAsync(brokenId, default)).ShouldBe(CompactionResult.Refused);
        var refusedContent = await owner.PostJsonAsync(
            $"/api/workspaces/{workspaceId}/pages",
            new { id = Guid.NewGuid(), title = $"{Marker} copy", content = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Marker} is not an update")) });
        refusedContent.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // The metrics (run 2.10): refused, and read after all of the above. Their labels have fixed words and nothing else.
        using (var prometheus = factory.CreateClient())
        {
            (await MetricsText.AskAsync(prometheus, $"Bearer {Marker}-wrong-token")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            var metrics = await MetricsText.ReadAsync(prometheus, $"{Marker}-metrics-token");
            metrics.Families.Count.ShouldBeGreaterThan(20);
            metrics["inkpact_mails_total", "credentials"].ShouldBe(1);
            metrics.Families.SelectMany(f => f.Samples).SelectMany(s => s.Labels)
                .Where(l => l.Key != "le").Select(l => $"{l.Key}={l.Value}").Distinct().Order(StringComparer.Ordinal).ShouldBe(
                [
                    "area=api", "area=files", "area=search", "area=web",
                    "generation=0", "generation=1", "generation=2",
                    "operation=build", "operation=compact", "operation=diff", "operation=effects", "operation=fingerprint",
                    "operation=links", "operation=read", "operation=replace",
                    "outcome=certificate", "outcome=compacted", "outcome=credentials", "outcome=failed", "outcome=given_up",
                    "outcome=no_encryption", "outcome=not_sent", "outcome=nothing_to_do", "outcome=recipient_refused", "outcome=refused",
                    "outcome=sender_refused", "outcome=sent", "outcome=skipped", "outcome=timeout", "outcome=try_again",
                    "outcome=unavailable", "outcome=unreachable",
                    "reason=refused", "reason=unavailable",
                    "state=idle", "state=used",
                    "status=2xx", "status=3xx", "status=4xx", "status=5xx",
                    $"version={Inkpact.Api.Versions.AppVersion.Development}",
                    "way=mail", "way=push",
                ]);
        }

        factory.Logs.Entries.ShouldNotBeEmpty();
        factory.Logs.Entries
            .Where(e => e.Message.Contains(Marker, StringComparison.OrdinalIgnoreCase))
            .Select(e => $"{e.Level} {e.Category}: {e.Message}")
            .ShouldBeEmpty();
        provider.Secrets.Count.ShouldBeGreaterThan(8);
        foreach (var secret in provider.Secrets.Append(FakeOidcProvider.ClientSecret))
        {
            factory.Logs.Entries.Where(e => e.Message.Contains(secret, StringComparison.Ordinal)).Select(e => e.Category).ShouldBeEmpty();
        }

        // A share link's token is a secret like a password, and has no marker in it; and so is the one in a mail.
        foreach (var token in new[] { linkToken, resetToken, changeToken })
        {
            factory.Logs.Entries.Where(e => e.Message.Contains(token, StringComparison.Ordinal)).Select(e => e.Category).ShouldBeEmpty();
        }

        NpgsqlConnection.ClearAllPools();
    }

    [Fact]
    public async Task The_log_is_one_line_per_entry_in_utc_without_colour_codes_by_default()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());

        factory.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName.ShouldBe(ConsoleFormatterNames.Simple);
        var simple = factory.Services.GetRequiredService<IOptions<SimpleConsoleFormatterOptions>>().Value;
        simple.SingleLine.ShouldBeTrue();
        simple.UseUtcTimestamp.ShouldBeTrue();
        simple.TimestampFormat.ShouldNotBeNullOrEmpty();
        simple.ColorBehavior.ShouldBe(LoggerColorBehavior.Disabled);
    }

    [Fact]
    public async Task One_setting_makes_the_log_json_with_scopes_and_utc_times()
    {
        await using var factory = new InkpactFactory(
            await postgres.CreateMigratedDatabaseAsync(),
            settings: new Dictionary<string, string> { ["Logging:Console:FormatterName"] = "json" });

        factory.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName.ShouldBe(ConsoleFormatterNames.Json);
        var json = factory.Services.GetRequiredService<IOptions<JsonConsoleFormatterOptions>>().Value;
        json.IncludeScopes.ShouldBeTrue();
        json.UseUtcTimestamp.ShouldBeTrue();
        json.JsonWriterOptions.Indented.ShouldBeFalse();
    }
}
