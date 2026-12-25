using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;

namespace Inkpact.Api.Auth.Oidc;

/// <summary>
/// What the client is told about a flow that ended, as <c>?oidc=</c> on one of our own pages. The client translates them;
/// nothing the provider wrote is ever passed on.
/// </summary>
public static class OidcCodes
{
    /// <summary>The account has the link now.</summary>
    public const string Linked = "linked";

    /// <summary>The provider cannot be reached, or its description is not one.</summary>
    public const string Unavailable = "oidc_unavailable";

    /// <summary>The person, or the provider's rules, said no.</summary>
    public const string Cancelled = "oidc_cancelled";

    /// <summary>It took too long, was finished already, or was started in another browser.</summary>
    public const string Expired = "oidc_expired";

    /// <summary>The provider's answer was refused. The log says why.</summary>
    public const string Failed = "oidc_failed";

    /// <summary>No account here belongs to this login.</summary>
    public const string NotLinked = "oidc_not_linked";

    /// <summary>The account that has this login is blocked by the administrator (run 2.9). As the answer to a password.</summary>
    public const string AccountBlocked = "account_blocked";

    /// <summary>Another account has this login.</summary>
    public const string InUse = "oidc_in_use";

    /// <summary>The account has another login of this provider.</summary>
    public const string AlreadyLinked = "oidc_already_linked";

    /// <summary>Whoever started linking is not signed in any more, or someone else is.</summary>
    public const string SessionChanged = "oidc_session_changed";

    /// <summary>The account was made from the invite, and is signed in. The page also gets the workspace to open.</summary>
    public const string Joined = "joined";

    /// <summary>The invite cannot be taken any more, by the same rules and under the same name as with a password.</summary>
    public const string InviteNotOpen = "invite_not_open";
}

public enum OidcFlowKind
{
    Login,
    Link,
    Invite,
}

/// <summary>
/// What someone new filled in on the invite's page before they went to the provider, checked already. The invite by the hash of its
/// token: the flow is in an address that the provider and proxies log, and the token itself is needed nowhere after it (run 2.10a).
/// </summary>
public sealed record OidcInvite(byte[] TokenHash, string DisplayName, string WorkspaceName);

/// <summary>
/// What a person went to the provider for. It travels in the flow's <c>state</c>, encrypted by the server, and comes back
/// with the provider's answer; the handler ties it to the browser that started it with a cookie.
/// </summary>
/// <param name="Kind">Signing in, linking the login to an account, or making an account from an invite.</param>
/// <param name="UserId">For linking: whose account.</param>
/// <param name="Redirect">For signing in: where to go afterwards. Only ever passed on to the client, whose router decides
/// (<c>safeRedirect</c>).</param>
/// <param name="Invite">For an invite: which one, and the names of the account.</param>
public sealed record OidcFlow(OidcFlowKind Kind, Guid? UserId = null, string? Redirect = null, OidcInvite? Invite = null)
{
    /// <summary>A longer one is left out: it goes to the provider and back in an address.</summary>
    public const int MaxRedirectLength = 1000;

    /// <summary>How long a person can take at the provider.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private const string IdItem = "inkpact:id";
    private const string StartedItem = "inkpact:started";
    private const string KindItem = "inkpact:kind";
    private const string UserItem = "inkpact:user";
    private const string RedirectItem = "inkpact:redirect";
    private const string InviteItem = "inkpact:invite-hash";
    private const string DisplayNameItem = "inkpact:name";
    private const string WorkspaceNameItem = "inkpact:workspace";

    public static OidcFlow Login(string? redirect) =>
        new(OidcFlowKind.Login, Redirect: redirect is { Length: > 0 and <= MaxRedirectLength } ? redirect : null);

    public static OidcFlow Link(Guid userId) => new(OidcFlowKind.Link, userId);

    public static OidcFlow FromInvite(OidcInvite invite) => new(OidcFlowKind.Invite, Invite: invite);

