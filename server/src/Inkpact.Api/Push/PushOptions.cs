namespace Inkpact.Api.Push;

/// <summary>
/// Web push (run 2.6): which push services the server may send to, and the VAPID subject it names itself by. Read and checked
/// at start-up, so a setting that is wrong stops the app with a line that says which one, instead of failing at the first
/// reminder.
/// </summary>
public sealed class PushOptions
{
    public const string SectionName = "Push";

    /// <summary>
    /// The push services of the browsers people use: Chrome, Edge and other Chromium browsers (Firebase), Firefox (Mozilla),
    /// Safari on every Apple device, and the old Edge (Windows). A subscription's endpoint must be on one of these, since the
    /// server makes requests to it.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultAllowedHosts =
    [
        "fcm.googleapis.com",
        "updates.push.services.mozilla.com",
        "web.push.apple.com",
        "*.notify.windows.com",
    ];

    /// <summary>
    /// What the server tells push services it is (RFC 8292's <c>sub</c>): a <c>mailto:</c> or <c>https:</c> address they can
    /// reach the server's administrator by. Null: the origin each subscription was made from.
    /// </summary>
    public string? Subject { get; init; }

    /// <summary>Host names a subscription's endpoint may have; <c>*.example.com</c> is any host below example.com.</summary>
    public IReadOnlyList<string> AllowedHosts { get; init; } = DefaultAllowedHosts;

    public static PushOptions From(IConfiguration config)
    {
        var section = config.GetSection(SectionName);

        var subject = section["Subject"]?.Trim();
        if (string.IsNullOrEmpty(subject))
        {
            subject = null;
        }
        else if (!IsSubject(subject))
        {
            throw new InvalidOperationException($"{SectionName}:Subject must be a mailto: or an https:// address.");
        }

        // A blank entry is no host (Unraid passes a template's empty field, as for Network:TrustedProxies); with none left,
        // the defaults stay. A list that is set replaces the defaults, so it can also leave a service out.
        var configured = (section.GetSection("AllowedHosts").Get<string?[]>() ?? [])
            .Where(host => !string.IsNullOrWhiteSpace(host))
            .Select(host => host!.Trim().ToLowerInvariant())
            .ToArray();
        foreach (var host in configured)
        {
            var name = host.StartsWith("*.", StringComparison.Ordinal) ? host[2..] : host;
            if (Uri.CheckHostName(name) != UriHostNameType.Dns || !name.Contains('.', StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{SectionName}:AllowedHosts holds an entry that is not a host name such as push.example.com or *.example.com.");
            }
        }

        return new PushOptions { Subject = subject, AllowedHosts = configured.Length > 0 ? configured : DefaultAllowedHosts };
    }

    private static bool IsSubject(string subject) =>
        (subject.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && subject.Length > "mailto:".Length)
        || (Uri.TryCreate(subject, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// Whether the server may send to this endpoint: HTTPS on the default port, no user name or password in it, and a host on
    /// the list. Checked when a subscription is stored and again before every request.
    /// </summary>
    public bool IsAllowed(Uri endpoint)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || !endpoint.IsDefaultPort || endpoint.UserInfo.Length > 0)
        {
            return false;
        }

        var host = endpoint.IdnHost;
        foreach (var allowed in AllowedHosts)
        {
            var matches = allowed.StartsWith("*.", StringComparison.Ordinal)
                ? host.Length > allowed.Length - 1 && host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase)
                : string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase);
            if (matches)
            {
                return true;
            }
        }

        return false;
    }
}
