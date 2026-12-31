namespace Inkpact.Data.Entities;

/// <summary>What a node of the tree is (run 2.10c): a page with text, or a folder, which only holds others.</summary>
public enum PageKind
{
    Page,
    Folder,
}

/// <summary>
/// One node of the page tree. The title is metadata, not part of the Yjs document.
/// The tree lives here and is changed through the REST API, never through the CRDT.
/// </summary>
public class Page
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid WorkspaceId { get; set; }

    public Workspace? Workspace { get; set; }

    public Guid? ParentId { get; set; }

    public Page? Parent { get; set; }

    /// <summary>
    /// Set when the page is made and never changed after: what is refused on a folder (text, files, tags, to-do fields) can then
    /// be asked without a lock. The one exception is the conversion of a workspace from before folders, which runs before the
    /// server takes requests.
    /// </summary>
    public PageKind Kind { get; init; } = PageKind.Page;

    public string Title { get; set; } = "";

    /// <summary>One emoji, shown before the title; null for none (issue 54). Metadata, as the title.</summary>
    public string? Icon { get; set; }

    /// <summary>Fractional index key. Compared ordinally; siblings are never renumbered.</summary>
    public string SortKey { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>+1 on every change to the page's place, title or icon. Clients send the one they last saw, so conflicts show up.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Set when the page is in the trash; null for live pages.</summary>
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>
    /// For a page that was in the trash already when the trash began to empty itself (run 2.9b): the moment of that update, from
    /// which its days count instead of from <see cref="DeletedAt"/>. Only the migration sets it. It is never cleared: a page that is
    /// restored and trashed again has a later <see cref="DeletedAt"/>, and the later of the two counts.
    /// </summary>
    public DateTimeOffset? TrashCountsFrom { get; set; }

    public bool IsTodo { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public DateTimeOffset? DueAt { get; set; }

    /// <summary>Where an imported page came from, for example "joplin".</summary>
    public string? ExternalSourceType { get; set; }

    public string? ExternalId { get; set; }

    /// <summary>The plain text of the content, refreshed by every compaction and by the import. Feeds search (run 1.17).</summary>
    public string ContentText { get; set; } = "";

    /// <summary>The names of the page's tags, one space between them, kept by the code that changes a page's tags. Feeds search (run 1.17).</summary>
    public string TagText { get; set; } = "";

    /// <summary>The text of the note a page keeps as a file (an imported note too large to open as content), at most 200,000 characters. Written by the import, never by the compactor. Feeds search (run 1.17c).</summary>
    public string FileText { get; set; } = "";

    /// <summary>
    /// The version of the link extraction that last put the links of this page's content into <c>page_links</c>: 0 for a page
    /// nobody has indexed yet. The compactor sets it with the links, and a job at start-up indexes the pages below the current
    /// version, which is how the pages that exist from before the index get theirs (run B.1).
    /// </summary>
    public int LinksIndexed { get; set; }
}
