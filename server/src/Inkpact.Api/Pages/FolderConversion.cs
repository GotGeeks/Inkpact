using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Pages;

/// <summary>What the conversion of one workspace did, for its log line: counts only.</summary>
public sealed record FolderConversionCounts(int BecameFolder, int PutInFolder)
{
    public static readonly FolderConversionCounts None = new(0, 0);

    public static FolderConversionCounts operator +(FolderConversionCounts a, FolderConversionCounts b) =>
        new(a.BecameFolder + b.BecameFolder, a.PutInFolder + b.PutInFolder);
}

/// <summary>
/// Gives a workspace from before run 2.10c its folders: from then on only a folder holds pages. It runs at start-up, after the
/// migrations and before the first request, for every workspace that is not marked as converted
/// (<see cref="Workspace.OnlyFoldersHold"/>), so a restored older backup goes through it too. It is not a migration, because it needs
/// new sort keys, which <see cref="FractionalIndex"/> makes and SQL cannot.
/// <list type="bullet">
/// <item>An empty page that holds pages, is an imported notebook or has 📁 as its icon becomes a folder itself, under its own id: its
/// links, shares and favorites keep working.</item>
/// <item>A page with something of its own that holds pages, or that is an imported notebook, gets a new folder of its name in its
/// place, and goes into it as the first one. What it held is in the folder then, and so are its shares and share links, so that
/// everyone can open what they could. An import finds the folder as the notebook.</item>
/// <item>Every other page stays as it is.</item>
/// </list>
/// A page in the trash goes through the same, and its days in the trash go on counting. Only what is in the trash by itself does not
/// make the page it was in a folder, unless that page is empty: restoring it puts it at the top level then.
/// Nothing is deleted. Each workspace is one transaction with its mark, so one that breaks off is as it was, and is done at the next start.
/// </summary>
public sealed class FolderConversion(IDbContextFactory<InkpactDbContext> dbFactory, ILogger<FolderConversion> logger)
{
    /// <summary>What the folder button of the phone's menu gave a page before there were folders. A folder has a sign of its own.</summary>
    internal const string FolderIcon = "📁";

    /// <summary>
    /// The fixed update every client starts a page from (<c>web/src/editor/firstParagraph.ts</c>), which is part of the stored format. A
    /// client that only opens a page stores it. A Yjs document keeps a trace of all it ever held, also of what was deleted, so a page
    /// whose stored states are all these bytes never held anything.
    /// </summary>
    internal static readonly byte[] FirstParagraph =
        Convert.FromHexString("0102010007010764656661756C740309706172616772617068070001000600");

    /// <summary>A Yjs update with nothing in it.</summary>
    private static readonly byte[] NoUpdate = [0, 0];

    public async Task<FolderConversionCounts> RunAsync(CancellationToken cancellationToken = default)
    {
        List<Guid> workspaces;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            workspaces = await db.Workspaces.AsNoTracking()
                .Where(w => !w.OnlyFoldersHold).OrderBy(w => w.Id).Select(w => w.Id).ToListAsync(cancellationToken);
        }

        var total = FolderConversionCounts.None;
        foreach (var workspaceId in workspaces)
        {
            total += await ConvertAsync(workspaceId, cancellationToken);
        }

        if (workspaces.Count > 0)
        {
            logger.LogInformation(
                "Gave {Workspaces} workspace(s) folders: {BecameFolder} empty page(s) became a folder, {PutInFolder} page(s) went into a new one",
                workspaces.Count, total.BecameFolder, total.PutInFolder);
        }

