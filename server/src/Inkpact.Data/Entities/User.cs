namespace Inkpact.Data.Entities;

public class User
{
    private string _email = "";

    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The address as the user typed it. Setting it also sets <see cref="NormalizedEmail"/>.</summary>
    public string Email
    {
        get => _email;
        set
        {
            _email = value.Trim();
            NormalizedEmail = _email.ToLowerInvariant();
        }
    }

    /// <summary>Lower-case address with a unique index, so logins are case-insensitive.</summary>
    public string NormalizedEmail { get; private set; } = "";

    public string DisplayName { get; set; } = "";

    /// <summary>Argon2id hash. Null for accounts that only sign in through OIDC.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>
    /// The identity provider the person signs in through (run 2.8), and who they are there. The two together name one person: a
    /// subject alone says nothing, as another provider can use the same one. Both are set, or neither.
    /// </summary>
    public string? OidcIssuer { get; set; }

    /// <inheritdoc cref="OidcIssuer"/>
    public string? OidcSubject { get; set; }

    /// <summary>The account created at first-run setup.</summary>
    public bool IsAdmin { get; set; }

    /// <summary>
    /// Since when the administrator keeps this person out (run 2.9); null for everyone else. A blocked account cannot sign in, its
    /// sessions do not count, and neither do the share links and invites it made. Nothing it has is changed, so unblocking gives
    /// everything back. The administrator cannot be blocked.
    /// </summary>
    public DateTimeOffset? BlockedAt { get; set; }

    /// <summary>
    /// How many bytes of files the workspaces of this person may hold (run 2.9c), set by the administrator: 0 is no limit, and null is
    /// what holds for everyone.
    /// </summary>
    public long? QuotaBytes { get; set; }

    /// <summary>
    /// Since when this person wants their reminders by mail too (run 2.10); null: they do not. A moment and not a yes, so that nothing
    /// that came due before it is sent.
    /// </summary>
    public DateTimeOffset? ReminderMailSince { get; set; }

    /// <summary>The language for mails, as the browser had it when reminders by mail were turned on; null: not known.</summary>
    public string? Locale { get; set; }

    /// <summary>The time zone of that browser, by its IANA name: for the time in a reminder.</summary>
    public string? TimeZone { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
