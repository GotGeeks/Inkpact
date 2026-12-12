namespace Inkpact.Data.Entities;

/// <summary>
/// A page shared with one person (run 2.2): a role on the page and everything below it. It counts while the person who
/// made it is still a member of the page's workspace with at least that role (the SQL function <c>page_role</c>), so a
/// member who is removed or made a viewer switches off what they shared, without anything being deleted.
/// </summary>
public class PageShare
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PageId { get; set; }

    public Page? Page { get; set; }

    /// <summary>The person the page is shared with.</summary>
    public Guid UserId { get; set; }

    public User? User { get; set; }

    /// <summary>Editor or viewer; never owner.</summary>
    public WorkspaceRole Role { get; set; }

    public Guid CreatedById { get; set; }

    public User? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
