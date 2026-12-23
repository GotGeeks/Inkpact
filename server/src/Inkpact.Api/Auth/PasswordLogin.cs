using Inkpact.Api.Auth.Oidc;
using Inkpact.Data;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Inkpact.Api.Auth;

/// <summary>
/// Whether a password signs anyone in (run 2.8, decision 7). On unless <c>Auth:PasswordLogin</c> is <c>false</c>, and then the
/// identity provider is the only way in: its own rules, such as two-factor, count for every login. The way back is the setting
/// itself. A password is still asked again before linking, and first-run setup still makes one.
/// </summary>
public sealed record PasswordLogin(bool Enabled)
{
    public const string Key = "Auth:PasswordLogin";

    public static PasswordLogin From(IConfiguration config, OidcOptions oidc)
    {
        // Unraid passes a template's field even when it is left empty: a blank value is not set.
        var setting = config[Key]?.Trim();
        var enabled = true;
        if (!string.IsNullOrEmpty(setting) && !bool.TryParse(setting, out enabled))
        {
            // Not taken for either: whoever mistypes "false" would otherwise think that passwords are off.
            throw new InvalidOperationException($"{Key} must be true or false.");
        }

        if (!enabled && !oidc.Enabled)
        {
            throw new InvalidOperationException($"{Key} is false, but no identity provider is set, so nobody could sign in. Set {OidcOptions.SectionName}:Authority, ClientId and ClientSecret, or turn {Key} on.");
        }

        return new PasswordLogin(enabled);
    }

    internal static IResult Off() => ApiResults.Error(StatusCodes.Status403Forbidden, "password_login_off");
}

/// <summary>
/// Says at every start that the administrator cannot get in, while passwords are off and no login is linked to them, or only one
/// of a provider that is not the configured one any more (which another name for the application in Authentik already makes it).
/// Who the provider is, only it can say: that is asked in the background, so a provider that is down does not hold up the start,
/// and until it answers, as it often starts together with this app.
/// </summary>
public sealed class UnlinkedAdministratorAnnouncer(
    IServiceProvider services, PasswordLogin passwordLogin, IOptionsMonitor<OpenIdConnectOptions> handler, ILogger<UnlinkedAdministratorAnnouncer> logger)
    : BackgroundService
{
    private static readonly TimeSpan BetweenQuestions = TimeSpan.FromMinutes(1);

    private List<string?> _issuers = [];

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (passwordLogin.Enabled)
        {
            return;
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
            _issuers = await db.Users.Where(u => u.IsAdmin).Select(u => u.OidcIssuer).ToListAsync(cancellationToken);
        }

        if (_issuers.Contains(null))
        {
            Warn("is not linked to the identity provider");
        }
        else if (_issuers.Count > 0)
        {
            await base.StartAsync(cancellationToken);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? issuer;
        while ((issuer = await OidcEndpoints.IssuerAsync(handler.Get(OidcSetup.Scheme), stoppingToken)) is null)
        {
            await Task.Delay(BetweenQuestions, stoppingToken);
        }

        if (_issuers.Exists(linked => linked != issuer))
        {
            Warn("is linked to another identity provider than the one that is set (or to this one under an earlier name)");
        }
    }

    private void Warn(string why) => logger.LogWarning(
        "Password login is off, and the administrator's account {Why}, so the administrator cannot sign in. Set Auth__PasswordLogin to true, link the account under Settings, and turn it off again", why);
}
