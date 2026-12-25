using Inkpact.Api.Account;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Inkpact.Api.Auth.Oidc;

public sealed record OidcStartRequest(string? Redirect);

/// <summary>The provider's address to go to. The client goes there itself: a fetch may not follow a redirect to another site.</summary>
public sealed record OidcStart(string Url);

public sealed record OidcPassword(string? CurrentPassword);

/// <summary>
/// The ways into the person's own account. <paramref name="Linked"/> is whether the provider's button signs them in: a link with
/// a provider that is not the configured one any more does not count, and linking again replaces it.
/// </summary>
public sealed record SignInMethods(bool HasPassword, bool Linked);

/// <summary>
/// The endpoints around signing in through the provider (run 2.8). Each flow starts with a POST, so it needs our CSRF token
/// and no other site can start one; the provider's answer comes to <see cref="OidcSetup.CallbackPath"/>, which the
/// authentication handler takes before any endpoint. Without a provider configured they answer 404.
/// </summary>
public static class OidcEndpoints
{
    private static readonly TimeSpan IssuerPatience = TimeSpan.FromSeconds(2);

    public static IEndpointRouteBuilder MapOidcEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/oidc/start", StartLogin).AllowAnonymous().RequireRateLimiting(ThrottleOptions.RateLimitPolicy);

        var account = app.MapGroup("/api/account").RequireAuthorization(Policies.SignedIn);
        account.MapGet("/sign-in", GetSignInMethods);
        account.MapPost("/oidc/link", StartLink).RequireRateLimiting(ThrottleOptions.RateLimitPolicy);
        account.MapPost("/oidc/unlink", Unlink).RequireRateLimiting(ThrottleOptions.RateLimitPolicy);
        return app;
    }

    private static Task<IResult> StartLogin(OidcStartRequest request, HttpContext http, OidcOptions oidc) =>
        oidc.Enabled ? StartAsync(http, OidcFlow.Login(request.Redirect)) : Task.FromResult(ApiResults.NotFound());

    private static async Task<IResult> GetSignInMethods(
        HttpContext http, OidcOptions oidc, InkpactDbContext db, IOptionsMonitor<OpenIdConnectOptions> handler, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var methods = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { HasPassword = u.PasswordHash != null, u.OidcIssuer })
            .SingleOrDefaultAsync(cancellationToken);
        if (methods is null)
        {
            return AccountEndpoints.NotSignedIn();
        }

        var linked = oidc.Enabled && methods.OidcIssuer is not null
            && (await IssuerAsync(handler.Get(OidcSetup.Scheme), cancellationToken) ?? methods.OidcIssuer) == methods.OidcIssuer;
        return Results.Ok(new SignInMethods(methods.HasPassword, linked));
    }

    /// <summary>
    /// What the provider calls itself, from its description, which the handler keeps. Null when it cannot be asked now: the
    /// settings do not wait long for it.
    /// </summary>
    internal static async Task<string?> IssuerAsync(OpenIdConnectOptions options, CancellationToken cancellationToken)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(IssuerPatience);
        try
        {
            return (await options.ConfigurationManager!.GetConfigurationAsync(patience.Token)).Issuer;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Asks for the current password first, as someone with a stolen session could otherwise add a way in that outlives it. The
    /// provider is asked to let the person sign in again: on a shared computer it may still know whoever used it last.
    /// </summary>
    private static async Task<IResult> StartLink(
        OidcPassword request, HttpContext http, OidcOptions oidc, InkpactDbContext db, IPasswordHasher hasher,
        LoginThrottling throttle, IAuditLog audit, CancellationToken cancellationToken)
    {
        if (!oidc.Enabled)
        {
            return ApiResults.NotFound();
        }

        var userId = http.UserId();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return AccountEndpoints.NotSignedIn();
        }

        return await AccountEndpoints.RefuseWithoutPasswordAsync(http, user, request.CurrentPassword, throttle, hasher, audit, AuditEventTypes.OidcLinkFailed, cancellationToken)
            ?? await StartAsync(http, OidcFlow.Link(userId), prompt: OpenIdConnectPrompt.Login);
    }

    private static async Task<IResult> Unlink(
        OidcPassword request, HttpContext http, OidcOptions oidc, PasswordLogin passwordLogin, InkpactDbContext db, IPasswordHasher hasher,
        LoginThrottling throttle, IAuditLog audit, CancellationToken cancellationToken)
    {
        if (!oidc.Enabled)
        {
            return ApiResults.NotFound();
        }

        var userId = http.UserId();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return AccountEndpoints.NotSignedIn();
        }

        if (user.PasswordHash is null || !passwordLogin.Enabled)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "oidc_only_way_in");
        }

        if (await AccountEndpoints.RefuseWithoutPasswordAsync(http, user, request.CurrentPassword, throttle, hasher, audit, AuditEventTypes.OidcLinkFailed, cancellationToken) is { } refused)
        {
            return refused;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var unlinked = await db.Users
            .Where(u => u.Id == userId && u.OidcSubject != null && u.PasswordHash != null)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.OidcIssuer, (string?)null).SetProperty(u => u.OidcSubject, (string?)null), cancellationToken);
        if (unlinked > 0)
        {
            await audit.WriteAsync(http, AuditEventTypes.OidcUnlinked, userId, cancellationToken: cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    /// <summary>
    /// Lets the handler prepare the flow (its cookies and the address) and answers the address instead of redirecting. A
    /// provider that cannot be reached, or whose description is not one, is <c>503 oidc_unavailable</c>. One that refuses the
    /// request (some take it from the server first, with the client secret) is <c>503 oidc_failed</c>: trying again later does
    /// not help then, and that text sends people to the log.
    /// </summary>
    internal static async Task<IResult> StartAsync(HttpContext http, OidcFlow flow, string? prompt = null)
    {
        var properties = flow.ToProperties(http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());
        if (prompt is not null)
        {
            properties.SetParameter(OpenIdConnectParameterNames.Prompt, prompt);
        }

        var response = http.Response;
        try
        {
            await http.ChallengeAsync(OidcSetup.Scheme, properties);
        }
        catch (Exception exception) when (!http.RequestAborted.IsCancellationRequested)
        {
            var failure = OidcFailure.Of(exception, started: true);
            OidcSetup.Logger(http).LogWarning("The identity provider cannot be used: {Reason}", failure.Reason);
            return NotStarted(response, failure.IsRefusalOfProvider ? OidcCodes.Failed : OidcCodes.Unavailable);
        }

        var address = response.Headers.Location.ToString();
        response.Headers.Remove("Location");
        response.StatusCode = StatusCodes.Status200OK;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !OidcOptions.IsAllowed(uri))
        {
            OidcSetup.Logger(http).LogWarning("The identity provider cannot be used: {Reason}", "address_not_https");
            return NotStarted(response, OidcCodes.Unavailable);
        }

        return Results.Ok(new OidcStart(address));
    }

    private static IResult NotStarted(HttpResponse response, string code)
    {
        // The cookies of a flow that never started.
        response.Headers.Remove("Set-Cookie");
        return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, code);
    }
}
