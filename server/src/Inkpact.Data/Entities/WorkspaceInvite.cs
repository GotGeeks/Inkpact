namespace Inkpact.Data.Entities;

/// <summary>
/// An invite into a workspace (run 2.1): a link for one address and one role, which works once, for seven days. The link's
/// token is never stored: only its SHA-256, as a session's handle is kept apart from its key.
/// </summary>
public class WorkspaceInvite
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid WorkspaceId { get; set; }

    public Workspace? Workspace { get; set; }

    /// <summary>The invited address, normalised (trimmed, lower case).</summary>
    public string Email { get; set; } = "";

    /// <summary>Editor or viewer; never owner.</summary>
    public WorkspaceRole Role { get; set; }

    /// <summary>SHA-256 of the token's 32 bytes. Unique.</summary>
    public byte[] TokenHash { get; set; } = [];

    public Guid CreatedById { get; set; }

    public User? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Who took it, once it was taken. Cleared when that account is deleted; <see cref="AcceptedAt"/> stays.</summary>
    public Guid? AcceptedById { get; set; }

    public DateTimeOffset? AcceptedAt { get; set; }

    /// <summary>Set when the owner revoked it, or a newer invite for the same address replaced it.</summary>
    public DateTimeOffset? RevokedAt { get; set; }
}
