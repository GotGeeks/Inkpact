namespace Inkpact.Data.Entities;

/// <summary>
/// A file in the attachment store (run 2.9b). Not what says that a page has it, which is an <see cref="Attachment"/> with the same
/// hash; this is how long none has had it, and what an upload and the removal of the file lock.
/// </summary>
public class StoredFileRecord
{
    /// <summary>The SHA-256 of the content, as lower-case hex: the name of the file in the store.</summary>
    public string Sha256 { get; set; } = "";

    public long Size { get; set; }

    /// <summary>When it was last added. The page that wants it gets its row a moment later.</summary>
    public DateTimeOffset AddedAt { get; set; }

    /// <summary>When the daily look first found that no page has it; null while one has, or before that look.</summary>
    public DateTimeOffset? UnusedSince { get; set; }
}
