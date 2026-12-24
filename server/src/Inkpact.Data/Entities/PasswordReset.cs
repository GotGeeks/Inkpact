namespace Inkpact.Data.Entities;

/// <summary>
/// A link for a new password that was mailed to someone (run 2.10). Only the hash of its key is kept. It works once and for an hour:
/// ending it, by using it or another one or by changing the password in any other way, moves <see cref="ExpiresAt"/> to that moment.
/// The rows of the last day stay for <see cref="CountedAt"/>: a mailbox gets only so many. Gone with the account.
/// </summary>
public class PasswordReset
{
    /// <summary>SHA-256 of the 32 random bytes in the link.</summary>
    public byte[] TokenHash { get; set; } = [];

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>
    /// When the mail server took the mail, for one that was asked for on the login page: those are limited. Null for one the
    /// administrator had sent, and for one that did not go out.
    /// </summary>
    public DateTimeOffset? CountedAt { get; set; }
}
