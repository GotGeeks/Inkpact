using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Inkpact.Api.Auth.Oidc;

/// <summary>
/// Why a flow failed: the code for the person, and a reason for whoever set the provider up, which goes to the log. The reason
/// is one of our own words, never the exception's text: that can hold what the provider wrote, or parts of a token.
/// </summary>
internal readonly record struct OidcFailure(string Code, string Reason)
{
    public const string BrowserUnknown = "browser_unknown";

    private const string ProviderError = "provider_error ";

    /// <summary>
    /// The provider was there and refused what it was asked, such as for a wrong client secret: trying again later does not
    /// help. The two errors it has for "not now" are left out.
    /// </summary>
    public bool IsRefusalOfProvider =>
        Reason.StartsWith(ProviderError, StringComparison.Ordinal)
        && Reason is not (ProviderError + "server_error" or ProviderError + "temporarily_unavailable");

    /// <summary>What a provider may answer by the standards (RFC 6749, OpenID Connect Core). Any other is logged as "other".</summary>
    private static readonly HashSet<string> KnownErrors =
    [
        "access_denied", "invalid_client", "invalid_grant", "invalid_request", "invalid_scope", "unauthorized_client",
        "unsupported_grant_type", "unsupported_response_type", "server_error", "temporarily_unavailable", "login_required",
        "consent_required", "interaction_required", "account_selection_required",
    ];

    public static OidcFailure Of(Exception? exception, bool started)
    {
        if (!started)
        {
            return new(OidcCodes.Expired, "state_invalid");
        }

        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case OidcRefusedException refused:
                    return new(refused.Code, refused.Reason);
                case OpenIdConnectProtocolException when current.Data["error"] is string error:
                    return new(OidcCodes.Failed, ProviderError + (KnownErrors.Contains(error) ? error : "other"));
                case OpenIdConnectProtocolInvalidNonceException:
                    return new(OidcCodes.Failed, "nonce_invalid");
                case OpenIdConnectProtocolException:
                    return new(OidcCodes.Failed, "answer_invalid");
                case SecurityTokenInvalidAlgorithmException:
                    return new(OidcCodes.Failed, "signature_algorithm_not_allowed");
                case SecurityTokenSignatureKeyNotFoundException:
                    return new(OidcCodes.Failed, "signature_key_not_published");
                case SecurityTokenInvalidSignatureException:
                    return new(OidcCodes.Failed, "signature_invalid");
                case SecurityTokenInvalidIssuerException:
                    return new(OidcCodes.Failed, "issuer_invalid");
                case SecurityTokenInvalidAudienceException:
                    return new(OidcCodes.Failed, "audience_invalid");
                case SecurityTokenExpiredException or SecurityTokenNotYetValidException or SecurityTokenNoExpirationException or SecurityTokenInvalidLifetimeException:
                    return new(OidcCodes.Failed, "token_expired_or_clock_wrong");
                case SecurityTokenException:
                    return new(OidcCodes.Failed, "token_invalid");
                case HttpRequestException request:
                    // With the status a proxy answered for it, or else the kind of network error.
                    return new(OidcCodes.Unavailable, $"provider_unreachable {(request.StatusCode is { } status ? $"{(int)status}" : $"{request.HttpRequestError}")}");
                case OperationCanceledException or TimeoutException:
                    return new(OidcCodes.Unavailable, "provider_timeout");
            }
        }

        // The handler's own words for an answer without the cookie of the browser that started the flow.
        return exception?.Message == "Correlation failed."
            ? new(OidcCodes.Expired, BrowserUnknown)
            : new(OidcCodes.Failed, $"unexpected {exception?.GetType().Name}");
    }
}
