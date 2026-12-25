using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Inkpact.Api.Auth.Oidc;

/// <summary>
/// Signing in through the identity provider (run 2.8): the authorization code flow with PKCE, by Microsoft's own handler. The
/// handler checks the provider's answer; <see cref="OidcSignIn"/> decides who that is here. What the handler does not do, as
/// its defaults are for another kind of app: it keeps no token, makes no session of its own, writes no log line, and has no
/// address besides the callback.
/// </summary>
public static class OidcSetup
{
    public const string Scheme = "oidc";

    /// <summary>
    /// Under <c>/api</c>: the service worker answers the app's own addresses from its cache, and never one of these.
    /// </summary>
    public const string CallbackPath = "/api/auth/oidc/callback";

    internal static readonly TimeSpan BackchannelTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The standard's limit for a subject, and more than enough for an issuer.</summary>
    internal const int MaxSubjectLength = 255;
    internal const int MaxIssuerLength = 512;

    /// <summary>Signatures with a key the provider publishes. Never HS256, whose key is the client secret.</summary>
    private static readonly string[] Algorithms =
    [
        SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384, SecurityAlgorithms.RsaSsaPssSha512,
        SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384, SecurityAlgorithms.EcdsaSha512,
    ];

    private const string SubjectClaim = "sub";
    private const string IssuerClaim = "inkpact:issuer";

    public static AuthenticationBuilder AddInkpactOidc(this AuthenticationBuilder builder, OidcOptions oidc, CookieSecurePolicy securePolicy)
    {
        builder.Services.AddSingleton(oidc);
        builder.Services.AddScoped<OidcSignIn>();
        builder.Services.AddSingleton<OidcUsedFlows>();
        if (!oidc.Enabled)
        {
            return builder;
        }

        // What AddOpenIdConnect does, with a handler that has no logger.
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
        return builder.AddRemoteScheme<OpenIdConnectOptions, QuietOpenIdConnectHandler>(Scheme, displayName: null, options => Configure(options, oidc, securePolicy));
    }

    private static void Configure(OpenIdConnectOptions options, OidcOptions oidc, CookieSecurePolicy securePolicy)
    {
        options.Authority = oidc.Authority!.AbsoluteUri;
        options.RequireHttpsMetadata = oidc.Authority.Scheme == Uri.UriSchemeHttps;
        options.ClientId = oidc.ClientId;
        options.ClientSecret = oidc.ClientSecret;

        // The answer comes as a GET. As a form, the default, it would need SameSite=None cookies, which need HTTPS, and the API
        // takes no POST that is not JSON.
        options.ResponseType = OpenIdConnectResponseType.Code;
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;
        options.CallbackPath = CallbackPath;
        foreach (var (cookie, name) in new[] { (options.CorrelationCookie, "inkpact-oidc."), (options.NonceCookie, "inkpact-oidc-nonce.") })
        {
            cookie.Name = name;
            cookie.SameSite = SameSiteMode.Lax;
            cookie.SecurePolicy = securePolicy;
        }

        // Off: by default these are addresses where a GET from any site signs the person out.
        options.RemoteSignOutPath = default;
        options.SignedOutCallbackPath = default;

        // Who it is, and nothing about them: an account's address is the one it was invited with.
        options.Scope.Clear();
        options.Scope.Add(OpenIdConnectScope.OpenId);
        options.GetClaimsFromUserInfoEndpoint = false;
        options.MapInboundClaims = false;
        options.SaveTokens = false;
        options.DisableTelemetry = true;

        options.TokenHandler = new SignedTokenHandler { MapInboundClaims = false };
        options.TokenValidationParameters.ValidAlgorithms = Algorithms;

        options.RemoteAuthenticationTimeout = OidcFlow.Lifetime;
        options.BackchannelTimeout = BackchannelTimeout;
        options.BackchannelHttpHandler = new ProviderHandler
        {
            InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(15) },
        };

