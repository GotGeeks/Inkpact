using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Pages;

/// <summary>What a page is, as the API names it, and what a folder refuses (run 2.10c).</summary>
public static class PageKinds
{
    public const string Page = "page";

    public const string Folder = "folder";

    /// <summary>The code for text, a file, a tag or a to-do field on a folder: it only holds other pages.</summary>
    public const string IsFolder = "page_is_folder";

    /// <summary>The code for putting something in a page: only a folder holds others.</summary>
    public const string ParentNotFolder = "parent_not_folder";

    /// <summary>As answers have it: left out for a page, so that a tree without folders is no larger than before them.</summary>
    public static string? Of(PageKind kind) => kind == PageKind.Folder ? Folder : null;

    /// <summary>The kind a request names, a page when it names none; null for anything else.</summary>
    public static PageKind? Read(string? kind) => kind switch
    {
        null or Page => PageKind.Page,
        Folder => PageKind.Folder,
        _ => null,
    };

    /// <summary>Whether this is a folder. A page's kind never changes, so the answer holds without a lock. False when there is no such page.</summary>
    public static Task<bool> IsFolderAsync(InkpactDbContext db, Guid pageId, CancellationToken cancellationToken) =>
        db.Pages.AnyAsync(p => p.Id == pageId && p.Kind == PageKind.Folder, cancellationToken);
}
