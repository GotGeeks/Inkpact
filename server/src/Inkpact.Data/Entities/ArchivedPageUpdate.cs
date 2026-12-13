namespace Inkpact.Data.Entities;

/// <summary>
/// An update a compaction has folded into the snapshot. Kept for 30 days as a safety net (phase 1A) and for the
/// full-history check, then purged. Or one it refused (<see cref="RefusedAt"/>).
/// </summary>
public class ArchivedPageUpdate
{
    /// <summary>The sequence number the update had while live; not generated here.</summary>
    public long Seq { get; set; }

    public Guid PageId { get; set; }

    public byte[] Data { get; set; } = [];

    public Guid? UserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ArchivedAt { get; set; }

    /// <summary>
    /// Set when the compaction found that the bytes are not a Yjs update and took the row out of the log (run 2.2b). Such a row
    /// is in no snapshot, so the full-history check and the history capture leave it out, and the purge keeps it until its page
    /// is deleted for good, for the administrator to look at (run 2.9).
    /// </summary>
    public DateTimeOffset? RefusedAt { get; set; }
}
