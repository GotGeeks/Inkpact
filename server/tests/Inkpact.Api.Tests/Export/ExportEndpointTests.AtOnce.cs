using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Inkpact.Api.Auth;
using Inkpact.Api.Export;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Export;

/// <summary>How many exports run at the same time (run 2.9c), and that a place comes free however an export ends.</summary>
public sealed partial class ExportEndpointTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private ExportSlots Slots => _factory.Services.GetRequiredService<ExportSlots>();

    private async Task<HttpClient> ViewerAsync(string name)
    {
        var email = $"{name}@example.com";
        await UseDbAsync(async db =>
        {
            var user = new User { Email = email, DisplayName = name, PasswordHash = new Argon2PasswordHasher().Hash(AuthTestExtensions.Password), CreatedAt = DateTimeOffset.UtcNow };
            db.Users.Add(user);
            db.WorkspaceMembers.Add(new WorkspaceMember { WorkspaceId = _workspaceId, UserId = user.Id, Role = WorkspaceRole.Viewer, CreatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        var client = _factory.CreateClient();
        (await client.LoginAsync(email)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return client;
    }

    private static async Task ShouldBeBusyAsync(HttpClient person, string address)
    {
        foreach (var path in new[] { $"{address}/check", address })
        {
            var response = await person.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            (await response.Content.ReadFromJsonAsync<ApiError>())!.Code.ShouldBe("export_busy");
        }
    }

    private async Task<Guid> OwnerIdAsync() => await UseDbAsync(db => Task.FromResult(db.Users.Single(u => u.IsAdmin).Id));

    private async Task UntilFreeAsync(Guid person)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!Slots.IsFree(person))
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the place did not come free");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task One_person_makes_one_at_a_time_and_the_server_as_many_as_it_is_set_to()
    {
        var (reached, release) = (new SemaphoreSlim(0), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        await StartAsync(
            new JsonCodec
            {
                Each = async inputs =>
                {
                    // Not the check, which reads nothing.
                    if (inputs.Count > 0)
                    {
                        reached.Release();
                        await release.Task.WaitAsync(Patience);
                    }
                },
            },
            settings: new Dictionary<string, string> { ["Export:MaxAtOnce"] = "2" });
        await PageAsync("Page", document: Pm.Doc(Pm.P(Pm.T("text"))));
        var (sam, kim) = (await ViewerAsync("sam"), await ViewerAsync("kim"));
        var address = $"/api/workspaces/{_workspaceId}/export";

        var first = _owner.GetAsync(address);
        (await reached.WaitAsync(Patience)).ShouldBeTrue();
        await ShouldBeBusyAsync(_owner, address);
        (await sam.GetAsync($"{address}/check")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var second = sam.GetAsync(address);
        (await reached.WaitAsync(Patience)).ShouldBeTrue();
        await ShouldBeBusyAsync(kim, address);

        release.SetResult();
        (await first.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await second.WaitAsync(Patience)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await kim.GetAsync(address)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await _owner.GetAsync(address)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_place_is_free_after_an_export_that_failed()
    {
        await ShouldBeCutAsync(new JsonCodec { DownAfter = 1 });
        await UntilFreeAsync(await OwnerIdAsync());

        await StartAsync(new JsonCodec { Down = true });
        await PageAsync("Page");
        (await _owner.GetAsync($"/api/workspaces/{_workspaceId}/export")).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        await UntilFreeAsync(await OwnerIdAsync());
    }

    /// <summary>A page with a file that is larger than everything between the server and a client that reads nothing can hold.</summary>
    private async Task LargeLibraryAsync()
    {
        var page = await PageAsync("Large");
        var file = await FileAsync(page, "large.bin", RandomNumberGenerator.GetBytes(48 * 1024 * 1024));
        await UseDbAsync(async db =>
        {
            db.PageUpdates.Add(Update(page, Pm.Doc(Pm.P(Pm.File(file, "large.bin")))));
            return await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task A_place_is_free_after_a_download_that_was_cancelled()
    {
        await LargeLibraryAsync();
        var owner = await OwnerIdAsync();

        var response = await _owner.GetAsync($"/api/workspaces/{_workspaceId}/export", HttpCompletionOption.ResponseHeadersRead);
        Slots.IsFree(owner).ShouldBeFalse();
        response.Dispose();

        await UntilFreeAsync(owner);
    }

    /// <summary>
    /// On a real connection, as the test server knows no slow clients: the browser takes the start of the download and then nothing.
    /// Kestrel's lowest speed is set high, so that the test does not wait for minutes.
    /// </summary>
    [Fact]
    public async Task A_place_is_free_after_a_download_that_hangs()
    {
        await LargeLibraryAsync();
        var owner = await OwnerIdAsync();
        await using var app = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<KestrelServerOptions>(kestrel =>
            {
                kestrel.Limits.MinResponseDataRate = new MinDataRate(10_000_000, TimeSpan.FromSeconds(2));
                // Any free port.
                kestrel.Listen(IPAddress.Loopback, 0);
            })));
        app.UseKestrel();
        app.StartServer();
        var address = app.ClientOptions.BaseAddress;
        var cookies = new CookieContainer();
        using var browser = new HttpClient(new HttpClientHandler { CookieContainer = cookies }) { BaseAddress = address };
        (await browser.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var slots = app.Services.GetRequiredService<ExportSlots>();

        using var hanging = new TcpClient { ReceiveBufferSize = 4096 };
        await hanging.ConnectAsync(address.Host, address.Port);
        var stream = hanging.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET /api/workspaces/{_workspaceId}/export HTTP/1.1\r\nHost: {address.Authority}\r\nCookie: {cookies.GetCookieHeader(address)}\r\n\r\n"));
        var start = new byte[12];
        await stream.ReadExactlyAsync(start);
        Encoding.ASCII.GetString(start).ShouldBe("HTTP/1.1 200");
        slots.IsFree(owner).ShouldBeFalse();

        // Still connected, and reading nothing.
        var deadline = DateTime.UtcNow + Patience;
        while (!slots.IsFree(owner))
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the place did not come free");
            await Task.Delay(50);
        }
    }

    [Fact]
    public void A_place_that_is_given_back_twice_is_one_place()
    {
        var slots = new ExportSlots(new ExportOptions { MaxAtOnce = 1 });
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var workspace = Guid.NewGuid();
        var place = slots.TryTake(first, workspace).ShouldNotBeNull();
        slots.TryTake(second, workspace).ShouldBeNull();
        place.Dispose();

        slots.TryTake(first, workspace).ShouldNotBeNull();
        place.Dispose();

        slots.TryTake(second, workspace).ShouldBeNull();
    }

    [Fact]
    public void An_export_is_of_one_person_and_one_workspace_until_it_ends()
    {
        var slots = new ExportSlots(new ExportOptions());
        var (person, workspace) = (Guid.NewGuid(), Guid.NewGuid());
        var place = slots.TryTake(person, workspace).ShouldNotBeNull();

        slots.IsExporting(person, workspace).ShouldBeTrue();
        slots.IsExporting(person).ShouldBeTrue();
        slots.IsExporting(person, Guid.NewGuid()).ShouldBeFalse();
        slots.IsExporting(Guid.NewGuid(), workspace).ShouldBeFalse();

        place.Dispose();
        slots.IsExporting(person).ShouldBeFalse();
    }
}
