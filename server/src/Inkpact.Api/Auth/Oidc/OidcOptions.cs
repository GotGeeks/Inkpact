using Inkpact.Api.Import;

namespace Inkpact.Api.Auth.Oidc;

/// <summary>
/// The identity provider people may sign in through (run 2.8): Authentik, Authelia, Keycloak or another that speaks OpenID
/// Connect. Read and checked at start-up, so half a configuration stops the app with a line that says what is missing,
/// instead of failing at the first login. Without any of it there is no provider, and the app is as it was.
/// </summary>
public sealed class OidcOptions
{
    public const string SectionName = "Oidc";
    public const int MaxNameLength = 60;

    private const string Discovery = "/.well-known/openid-configuration";

    /// <summary>The provider's address; null when there is no provider.</summary>
    public Uri? Authority { get; private init; }

    public string ClientId { get; private init; } = "";

    public string ClientSecret { get; private init; } = "";

    /// <summary>What the button calls the provider, such as "Authentik"; null leaves that to the client's own words.</summary>
    public string? Name { get; private init; }

    public bool Enabled => Authority is not null;

    public static OidcOptions From(IConfiguration config)
    {
        var section = config.GetSection(SectionName);
        // Unraid passes a template's field even when it is left empty: a blank value is not set.
        string? Read(string key) => section[key]?.Trim() is { Length: > 0 } value ? value : null;

        var authority = Read("Authority");
        var clientId = Read("ClientId");
        var clientSecret = Read("ClientSecret");
        if (authority is null && clientId is null && clientSecret is null)
        {
            return new OidcOptions();
        }

        foreach (var (key, value) in new[] { ("Authority", authority), ("ClientId", clientId), ("ClientSecret", clientSecret) })
        {
            if (value is null)
            {
                throw new InvalidOperationException($"{SectionName}:{key} is not set, while other {SectionName} settings are. Set all three of Authority, ClientId and ClientSecret, or none.");
            }
        }

        // The address of the provider's description is what many guides show; the authority is the part before it.
        if (authority!.EndsWith(Discovery, StringComparison.OrdinalIgnoreCase))
        {
            authority = authority[..^Discovery.Length];
        }

        if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri) || !IsAllowed(uri)
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw new InvalidOperationException($"{SectionName}:Authority must be the provider's https:// address, without a query.");
        }

        var name = Read("Name") is { } typed ? ContentRules.CleanLine(typed) : null;
        if (name?.Length > MaxNameLength)
        {
            throw new InvalidOperationException($"{SectionName}:Name must be {MaxNameLength} characters at most.");
        }

        return new OidcOptions { Authority = uri, ClientId = clientId!, ClientSecret = clientSecret!, Name = string.IsNullOrEmpty(name) ? null : name };
    }

    /// <summary>
    /// Whether the provider may be at this address: HTTPS, as the client secret and the tokens go there, or a loopback address
    /// (development and the tests). Every address the provider names for itself goes through here too.
    /// </summary>
    internal static bool IsAllowed(Uri address) =>
        address.IsAbsoluteUri && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback));
}