        return total;
    }

    private async Task<FolderConversionCounts> ConvertAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await TreeService.LockWorkspaceAsync(db, workspaceId, cancellationToken)
            || await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.OnlyFoldersHold, cancellationToken))
        {
            // Deleted, or done by another process that started at the same moment.
            return FolderConversionCounts.None;
        }

        var pages = await db.Pages.AsNoTracking().Where(p => p.WorkspaceId == workspaceId)
            .Select(p => new Node(p.Id, p.ParentId, p.SortKey, p.Kind == PageKind.Folder, p.Icon == FolderIcon, p.DeletedAt != null))
            .ToListAsync(cancellationToken);
        var notebooks = (await db.ImportItems.AsNoTracking()
            .Where(i => i.WorkspaceId == workspaceId && i.Kind == "notebook").Select(i => i.InkpactId).ToListAsync(cancellationToken)).ToHashSet();
        var children = pages.Where(p => p.ParentId is not null).ToLookup(p => p.ParentId!.Value);

        var candidates = pages.Where(p => !p.IsFolder && (p.HasFolderIcon || notebooks.Contains(p.Id) || children.Contains(p.Id))).ToList();
        var empty = await EmptyAmongAsync(db, [.. candidates.Select(p => p.Id)], cancellationToken);

        var toFolder = candidates.Where(p => empty.Contains(p.Id)).Select(p => p.Id).ToArray();
        var toWrap = candidates.Where(p => !empty.Contains(p.Id) && (notebooks.Contains(p.Id) || children[p.Id].Any(c => !c.InTrash))).ToList();

        await BecomeFolderAsync(db, toFolder, notebooks, cancellationToken);
        await WrapAsync(db, workspaceId, pages, toWrap, notebooks, cancellationToken);

        await db.Workspaces.Where(w => w.Id == workspaceId)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.OnlyFoldersHold, true), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new FolderConversionCounts(toFolder.Length, toWrap.Count);
    }

    /// <summary>
    /// Which of these pages have nothing of their own, now or in their history. In doubt a page is not empty: all that costs is an empty
    /// page inside its folder. An imported note is never empty here, as the next import may give it text.
    /// </summary>
    private static async Task<HashSet<Guid>> EmptyAmongAsync(InkpactDbContext db, Guid[] pageIds, CancellationToken cancellationToken)
    {
        byte[][] nothing = [FirstParagraph, NoUpdate];
        return [.. await db.Pages.AsNoTracking()
            .Where(p => pageIds.Contains(p.Id)
                && !p.IsTodo && p.CompletedAt == null && p.DueAt == null
                && p.TagText == "" && p.FileText == "" && p.ContentText.Trim() == ""
                && !db.PageTags.Any(t => t.PageId == p.Id)
                && !db.Attachments.Any(a => a.PageId == p.Id)
                && !db.PageUpdates.Any(u => u.PageId == p.Id && !nothing.Contains(u.Data))
                && !db.PageSnapshots.Any(s => s.PageId == p.Id && !nothing.Contains(s.State))
                && !db.ArchivedPageUpdates.Any(u => u.PageId == p.Id && !nothing.Contains(u.Data))
                && !db.PageVersions.Any(v => v.PageId == p.Id && (v.FileText != "" || !nothing.Contains(v.State)))
                && !db.ImportItems.Any(i => i.InkpactId == p.Id && i.Kind != "notebook"))
            .Select(p => p.Id)
            .ToListAsync(cancellationToken)];
    }

    /// <summary>The version goes up, as for any change to the tree, so that a device that was away sees it. The time of change does not.</summary>
    private static async Task BecomeFolderAsync(InkpactDbContext db, Guid[] pageIds, HashSet<Guid> notebooks, CancellationToken cancellationToken)
    {
        await db.Pages.Where(p => pageIds.Contains(p.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Kind, PageKind.Folder).SetProperty(p => p.Version, p => p.Version + 1), cancellationToken);

        // The sign of a folder takes its place. A notebook got its icon from Joplin, and the next import compares it.
        var byHand = pageIds.Where(id => !notebooks.Contains(id)).ToArray();
        await db.Pages.Where(p => byHand.Contains(p.Id) && p.Icon == FolderIcon)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Icon, (string?)null), cancellationToken);
    }

    private static async Task WrapAsync(
        InkpactDbContext db, Guid workspaceId, List<Node> pages, List<Node> toWrap, HashSet<Guid> notebooks, CancellationToken cancellationToken)
    {
        if (toWrap.Count == 0)
        {
            return;
        }

        // Every key is worked out from the tree as it was. A new folder's lies between its page's and the next one's, so the order stays
        // and no key is ever there twice, in whatever order the rows are written.
        var liveSiblings = pages.Where(p => !p.InTrash).GroupBy(p => p.ParentId ?? Guid.Empty)
            .ToDictionary(g => g.Key, g => g.Select(p => p.SortKey).Order(StringComparer.Ordinal).ToList());
        var folderOf = toWrap.ToDictionary(p => p.Id, _ => Guid.CreateVersion7());
        var ids = folderOf.Keys.ToArray();
        var rows = await db.Pages.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.Icon, p.CreatedAt, p.UpdatedAt, p.DeletedAt, p.TrashCountsFrom, p.ExternalSourceType, p.ExternalId })
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        // An id of the other app is in a workspace once, so the notebooks' pages let go of theirs before their folders take them.
        var wrappedNotebooks = ids.Where(notebooks.Contains).ToArray();
        await db.Pages.Where(p => wrappedNotebooks.Contains(p.Id)).ExecuteUpdateAsync(
            set => set.SetProperty(p => p.ExternalSourceType, (string?)null).SetProperty(p => p.ExternalId, (string?)null), cancellationToken);

        foreach (var page in toWrap)
        {
            var row = rows[page.Id];
            var isNotebook = notebooks.Contains(page.Id);
            string key;
            if (page.InTrash)
            {
                key = page.SortKey;
            }
            else
            {
                var siblings = liveSiblings[page.ParentId ?? Guid.Empty];
                var next = siblings.BinarySearch(page.SortKey, StringComparer.Ordinal) + 1;
                key = FractionalIndex.KeyBetween(page.SortKey, next < siblings.Count ? siblings[next] : null);
            }

            db.Pages.Add(new Page
            {
                Id = folderOf[page.Id],
                WorkspaceId = workspaceId,
                ParentId = page.ParentId is { } parent ? folderOf.GetValueOrDefault(parent, parent) : null,
                Kind = PageKind.Folder,
                Title = row.Title,
                Icon = row.Icon == FolderIcon && !isNotebook ? null : row.Icon,
                SortKey = key,
                CreatedAt = row.CreatedAt,
                UpdatedAt = row.UpdatedAt,
                DeletedAt = row.DeletedAt,
                TrashCountsFrom = row.TrashCountsFrom,
                ExternalSourceType = isNotebook ? row.ExternalSourceType : null,
                ExternalId = isNotebook ? row.ExternalId : null,
            });
        }

        await db.SaveChangesAsync(cancellationToken);

        foreach (var page in toWrap)
        {
            var folder = folderOf[page.Id];
            await db.Pages.Where(p => p.ParentId == page.Id).ExecuteUpdateAsync(
                set => set.SetProperty(p => p.ParentId, folder).SetProperty(p => p.Version, p => p.Version + 1), cancellationToken);

            var first = liveSiblings.TryGetValue(page.Id, out var held) ? held[0] : null;
            var key = FractionalIndex.KeyBetween(null, first);
            // In the trash, it is the folder that is there now, with the page in it.
            await db.Pages.Where(p => p.Id == page.Id).ExecuteUpdateAsync(
                set => set.SetProperty(p => p.ParentId, folder)
                    .SetProperty(p => p.SortKey, key)
                    .SetProperty(p => p.Version, p => p.Version + 1)
                    .SetProperty(p => p.Icon, p => p.Icon == FolderIcon ? null : p.Icon)
                    .SetProperty(p => p.DeletedAt, (DateTimeOffset?)null)
                    .SetProperty(p => p.TrashCountsFrom, (DateTimeOffset?)null),
                cancellationToken);

            await db.PageShares.Where(s => s.PageId == page.Id).ExecuteUpdateAsync(set => set.SetProperty(s => s.PageId, folder), cancellationToken);
            await db.LinkShares.Where(l => l.PageId == page.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.PageId, folder), cancellationToken);
            if (notebooks.Contains(page.Id))
            {
                await db.ImportItems.Where(i => i.InkpactId == page.Id && i.Kind == "notebook")
                    .ExecuteUpdateAsync(set => set.SetProperty(i => i.InkpactId, folder), cancellationToken);
            }
        }
    }

    private sealed record Node(Guid Id, Guid? ParentId, string SortKey, bool IsFolder, bool HasFolderIcon, bool InTrash);
}