        options.Events = new OpenIdConnectEvents
        {
            OnMessageReceived = RefuseWhenOld,
            OnAuthorizationCodeReceived = TakeOnce,
            OnTokenValidated = KeepIssuerAndSubject,
            OnTicketReceived = Complete,
            OnAccessDenied = Cancelled,
            OnRemoteFailure = Failed,
        };
    }

    /// <summary>The cookie's own fifteen minutes are the browser's to keep; these are ours.</summary>
    private static Task RefuseWhenOld(MessageReceivedContext context)
    {
        if (OidcFlow.From(context.Options.StateDataFormat.Unprotect(context.ProtocolMessage.State) ?? context.Properties) is { } flow
            && context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow() >= flow.StartedAt + OidcFlow.Lifetime)
        {
            throw new OidcRefusedException("state_too_old", OidcCodes.Expired);
        }

        return Task.CompletedTask;
    }

    /// <summary>After the browser is known, and before the provider is asked for the tokens.</summary>
    private static Task TakeOnce(AuthorizationCodeReceivedContext context) =>
        OidcFlow.From(context.Properties) is { } flow && Take(context.HttpContext, flow)
            ? Task.CompletedTask
            : throw new OidcRefusedException("answer_used", OidcCodes.Expired);

    /// <summary>Whether this request is the one that uses the flow's answer.</summary>
    private static bool Take(HttpContext http, OidcFlow flow)
    {
        if (http.Items.ContainsKey(typeof(OidcUsedFlows)))
        {
            return true;
        }

        if (!http.RequestServices.GetRequiredService<OidcUsedFlows>().TryUse(flow, "answer"))
        {
            return false;
        }

        http.Items[typeof(OidcUsedFlows)] = true;
        return true;
    }

    /// <summary>Of everything the token says, only who it is about goes on. The nonce is checked after this, so nothing is decided here.</summary>
    private static Task KeepIssuerAndSubject(TokenValidatedContext context)
    {
        var (issuer, subject) = (context.SecurityToken.Issuer, context.SecurityToken.Subject);
        if (issuer is not { Length: > 0 and <= MaxIssuerLength } || subject is not { Length: > 0 and <= MaxSubjectLength })
        {
            // Thrown, so that the failure keeps the flow it belongs to; a failed result would lose it.
            throw new OidcRefusedException("subject_missing");
        }

        context.Principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(IssuerClaim, issuer), new Claim(SubjectClaim, subject)], Scheme));
        return Task.CompletedTask;
    }

    private static async Task Complete(TicketReceivedContext context)
    {
        var http = context.HttpContext;
        var flow = OidcFlow.From(context.Properties);
        string page;
        try
        {
            page = await http.RequestServices.GetRequiredService<OidcSignIn>().CompleteAsync(
                http, flow, context.Principal!.FindFirstValue(IssuerClaim)!, context.Principal!.FindFirstValue(SubjectClaim)!, http.RequestAborted);
        }
        catch (Exception exception) when (!http.RequestAborted.IsCancellationRequested)
        {
            // The browser is on its way between two sites: it gets a page that says so, not an error as JSON.
            Logger(http).LogError(exception, "Signing in through the identity provider failed on this server");
            page = OidcFlow.PageFor(flow, OidcCodes.Failed);
        }

        context.Response.Redirect(page);
        context.HandleResponse();
    }

    private static Task Cancelled(AccessDeniedContext context)
    {
        var flow = OidcFlow.From(context.Properties);
        var first = flow is not null && Take(context.HttpContext, flow);
        if (first)
        {
            Logger(context.HttpContext).LogInformation("Signing in through the identity provider was cancelled or not allowed there");
        }

        context.Response.Redirect(first ? OidcFlow.PageFor(flow, OidcCodes.Cancelled) : OidcFlow.PageForStranger(flow, OidcCodes.Expired));
        context.HandleResponse();
        return Task.CompletedTask;
    }

    private static async Task Failed(RemoteFailureContext context)
    {
        var http = context.HttpContext;
        var flow = OidcFlow.From(context.Properties);
        var failure = OidcFailure.Of(context.Failure, started: flow is not null);
        // An error that the provider sent back instead of a code is taken once too.
        if (failure.Code != OidcCodes.Expired && !Take(http, flow!))
        {
            failure = new OidcFailure(OidcCodes.Expired, "answer_used");
        }

        if (failure.Code == OidcCodes.Expired)
        {
            // Anyone can send these, as often as they like. The one that can mean a wrong setup (a proxy that hides HTTPS from the
            // app, so that the cookie is not there) is logged, once for each flow.
            var log = failure.Reason == OidcFailure.BrowserUnknown && http.RequestServices.GetRequiredService<OidcUsedFlows>().TryUse(flow!, "logged");
            Logger(http).Log(log ? LogLevel.Information : LogLevel.Debug, "An answer from the identity provider was refused: {Reason}", failure.Reason);
        }
        else
        {
            Logger(http).LogWarning("Signing in through the identity provider failed: {Reason}", failure.Reason);
        }

        // Only for a flow that this browser started, and once for each, so that nobody fills the audit log with made-up answers.
        if (failure.Code == OidcCodes.Failed)
        {
            await http.RequestServices.GetRequiredService<IAuditLog>().WriteAsync(http, AuditEventTypes.LoginOidcRefused, cancellationToken: http.RequestAborted);
        }

        // Only the request that used the flow's answer has proven that its browser started the flow.
        context.Response.Redirect(http.Items.ContainsKey(typeof(OidcUsedFlows))
            ? OidcFlow.PageFor(flow, failure.Code)
            : OidcFlow.PageForStranger(flow, failure.Code));
        context.HandleResponse();
    }

    internal static ILogger Logger(HttpContext http) => http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Inkpact.Api.Auth.Oidc");

    /// <summary>
    /// The handler writes the provider's own error text to the log, and whole tokens at the levels below. Without a logger it
    /// writes nothing, whatever level is configured; <see cref="Failed"/> says what may be said.
    /// </summary>
    private sealed class QuietOpenIdConnectHandler(IOptionsMonitor<OpenIdConnectOptions> options, HtmlEncoder htmlEncoder, UrlEncoder encoder)
        : OpenIdConnectHandler(options, NullLoggerFactory.Instance, htmlEncoder, encoder);

    /// <summary>
    /// The handler takes an unsigned token in the code flow, since it comes straight from the provider over HTTPS, as the
    /// standard allows. Here a token always needs its signature.
    /// </summary>
    private sealed class SignedTokenHandler : JsonWebTokenHandler
    {
        public override Task<TokenValidationResult> ValidateTokenAsync(string token, TokenValidationParameters validationParameters)
        {
            validationParameters.RequireSignedTokens = true;
            return base.ValidateTokenAsync(token, validationParameters);
        }
    }

    /// <summary>
    /// Every request to the provider. It names its own addresses: none of them may take the client secret over plain HTTP. And when
    /// it is off, a proxy in front of it answers in its place: that is a provider that cannot be reached, not an answer to read.
    /// </summary>
    private sealed class ProviderHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not { } address || !OidcOptions.IsAllowed(address))
            {
                throw new OidcRefusedException("address_not_https");
            }

            var response = await base.SendAsync(request, cancellationToken);
            // The library asks for the description and the keys once more after a 503. It gets an exception here instead, so
            // that is done here.
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable && request.Method == HttpMethod.Get)
            {
                response.Dispose();
                response = await base.SendAsync(request, cancellationToken);
            }

            // Traefik knows no route to a container that was stopped, and answers 404.
            if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
            {
                return response;
            }

            response.Dispose();
            throw new HttpRequestException(message: null, inner: null, response.StatusCode);
        }
    }
}

/// <summary>A refusal of our own, with the reason for the log.</summary>
internal sealed class OidcRefusedException(string reason, string code = OidcCodes.Failed) : Exception(reason)
{
    public string Code => code;

    public string Reason => Message;
}
