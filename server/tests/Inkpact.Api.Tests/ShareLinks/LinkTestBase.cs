using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Security;
using Inkpact.Api.ShareLinks;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.ShareLinks;

/// <summary>
/// A workspace owned by Jos (the administrator) with a notebook, a child and a grandchild of it, and a page beside the
/// notebook; and what the share link tests do with it: other people, links, guests, and a look into the database.
/// </summary>
public abstract class LinkTestBase(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    protected InkpactFactory Factory { get; private set; } = null!;

    /// <summary>The app's clock. It starts at the real time: the test client's cookie jar judges a cookie's expiry by the real one.</summary>
    protected MutableTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    protected SyncUser Jos { get; private set; } = null!;

    protected Guid WorkspaceId { get; private set; }

    protected Guid Notebook { get; private set; }

    protected Guid Child { get; private set; }

    protected Guid Grandchild { get; private set; }

    protected Guid Sibling { get; private set; }

    /// <summary>Further settings for the app, before it starts.</summary>
    protected virtual IReadOnlyDictionary<string, string>? Settings => null;

    protected virtual Inkpact.Api.Admin.IDiskSpace? Disks => null;

    protected virtual Inkpact.Data.Upgrade.IPgDumpRunner? PgDump => null;

    protected virtual HttpMessageHandler? PushService => null;

    protected virtual int PerAddressPerMinute => 1000;

    /// <summary>For a test that starts an app of its own.</summary>
    protected Task<string> CreateDatabaseAsync() => postgres.CreateMigratedDatabaseAsync();

    public async Task InitializeAsync()
    {
        Factory = new InkpactFactory(
            await postgres.CreateMigratedDatabaseAsync(), time: Time, settings: Settings, perAddressPerMinute: PerAddressPerMinute,
            disks: Disks, pgDump: PgDump, pushService: PushService);
        Jos = await SyncUser.SetUpAdministratorAsync(Factory);
        WorkspaceId = await UseDbAsync(db => db.Workspaces.Select(w => w.Id).SingleAsync());
        Notebook = await PageAsync(null, "Household", folder: true);
        Child = await PageAsync(Notebook, "Groceries", folder: true);
        Grandchild = await PageAsync(Child, "Dairy");
        Sibling = await PageAsync(null, "Private");
    }

    public virtual async Task DisposeAsync() => await Factory.DisposeAsync();

    protected async Task<T> UseDbAsync<T>(Func<InkpactDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<InkpactDbContext>());
    }

    protected async Task<Guid> PageAsync(Guid? parentId, string title, SyncUser? by = null, bool folder = false)
    {
        var response = await (by ?? Jos).Http.PostJsonAsync($"/api/workspaces/{WorkspaceId}/pages", new { title, parentId, kind = folder ? "folder" : "page" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PageChange>())!.Page.Id;
    }

    protected sealed record Person(Guid Id, string Email, SyncUser User);

    /// <summary>Someone with an account and this role in Jos's workspace, or none.</summary>
    protected async Task<Person> PersonAsync(string name, WorkspaceRole? role = null)
    {
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
        var hasher = Factory.Services.GetRequiredService<IPasswordHasher>();
        var id = await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = name, PasswordHash = hasher.Hash(AuthTestExtensions.Password), CreatedAt = Time.GetUtcNow() };
            db.Users.Add(user);
            if (role is { } given)
            {
                db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = WorkspaceId, UserId = user.Id, Role = given, CreatedAt = Time.GetUtcNow() });
            }

            await db.SaveChangesAsync();
            return user.Id;
        });
        return new Person(id, email, await SyncUser.LogInAsync(Factory, email));
    }

    // ---- links ---------------------------------------------------------------------------------------------------------

    protected static Task<HttpResponseMessage> MakeLinkRawAsync(SyncUser by, Guid pageId, object body) =>
        by.Http.PostJsonAsync($"/api/pages/{pageId}/links", body);

    protected sealed record MadeLink(LinkCreated Created, string Token)
    {
        public Guid Id => Created.Id;
    }

    protected async Task<MadeLink> MakeLinkAsync(
        Guid pageId, string role = "viewer", DateTimeOffset? expiresAt = null, string? password = null, SyncUser? by = null)
    {
        var response = await MakeLinkRawAsync(by ?? Jos, pageId, new { role, expiresAt, password });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var created = (await response.Content.ReadFromJsonAsync<LinkCreated>())!;
        return new MadeLink(created, created.Url[(created.Url.IndexOf('#') + 1)..]);
    }

    protected static Task<HttpResponseMessage> OpenAsync(HttpClient guest, string? token, string? password = null) =>
        guest.PostJsonAsync("/api/links/open", new { token, password });

    /// <summary>A browser with no account that has opened the link.</summary>
    protected async Task<HttpClient> GuestAsync(MadeLink link, string? password = null, bool https = false)
    {
        var guest = https ? Factory.CreateHttpsClient() : Factory.CreateClient();
        (await OpenAsync(guest, link.Token, password)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return guest;
    }

    /// <summary>A guest's browser of which the cookies can be read, as a socket needs them.</summary>
    protected sealed record Browser(HttpClient Http, System.Net.CookieContainer Cookies, Guid LinkId)
    {
        public string CookieHeader => Cookies.GetCookieHeader(new Uri($"http://localhost/api/links/{LinkId}/sync"));
    }

    protected async Task<Browser> BrowserAsync(MadeLink link, string? password = null)
    {
        var cookies = new System.Net.CookieContainer();
        var http = Factory.CreateDefaultClient(new Uri("http://localhost"), new CookieContainerHandler(cookies));
        (await OpenAsync(http, link.Token, password)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return new Browser(http, cookies, link.Id);
    }

    protected Task<WebSocket> OpenSocketAsync(Guid linkId, string? cookie, string? origin = "http://localhost")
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

    protected static async Task ExpectAsync(Task<HttpResponseMessage> request, HttpStatusCode status, string code)
    {
        var response = await request;
        response.StatusCode.ShouldBe(status);
        (await response.ReadErrorAsync()).Code.ShouldBe(code);
    }

    protected Task<List<(string Type, Guid? UserId, string? Email, Guid? WorkspaceId, Guid? PageId)>> AuditAsync(string prefix = "link_") =>
        UseDbAsync(async db => (await db.AuditEvents.Where(e => e.Type.StartsWith(prefix)).OrderBy(e => e.Id)
                .Select(e => new { e.Type, e.UserId, e.Email, e.WorkspaceId, e.PageId }).ToListAsync())
            .Select(e => (e.Type, e.UserId, e.Email, e.WorkspaceId, e.PageId)).ToList());

    protected static byte[] HashOf(string token) => SHA256.HashData(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(token));

    // ---- files ---------------------------------------------------------------------------------------------------------

    protected static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string path, byte[] bytes, string name = "file.bin", bool withToken = true)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(AcceptsFileUpload.ContentType);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{path}?name={Uri.EscapeDataString(name)}") { Content = content };
        if (withToken)
        {
            request.Headers.Add(CsrfProtection.HeaderName, (await client.GetStateAsync()).CsrfToken);
        }

        return await client.SendAsync(request);
    }

    /// <summary>A file Jos adds to a page through the ordinary endpoint.</summary>
    protected async Task<Guid> AttachAsync(Guid pageId, byte[] bytes, string name)
    {
        var response = await UploadAsync(Jos.Http, $"/api/pages/{pageId}/attachments", bytes, name);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<AttachmentDto>())!.Id;
    }
}
