namespace Inkpact.Data.Entities;

/// <summary>
/// A new address someone wants for their account (run 2.10), until they open the link that was mailed to it. Only the hash of the
/// link's key is kept. It works once and for an hour, as with <see cref="PasswordReset"/>: ending it moves <see cref="ExpiresAt"/>.
/// The rows of the last day stay, as they are counted. Gone with the account.
/// </summary>
public class EmailChange
{
    /// <summary>SHA-256 of the 32 random bytes in the link.</summary>
    public byte[] TokenHash { get; set; } = [];

    public Guid UserId { get; set; }

    public User? User { get; set; }

    /// <summary>The address as it was typed.</summary>
    public string NewEmail { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}
