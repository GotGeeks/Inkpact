namespace Inkpact.Data.Entities;

/// <summary>
/// A share link (run 2.4): whoever holds the link's token has a role on one page and everything below it, with no account. It
/// never gives more than its creator has: the SQL function <c>link_role</c> gives the role only while the creator is still a
/// member of the page's workspace with at least that role, the link is not revoked or expired, and the page is not in the
/// trash. A link never changes; to give another role, expiry or password, it is revoked and another one made.
/// </summary>
public class LinkShare
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PageId { get; set; }

    public Page? Page { get; set; }

    /// <summary>Editor or viewer; never owner.</summary>
    public WorkspaceRole Role { get; set; }

    /// <summary>SHA-256 of the token's 32 bytes. Unique. The token is only ever in the link.</summary>
    public byte[] TokenHash { get; set; } = [];

    /// <summary>The Argon2id hash of the link's password; null when it has none.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>When the link stops working; null: never.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    public Guid CreatedById { get; set; }

    public User? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>
/// Someone who opened a share link and, where it asks for one, gave its password: a key in a cookie that only the link's own
/// addresses read. Only the key's SHA-256 is kept, as for a person's session. Gone with its link; revoking the link deletes
/// them.
/// </summary>
public class LinkSession
{
    /// <summary>SHA-256 of the cookie's key (32 random bytes).</summary>
    public byte[] KeyHash { get; set; } = [];

    public Guid LinkId { get; set; }

    public LinkShare? Link { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>30 days after the last use, never past the link's own expiry.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }
}
