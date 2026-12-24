namespace Inkpact.Data.Entities;

/// <summary>
/// A signed-in browser. The cookie only carries the session's key; the ticket (the signed-in principal) lives here,
/// so deleting the row signs that browser out at once.
/// </summary>
public class Session
{
    /// <summary>The SHA-256 of the key in the cookie (32 random bytes), base64url. The key itself is in the cookie only.</summary>
    public string Id { get; set; } = "";

    public Guid UserId { get; set; }

    public User? User { get; set; }

    /// <summary>The serialized authentication ticket.</summary>
    public byte[] Ticket { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public string? UserAgent { get; set; }
}
