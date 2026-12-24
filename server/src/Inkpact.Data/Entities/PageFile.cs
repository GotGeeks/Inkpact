namespace Inkpact.Data.Entities;

/// <summary>
/// A file that the compacted content of a page names (run 2.9b). The file can have been added to another page: a copy from before
/// run 2.3 only has the id. No foreign key on the attachment, as content can name one that is gone. Written by the compactor, and
/// for snapshots from before by whoever needs to know (see <see cref="PageSnapshot.FilesRead"/>).
/// </summary>
public class PageFile
{
    public Guid PageId { get; set; }

    public Guid AttachmentId { get; set; }
}

/// <summary>A file that a version of a page names (run 2.9b): it stays for as long as the version can be restored.</summary>
public class PageVersionFile
{
    public Guid VersionId { get; set; }

    public Guid AttachmentId { get; set; }
}
