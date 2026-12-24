using System.Text;

namespace Inkpact.Data.Entities;

public enum PageVersionKind
{
    Automatic,
    Rename,
    Restore,
    BeforeRestore,
}

/// <summary>A self-contained historical Yjs state and the page metadata needed to restore it.</summary>
public class PageVersion
{
    private byte[] _state = [];
    private byte[] _fingerprint = [];

    private PageVersion()
    {
    }

    public PageVersion(
        Guid pageId,
        byte[] state,
        string title,
        string fileText,
        DateTimeOffset createdAt,
        Guid? createdBy,
        PageVersionKind kind,
        DateTimeOffset? protectedUntil = null,
        byte[]? fingerprint = null,
        long contentSeq = 0)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(fileText);

        PageId = pageId;
        State = state;
        Title = title;
        FileText = fileText;
        CreatedAt = createdAt;
        CreatedBy = createdBy;
        Kind = kind;
        ProtectedUntil = protectedUntil;
        Fingerprint = fingerprint ?? [];
        ContentSeq = contentSeq;
        PayloadBytes = PayloadOf(state, fileText);
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid PageId { get; private set; }

    public byte[] State
    {
        get => _state.ToArray();
        private set => _state = value.ToArray();
    }

    public string Title { get; private set; } = "";

    public string FileText { get; private set; } = "";

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public PageVersionKind Kind { get; private set; }

    public DateTimeOffset? ProtectedUntil { get; private set; }

    /// <summary>Keeps the version at least until <paramref name="until"/>, whatever retention and the cap say. Never shortens it.</summary>
    public void ProtectUntil(DateTimeOffset until)
    {
        if (ProtectedUntil is not { } current || current < until)
        {
            ProtectedUntil = until;
        }
    }

    /// <summary>
    /// The Yjs fingerprint of the state (its state vector and delete set), to tell that a later capture would be the same
    /// document. Empty for a version made before run B.5b, of which there are none.
    /// </summary>
    public byte[] Fingerprint
    {
        get => _fingerprint.ToArray();
        private set => _fingerprint = value.ToArray();
    }

    /// <summary>The page's last stored sequence number when this state was observed.</summary>
    public long ContentSeq { get; private set; }

    /// <summary>
    /// True when <see cref="PageVersionAuthor"/> names everyone whose edits are in this version and not in the page's version
    /// before it. False when that cannot be known (an update that committed late, an archive purged meanwhile, a version from
    /// before run 2.7): there may be others.
    /// </summary>
    public bool AuthorsComplete { get; set; }

    /// <summary>
    /// What a version of this state and file text counts against the workspace cap, for a caller that must know it before
    /// the version exists (a restore checks the cap before its update is stored).
    /// </summary>
    public static long PayloadOf(byte[] state, string fileText) => checked(state.LongLength + Encoding.UTF8.GetByteCount(fileText));

    /// <summary>Whether <see cref="PageVersionFile"/> has the files this state names. A new version is read when someone needs to know (run 2.9b).</summary>
    public bool FilesRead { get; set; }

    /// <summary>Bytes counted against the workspace cap: the Yjs state and the file-note search text.</summary>
    public long PayloadBytes { get; private set; }
}

/// <summary>
/// Someone whose edits a version holds, compared with the page's version before it (run 2.7). When a version is removed, its
/// authors go to the next newer one that stays, whose difference from the version before then covers their edits too.
/// </summary>
public class PageVersionAuthor
{
    public long Id { get; set; }

    public Guid VersionId { get; set; }

    /// <summary>The person. Null for a guest, and for someone whose account was deleted since.</summary>
    public Guid? UserId { get; set; }

    /// <summary>One or more guests of a share link, whose names nobody knows.</summary>
    public bool IsGuest { get; set; }
}
