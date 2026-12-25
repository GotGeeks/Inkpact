using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Inkpact.Api.Tests.Testing;

public enum FakeSignature
{
    Published,

    /// <summary>A key the provider does not publish, under the name of one it does.</summary>
    AnotherKey,

    /// <summary>A key the provider does not publish, under a name of its own.</summary>
    UnpublishedKey,

    /// <summary>HS256 with the client secret, as Authentik does without a signing key.</summary>
    ClientSecret,

    /// <summary>No signature at all.</summary>
    None,
}

/// <summary>What is different about the token of one answer; what is null is as it should be.</summary>
public sealed record FakeToken(
    string? Issuer = null,
    string? Audience = null,
    string? Nonce = null,
    DateTime? Expires = null,
    FakeSignature Signature = FakeSignature.Published,
    bool WithoutSubject = false,
    IReadOnlyDictionary<string, object>? Claims = null);

/// <summary>
/// An identity provider of the tests' own (run 2.8), on a loopback port: the discovery document, the keys and the token endpoint
/// are asked over real HTTP by the app; <see cref="Authorize"/> plays the person at the provider's login page. It is as strict
/// as a real one about the client secret, PKCE, the redirect address and using a code once.
/// </summary>
public sealed class FakeOidcProvider : IAsyncDisposable
{
    public const string ClientId = "inkpact-tests";
    public const string ClientSecret = "a client secret of at least thirty-two bytes";

    private readonly ConcurrentDictionary<string, Grant> _codes = new();
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _pushed = new();
    private readonly WebApplication _app;
    private RsaSecurityKey _key = NewKey();
    private bool _gone;

    private sealed record Grant(string Subject, string RedirectUri, string CodeChallenge, string? Nonce, FakeToken Token);

    private FakeOidcProvider(WebApplication app) => _app = app;

    public string Authority { get; private set; } = "";

    /// <summary>What the provider calls itself, in its description and its tokens. As in Authentik, it can be changed.</summary>
    public string Issuer { get; set; } = "";

    /// <summary>Replaces an answer of the provider: true when it did.</summary>
    public Func<HttpContext, Task<bool>>? Intercept { get; set; }

    /// <summary>Changes the description the provider gives of itself.</summary>
    public Action<Dictionary<string, object>>? Describe { get; set; }

    /// <summary>
    /// Takes what the app asks from the app itself, with the client secret, and gives it a name for the browser to come with
    /// (RFC 9126), as Authelia and Keycloak do. Set it before the app reads the description.
    /// </summary>
    public bool TakesPushedRequests { get; set; }

    /// <summary>Every token and code it handed out, to look for in the log.</summary>
    public ConcurrentQueue<string> Secrets { get; } = new();

