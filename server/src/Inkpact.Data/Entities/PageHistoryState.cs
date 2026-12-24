namespace Inkpact.Data.Entities;

/// <summary>
/// How far a page's history has got: which of its stored content is in a version, and what stopped the last attempt, if
/// anything did. One row per page that was ever looked at; a page without one has nothing captured yet. Nothing on the
/// edit path writes it: what is still to capture is worked out from the stored updates and this cursor (run B.5b).
/// </summary>
public class PageHistoryState
{
    public Guid PageId { get; set; }

    /// <summary>
    /// The page's last stored sequence number (the snapshot's watermark or its newest live update) when its newest version
    /// was captured. Content stored later has a higher one.
    /// </summary>
    public long CapturedSeq { get; set; }

    /// <summary>
    /// How many updates the page had been given when its newest version was captured: those in its snapshot and those
    /// still live. The page has something to capture when it has more now. The sequence number alone would miss an update
    /// that committed late, with a number below one that was already captured.
    /// </summary>
    public long CapturedUpdates { get; set; }

    /// <summary>How many attempts in a row failed for the reason in <see cref="Failure"/>. Zero after a capture.</summary>
    public int FailedAttempts { get; set; }

    /// <summary>
    /// How many attempts in a row were put off for a reason that is not the page's own: the sidecar did not answer, or an
    /// error nobody foresaw. Counted apart, so that a sidecar that was down does not make a page's own failure wait longer.
    /// </summary>
    public int WaitingAttempts { get; set; }

    /// <summary>The page is left alone until then. Null when nothing failed.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }

    /// <summary>One of <see cref="PageHistoryFailures"/>, or null. Stays through an attempt that was only put off.</summary>
    public string? Failure { get; set; }

    /// <summary>When <see cref="Failure"/> was last met. A page that could not be read is tried again once it was written to after this.</summary>
    public DateTimeOffset? FailedAt { get; set; }

    /// <summary>
    /// Someone's edits can be in the next version without their name, so it cannot say that it names everyone: the page's
    /// newest version was removed (it expired, or made room under the cap) with no newer one to take over its authors, or a
    /// capture passed updates that changed nothing yet and wrote no version.
    /// </summary>
    public bool AuthorsMissing { get; set; }

    /// <summary>
    /// An account was deleted (run 2.9c) that had edits in no version, the last of them with this number. Up to here an update
    /// without a person can be theirs, and is not called a guest's.
    /// </summary>
    public long? DeletedAuthorSeq { get; set; }
}

public static class PageHistoryFailures
{
    /// <summary>The page's stored content cannot be read back as the document it is: no version is made of it.</summary>
    public const string Unreadable = "unreadable";

    /// <summary>The workspace's cap leaves no room, also after the oldest unprotected versions went.</summary>
    public const string Full = "full";
}

/// <summary>
/// A title a page was given, kept until the capture worker has made a version with it. Written in the rename's own
/// transaction, which costs one insert and no decoding, so two renames in a minute leave two versions (run B.5b).
/// </summary>
public class PageTitleChange
{
    public long Id { get; set; }

    public Guid PageId { get; set; }

    public string Title { get; set; } = "";

    /// <summary>The page's metadata version right after this rename: a capture takes the changes up to the version it observed.</summary>
    public int PageVersion { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    /// <summary>Who renamed it. Cleared when the user is deleted.</summary>
    public Guid? ChangedBy { get; set; }
}

/// <summary>
/// A restore that was made (run B.5b), kept by the id the client gave it: a request repeated after its answer was lost gets
/// that first answer back, also after the version it restored was pruned, and is never restored a second time over what was
/// written since. The version ids are not foreign keys: the versions can be pruned, the answer stays.
/// </summary>
public class PageRestore
{
    public Guid OperationId { get; set; }

    public Guid PageId { get; set; }

    /// <summary>The version that was restored.</summary>
    public Guid VersionId { get; set; }

    /// <summary>Who restored it. Cleared when the user is deleted, after which the id answers nobody.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The version that keeps the page as it was before.</summary>
    public Guid BeforeVersionId { get; set; }

    /// <summary>The version that is the page as the restore made it.</summary>
    public Guid RestoreVersionId { get; set; }

    /// <summary>The page's title and metadata version right after the restore, for the answer.</summary>
    public string Title { get; set; } = "";

    public int PageVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
