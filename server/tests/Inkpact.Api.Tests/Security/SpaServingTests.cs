using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Security;

public class SpaServingTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private async Task<(InkpactFactory Factory, HttpClient Client, FakeWebRoot WebRoot)> StartAsync(bool withIndex = true)
    {
        var webRoot = new FakeWebRoot(withIndex);
        var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(), webRoot: webRoot.Path);
        return (factory, factory.CreateClient(), webRoot);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/workspace/notes/123")]
    [InlineData("/login")]
    public async Task The_shell_is_served_for_the_root_and_for_client_side_routes(string path)
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        var response = await client.GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        (await response.Content.ReadAsStringAsync()).ShouldBe(FakeWebRoot.IndexHtml);
        response.Headers.CacheControl!.NoCache.ShouldBeTrue();
    }

    [Fact]
    public async Task Hashed_assets_are_cached_for_a_year_and_marked_immutable()
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        var response = await client.GetAsync("/assets/app-abc123.js");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cacheControl = response.Headers.CacheControl!;
        cacheControl.Public.ShouldBeTrue();
        cacheControl.MaxAge.ShouldBe(TimeSpan.FromDays(365));
        response.Headers.CacheControl!.ToString().ShouldContain("immutable");
    }

    /// <summary>
    /// The build writes the compressed copies next to the file (<c>web/pwa/compressAssets.ts</c>). Here they say which one
    /// they are, so that a test sees which one it got.
    /// </summary>
    private static void WriteCompressedCopies(FakeWebRoot webRoot, params string[] extensions)
    {
        foreach (var extension in extensions)
        {
            File.WriteAllText(Path.Combine(webRoot.Path, "assets", $"app-abc123.js{extension}"), $"a {extension} copy");
        }
    }

    private static async Task<HttpResponseMessage> GetAssetAsync(HttpClient client, string? acceptEncoding, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, "/assets/app-abc123.js");
        if (acceptEncoding is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        }

        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData("gzip, deflate, br, zstd", "br", "a .br copy")]
    [InlineData("gzip, deflate", "gzip", "a .gz copy")]
    [InlineData("br;q=0, gzip", "gzip", "a .gz copy")]
    [InlineData("BR", "br", "a .br copy")]
    [InlineData("identity", null, "console.log('app')")]
    [InlineData("br;q=0, gzip;q=0", null, "console.log('app')")]
    [InlineData(null, null, "console.log('app')")]
    public async Task An_asset_is_sent_as_the_compressed_copy_the_browser_takes(string? accepted, string? encoding, string body)
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;
        WriteCompressedCopies(webRoot, ".br", ".gz");

        var response = await GetAssetAsync(client, accepted);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBe(encoding is null ? [] : [encoding]);
        (await response.Content.ReadAsStringAsync()).ShouldBe(body);
        // Whichever it is: still a script, still cached for good, and a cache in between keeps them apart.
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/javascript");
        response.Headers.CacheControl!.ToString().ShouldContain("immutable");
        response.Headers.Vary.ShouldBe(["Accept-Encoding"]);
    }

    [Fact]
    public async Task An_asset_without_a_compressed_copy_is_sent_as_it_is()
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        var none = await GetAssetAsync(client, "br, gzip");
        WriteCompressedCopies(webRoot, ".gz");
        var onlyGzip = await GetAssetAsync(client, "br, gzip");

        none.Content.Headers.ContentEncoding.ShouldBeEmpty();
        (await none.Content.ReadAsStringAsync()).ShouldBe("console.log('app')");
        onlyGzip.Content.Headers.ContentEncoding.ShouldBe(["gzip"]);
    }

    [Fact]
    public async Task The_head_of_an_asset_is_that_of_its_compressed_copy()
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;
        WriteCompressedCopies(webRoot, ".br");

        var response = await GetAssetAsync(client, "br", HttpMethod.Head);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
        response.Content.Headers.ContentLength.ShouldBe("a .br copy".Length);
    }

    /// <summary>
    /// On purpose: the size of a compressed answer gives away whether two parts of it are alike (BREACH). The page list is
    /// the one exception, see <c>CompressedAnswersTests</c>.
    /// </summary>
    [Fact]
    public async Task An_answer_of_the_api_and_the_shell_are_not_compressed()
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        foreach (var path in new[] { "/api/auth/state", "/" })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "br, gzip");

            var response = await client.SendAsync(request);

            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            response.Content.Headers.ContentEncoding.ShouldBeEmpty();
            response.Headers.Vary.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Other_static_files_are_always_revalidated()
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        var response = await client.GetAsync("/robots.txt");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoCache.ShouldBeTrue();
    }

    [Theory]
    [InlineData("/api/nope")]
    [InlineData("/api/pages/123/children")]
    [InlineData("/api")]
    public async Task An_unknown_api_path_is_a_json_404_and_never_the_shell(string path)
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        var response = await client.GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        if (path != "/api")
        {
            response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
            var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
            body.ShouldNotBeNull();
            body["code"].ShouldBe("not_found");
        }

        (await response.Content.ReadAsStringAsync()).ShouldNotContain("<html");
    }

    [Fact]
    public async Task A_missing_asset_is_a_404_and_not_the_shell()
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        var response = await client.GetAsync("/assets/missing.js");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("<html");
    }

    [Fact]
    public async Task Without_a_built_bundle_the_app_still_starts_and_answers_404()
    {
        var (factory, client, webRoot) = await StartAsync(withIndex: false);
        using var _ = webRoot;
        await using var __ = factory;

        (await client.GetAsync("/")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync("/api/health")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_api_health_endpoint_is_never_cached()
    {
        var (factory, client, webRoot) = await StartAsync();
        using var _ = webRoot;
        await using var __ = factory;

        var response = await client.GetAsync("/api/health");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }
}