    public static async Task<FakeOidcProvider> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var provider = new FakeOidcProvider(app);
        app.Run(provider.AnswerAsync);
        await app.StartAsync();
        provider.Authority = $"{app.Urls.Single()}/application/o/inkpact/";
        provider.Issuer = provider.Authority;
        return provider;
    }

    /// <summary>The settings of an app that uses this provider.</summary>
    public Dictionary<string, string> Settings(string? name = null) => new()
    {
        ["Oidc:Authority"] = Authority,
        ["Oidc:ClientId"] = ClientId,
        ["Oidc:ClientSecret"] = ClientSecret,
        ["Oidc:Name"] = name ?? "",
    };

    /// <summary>
    /// The person signs in at the provider as <paramref name="subject"/>: the address of the app that the provider sends the
    /// browser back to. It checks what the app asked for.
    /// </summary>
    public string Authorize(string url, string subject, FakeToken? token = null)
    {
        var asked = AskedOrPushed(url);
        url.ShouldStartWith($"{Authority}authorize?");
        asked["client_id"].ShouldBe(ClientId);
        asked["response_type"].ShouldBe("code");
        asked.ShouldNotContainKey("response_mode"); // the query is what a code comes in by default
        asked["scope"].ShouldBe("openid");
        asked["code_challenge_method"].ShouldBe("S256");
        asked["nonce"].ShouldNotBeNullOrEmpty();

        var code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
        Secrets.Enqueue(code);
        _codes[code] = new Grant(subject, asked["redirect_uri"], asked["code_challenge"], asked["nonce"], token ?? new FakeToken());
        return Return(asked, new() { ["code"] = code });
    }

    /// <summary>The provider sends the person back with an error instead.</summary>
    public string Refuse(string url, string error, string? description = null) =>
        Return(AskedOrPushed(url), new() { ["error"] = error, ["error_description"] = description });

    public static Dictionary<string, string> Asked(string url) =>
        QueryHelpers.ParseQuery(new Uri(url).Query).ToDictionary(p => p.Key, p => p.Value.ToString());

    private Dictionary<string, string> AskedOrPushed(string url)
    {
        var asked = Asked(url);
        return asked.TryGetValue("request_uri", out var name) ? _pushed[name] : asked;
    }

    /// <summary>The provider replaces its signing key; the old one is not published any more.</summary>
    public void ReplaceKey() => _key = NewKey();

    private static string Return(Dictionary<string, string> asked, Dictionary<string, string?> answer)
    {
        answer["state"] = asked["state"];
        return QueryHelpers.AddQueryString(asked["redirect_uri"], answer);
    }

    private async Task AnswerAsync(HttpContext http)
    {
        if (Intercept is { } intercept && await intercept(http))
        {
            return;
        }

        var root = new Uri(Authority).AbsolutePath;
        switch (http.Request.Path.Value)
        {
            case { } path when path == $"{root}.well-known/openid-configuration":
                var description = new Dictionary<string, object>
                {
                    ["issuer"] = Issuer,
                    ["authorization_endpoint"] = $"{Authority}authorize",
                    ["token_endpoint"] = $"{Authority}token",
                    ["jwks_uri"] = $"{Authority}jwks",
                    ["response_types_supported"] = new[] { "code" },
                    ["subject_types_supported"] = new[] { "public" },
                    ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
                };
                if (TakesPushedRequests)
                {
                    description["pushed_authorization_request_endpoint"] = $"{Authority}par";
                }

                Describe?.Invoke(description);
                await http.Response.WriteAsJsonAsync(description);
                break;
            case { } path when path == $"{root}jwks":
                var key = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });
                await http.Response.WriteAsJsonAsync(new { keys = new[] { new { kty = key.Kty, use = "sig", alg = "RS256", kid = key.Kid, n = key.N, e = key.E } } });
                break;
            case { } path when path == $"{root}token":
                await RedeemAsync(http);
                break;
            case { } path when path == $"{root}par":
                await TakePushedAsync(http);
                break;
            default:
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                break;
        }
    }

    private async Task TakePushedAsync(HttpContext http)
    {
        var form = (await http.Request.ReadFormAsync()).ToDictionary(p => p.Key, p => p.Value.ToString());
        if (form["client_id"] != ClientId || form["client_secret"] != ClientSecret)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await http.Response.WriteAsJsonAsync(new { error = "invalid_client" });
            return;
        }

        var name = $"urn:ietf:params:oauth:request_uri:{Guid.NewGuid():N}";
        _pushed[name] = form;
        http.Response.StatusCode = StatusCodes.Status201Created;
        await http.Response.WriteAsJsonAsync(new { request_uri = name, expires_in = 60 });
    }

    private async Task RedeemAsync(HttpContext http)
    {
        var form = await http.Request.ReadFormAsync();
        async Task FailAsync(string error)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsJsonAsync(new { error, error_description = $"The provider says no to {form["client_id"]}" });
        }

        if (form["client_id"] != ClientId || form["client_secret"] != ClientSecret)
        {
            await FailAsync("invalid_client");
            return;
        }

        if (form["grant_type"] != "authorization_code"
            || !_codes.TryRemove(form["code"].ToString(), out var grant)
            || form["redirect_uri"] != grant.RedirectUri
            || WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) != grant.CodeChallenge)
        {
            await FailAsync("invalid_grant");
            return;
        }

        var idToken = IdToken(grant);
        var accessToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
        Secrets.Enqueue(idToken);
        Secrets.Enqueue(accessToken);
        await http.Response.WriteAsJsonAsync(new { access_token = accessToken, token_type = "Bearer", expires_in = 300, id_token = idToken });
    }

    private string IdToken(Grant grant)
    {
        var token = grant.Token;
        var claims = new Dictionary<string, object>(token.Claims ?? new Dictionary<string, object>());
        if (!token.WithoutSubject)
        {
            claims["sub"] = grant.Subject;
        }

        if ((token.Nonce ?? grant.Nonce) is { } nonce)
        {
            claims["nonce"] = nonce;
        }

        var now = DateTime.UtcNow;
        var expires = token.Expires ?? now.AddMinutes(5);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = token.Issuer ?? Issuer,
            Audience = token.Audience ?? ClientId,
            IssuedAt = expires.AddMinutes(-10),
            NotBefore = expires.AddMinutes(-10),
            Expires = expires,
            Claims = claims,
            SigningCredentials = token.Signature switch
            {
                FakeSignature.Published => new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
                FakeSignature.AnotherKey => new SigningCredentials(new RsaSecurityKey(RSA.Create(2048)) { KeyId = _key.KeyId }, SecurityAlgorithms.RsaSha256),
                FakeSignature.UnpublishedKey => new SigningCredentials(NewKey(), SecurityAlgorithms.RsaSha256),
                FakeSignature.ClientSecret => new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ClientSecret)), SecurityAlgorithms.HmacSha256),
                _ => null,
            },
        });
    }

    private static RsaSecurityKey NewKey() => new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };

    /// <summary>Also for a test in which the provider goes away: twice is fine.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_gone)
        {
            _gone = true;
            await _app.StopAsync(new CancellationToken(canceled: true));
            await _app.DisposeAsync();
        }
    }
}
