using System.Security.Cryptography;
using System.Text;

namespace Inkpact.Api.Metrics;

/// <summary>
/// The token that <c>GET /metrics</c> asks for (run 2.10). Without one there are no metrics: the address says that it is not there, and
/// nothing listens. Read and checked at start-up, so a token that anyone could guess stops the app with a line that says so.
/// </summary>
public sealed class MetricsOptions
{
    public const string SectionName = "Metrics";

    /// <summary>Nothing slows down guessing, so the token has to be too long for it.</summary>
    public const int MinTokenLength = 16;

    private byte[]? _tokenHash;

    public bool Enabled => _tokenHash is not null;

    public static MetricsOptions From(IConfiguration config)
    {
        // Unraid passes a template's field even when it is left empty: a blank value is not set.
        if (config[$"{SectionName}:Token"]?.Trim() is not { Length: > 0 } token)
        {
            return new MetricsOptions();
        }

        // What an Authorization header can carry after "Bearer".
        if (token.Length < MinTokenLength || !token.All(c => char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c)))
        {
            throw new InvalidOperationException(
                $"{SectionName}:Token must be at least {MinTokenLength} letters, digits or - . _ ~ + / = without spaces. Make one with: openssl rand -hex 32");
        }

        return new MetricsOptions { _tokenHash = Hash(token) };
    }

    /// <summary>Whether this is the token. As long for one that is nearly right as for one that is not.</summary>
    public bool Matches(string? token) =>
        _tokenHash is not null && token is not null && CryptographicOperations.FixedTimeEquals(Hash(token), _tokenHash);

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
