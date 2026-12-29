using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Api.Web;
using Inkpact.Data;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Security;

public class CompressedAnswersTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private InkpactFactory _factory = null!;
    private HttpClient _owner = null!;
    private Guid _workspaceId;

    public async Task InitializeAsync()
    {
        _factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _owner = await _factory.SignedInClientAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        _workspaceId = await scope.ServiceProvider.GetRequiredService<InkpactDbContext>().Workspaces.Select(w => w.Id).SingleAsync();
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private string PageList => $"/api/workspaces/{_workspaceId}/pages";

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? acceptEncoding)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (acceptEncoding is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        }

        return await client.SendAsync(request);
    }

    /// <summary>
    /// The list that says which answers are compressed. Before you add one: can someone else add to that answer, and is there
    /// anything in it that they may not know? Then its size gives that away (BREACH), and it belongs in
    /// <c>docs/threat-model.md</c> or stays as it is.
    /// </summary>
    [Fact]
    public void Only_the_page_list_is_compressed()
    {
        var compressed = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<CompressedAnswers.Metadata>() is not null)
            .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText}");

        compressed.ShouldBe(["GET /api/workspaces/{workspaceId}/pages"]);
    }

    [Theory]
    [InlineData("gzip, deflate, br, zstd", "br")]
    [InlineData("gzip, deflate", "gzip")]
    [InlineData("br;q=0, gzip", "gzip")]
    [InlineData("identity", null)]
    [InlineData(null, null)]
    public async Task The_page_list_is_sent_as_the_browser_takes_it(string? accepted, string? encoding)
    {
        for (var i = 0; i < 20; i++)
        {
            (await _owner.PostJsonAsync(PageList, new { title = $"Page {i}" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        var response = await GetAsync(_owner, PageList, accepted);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBe(encoding is null ? [] : [encoding]);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var sent = await response.Content.ReadAsByteArrayAsync();
        var json = Decompress(sent, encoding);
        JsonSerializer.Deserialize<TreeDto>(json, JsonSerializerOptions.Web)!.Pages.Count(p => p.Title.StartsWith("Page ", StringComparison.Ordinal)).ShouldBe(20);
        if (encoding is not null)
        {
            sent.Length.ShouldBeLessThan(json.Length / 2);
        }
    }

    /// <summary>Behind a proxy the app sees HTTPS, for which the framework compresses nothing unless it is told to.</summary>
    [Fact]
    public async Task The_page_list_is_compressed_over_https_too()
    {
        var client = _factory.CreateHttpsClient();
        (await client.LoginAsync()).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var response = await GetAsync(client, PageList, "br");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
    }

    [Fact]
    public async Task Someone_who_may_not_see_the_list_gets_the_same_refusal_as_before()
    {
        var stranger = _factory.CreateClient();

        var response = await GetAsync(stranger, PageList, "br, gzip");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentEncoding.ShouldBeEmpty();
    }

    private static byte[] Decompress(byte[] sent, string? encoding)
    {
        using var source = new MemoryStream(sent);
        using Stream plain = encoding switch
        {
            "br" => new BrotliStream(source, CompressionMode.Decompress),
            "gzip" => new GZipStream(source, CompressionMode.Decompress),
            _ => source,
        };
        using var result = new MemoryStream();
        plain.CopyTo(result);
        return result.ToArray();
    }
}
