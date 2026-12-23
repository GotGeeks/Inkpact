using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inkpact.Api.Auth;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Security;

/// <summary>
/// Postgres takes no NUL character in text. What a person types is one line without control characters by the time it is
/// stored, so such text is cleaned, or refused when nothing is left of it, and never a server error.
/// </summary>
public class NulInTextTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private async Task<(InkpactFactory Factory, HttpClient Client, Guid WorkspaceId)> StartAsync()
    {
        var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        var client = await factory.SignedInClientAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        return (factory, client, await scope.ServiceProvider.GetRequiredService<InkpactDbContext>().Workspaces.Select(w => w.Id).SingleAsync());
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task A_page_title_is_cleaned_when_the_page_is_made_and_when_it_is_renamed()
    {
        var (factory, client, workspaceId) = await StartAsync();
        await using var disposeFactory = factory;

        var made = await client.PostJsonAsync($"/api/workspaces/{workspaceId}/pages", new { title = " Shop\0ping\u0007\tlist\r\nof today " });

        made.StatusCode.ShouldBe(HttpStatusCode.Created);
        var page = (await JsonAsync(made)).GetProperty("page");
        page.GetProperty("title").GetString().ShouldBe("Shopping list of today");

        var renamed = await client.PatchJsonAsync($"/api/pages/{page.GetProperty("id").GetGuid()}", new { title = "\0" });

        renamed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await JsonAsync(renamed)).GetProperty("page").GetProperty("title").GetString().ShouldBe("");
    }

    [Fact]
    public async Task A_workspace_name_is_cleaned_and_refused_when_nothing_is_left()
    {
        var (factory, client, workspaceId) = await StartAsync();
        await using var disposeFactory = factory;

        (await JsonAsync(await client.PostJsonAsync("/api/workspaces", new { name = "Fam\0ily" }))).GetProperty("name").GetString().ShouldBe("Family");
        (await JsonAsync(await client.PatchJsonAsync($"/api/workspaces/{workspaceId}", new { name = "Wo\0rk" }))).GetProperty("name").GetString().ShouldBe("Work");

        var empty = await client.PostJsonAsync("/api/workspaces", new { name = " \0 " });
        (empty.StatusCode, await empty.ReadErrorAsync()).ShouldBe((HttpStatusCode.BadRequest, new ApiError("workspace_name_invalid", "name")));
    }

    [Fact]
    public async Task A_display_name_is_cleaned_and_refused_when_nothing_is_left()
    {
        var (factory, client, _) = await StartAsync();
        await using var disposeFactory = factory;

        (await JsonAsync(await client.PatchJsonAsync("/api/account", new { displayName = "Jo\0s" }))).GetProperty("displayName").GetString().ShouldBe("Jos");

        var empty = await client.PatchJsonAsync("/api/account", new { displayName = "\0" });
        (empty.StatusCode, await empty.ReadErrorAsync()).ShouldBe((HttpStatusCode.BadRequest, new ApiError("display_name_invalid", "displayName")));
    }

    [Fact]
    public async Task Setup_cleans_both_names()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        var client = factory.CreateClient();

        (await client.PostJsonAsync("/api/auth/setup", new
        {
            setupCode = InkpactFactory.SetupCode,
            email = AuthTestExtensions.Email,
            displayName = "J\0os",
            password = AuthTestExtensions.Password,
            workspaceName = "Pri\0vate",
        })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await client.GetStateAsync()).User!.DisplayName.ShouldBe("Jos");
        (await JsonAsync(await client.GetAsync("/api/workspaces")))[0].GetProperty("name").GetString().ShouldBe("Private");
    }

    [Fact]
    public async Task A_push_address_with_one_is_refused()
    {
        var (factory, client, _) = await StartAsync();
        await using var disposeFactory = factory;

        var response = await client.PostJsonAsync("/api/push/subscriptions", new { endpoint = "https://fcm.googleapis.com/fcm/send/a\0b", locale = "en" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadErrorAsync()).Field.ShouldBe("endpoint");
    }
}