    /// <summary>What makes this flow one of its own, so that its answer is taken once; made when it starts.</summary>
    public string Id { get; private init; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset StartedAt { get; private init; }

    public AuthenticationProperties ToProperties(DateTimeOffset now)
    {
        // The handler would otherwise note the address of the request that started the flow. It is never used.
        var properties = new AuthenticationProperties { RedirectUri = "/" };
        properties.Items[IdItem] = Id;
        properties.Items[StartedItem] = now.UtcTicks.ToString(CultureInfo.InvariantCulture);
        properties.Items[KindItem] = Kind.ToString();
        if (UserId is { } userId)
        {
            properties.Items[UserItem] = userId.ToString();
        }

        if (Redirect is not null)
        {
            properties.Items[RedirectItem] = Redirect;
        }

        if (Invite is not null)
        {
            properties.Items[InviteItem] = Convert.ToHexStringLower(Invite.TokenHash);
            properties.Items[DisplayNameItem] = Invite.DisplayName;
            properties.Items[WorkspaceNameItem] = Invite.WorkspaceName;
        }

        return properties;
    }

    /// <summary>The flow an answer belongs to; null when the answer says nothing the server ever wrote.</summary>
    public static OidcFlow? From(AuthenticationProperties? properties)
    {
        if (properties is null || !properties.Items.TryGetValue(KindItem, out var kindText) || !Enum.TryParse<OidcFlowKind>(kindText, out var kind)
            || !properties.Items.TryGetValue(IdItem, out var id) || string.IsNullOrEmpty(id)
            || !properties.Items.TryGetValue(StartedItem, out var started) || !long.TryParse(started, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
        {
            return null;
        }

        properties.Items.TryGetValue(RedirectItem, out var redirect);
        return new OidcFlow(
            kind,
            properties.Items.TryGetValue(UserItem, out var user) && Guid.TryParse(user, out var userId) ? userId : null,
            redirect,
            properties.Items.TryGetValue(InviteItem, out var hash) && hash is not null
                && properties.Items.TryGetValue(DisplayNameItem, out var displayName) && displayName is not null
                && properties.Items.TryGetValue(WorkspaceNameItem, out var workspaceName) && workspaceName is not null
                ? new OidcInvite(Convert.FromHexString(hash), displayName, workspaceName)
                : null)
        {
            Id = id,
            StartedAt = new DateTimeOffset(ticks, TimeSpan.Zero),
        };
    }

    /// <summary>The page of ours that says how the flow ended: the one it was started from.</summary>
    public static string PageFor(OidcFlow? flow, string code) => flow switch
    {
        { Kind: OidcFlowKind.Link } => QueryHelpers.AddQueryString("/settings", "oidc", code),
        { Invite: not null } => QueryHelpers.AddQueryString(InvitePage, "oidc", code),
        _ => LoginPage(flow?.Redirect, code),
    };

    /// <summary>
    /// The page for an answer that did not prove it comes from the browser that started the flow. It holds nothing of the flow:
    /// the answer's address is in the logs of the provider and of proxies, and whoever opens it from there would otherwise be
    /// told what the server encrypted in it, such as that there is an invite.
    /// </summary>
    public static string PageForStranger(OidcFlow? flow, string code) =>
        flow?.Kind == OidcFlowKind.Link ? PageFor(flow, code) : LoginPage(redirect: null, code);

    /// <summary>The invite's page, which opens the workspace the person is in now.</summary>
    public static string JoinedPage(Guid workspaceId) =>
        QueryHelpers.AddQueryString(InvitePage, new Dictionary<string, string?> { ["oidc"] = OidcCodes.Joined, ["workspace"] = workspaceId.ToString() });

    /// <summary>Without the token: it waits in the tab that the person comes back to.</summary>
    private const string InvitePage = "/invite";

    /// <summary>
    /// The login page, which sends whoever is signed in on to <paramref name="redirect"/> by its own rule: always this path, with
    /// the rest as a value in its query, so no answer can lead to another site.
    /// </summary>
    public static string LoginPage(string? redirect, string? code = null)
    {
        var page = code is null ? "/login" : QueryHelpers.AddQueryString("/login", "oidc", code);
        return redirect is null ? page : QueryHelpers.AddQueryString(page, "redirect", redirect);
    }
}

/// <summary>
/// The flows whose answer was taken. The cookie that ties an answer to its browser is only gone when the browser does as it is
/// told, so the server remembers by itself that an answer was used: otherwise one flow, sent again and again, would ask the
/// provider and write to the audit log each time. In memory, as the app is one process, and for as long as a flow lasts.
/// </summary>
public sealed class OidcUsedFlows(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _used = new();

    /// <summary>True the first time for this flow and purpose, false for every other.</summary>
    public bool TryUse(OidcFlow flow, string purpose)
    {
        var now = time.GetUtcNow();
        foreach (var (key, until) in _used)
        {
            if (until <= now)
            {
                _used.TryRemove(key, out _);
            }
        }

        return _used.TryAdd($"{purpose} {flow.Id}", flow.StartedAt + OidcFlow.Lifetime);
    }
}
