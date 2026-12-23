using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Admin;

/// <summary>What a workspace holds. <c>Files</c>: the bytes of its files, each content once. <c>Versions</c>: the bytes of its history.</summary>
public sealed record WorkspaceUse(WorkspaceRef Workspace, int Pages, long Files, long Versions);

/// <summary>
/// What the workspaces that someone owns hold together. A file that is in two of them counts once here, so <c>Files</c> can be
/// less than what their workspaces add up to; and one that two people have counts for both, so the people can add up to more than
/// the server's total.
/// </summary>
public sealed record PersonUse(PersonRef Person, int Pages, long Files, long Versions, IReadOnlyList<WorkspaceUse> Workspaces);

/// <summary>
/// What is stored, in bytes. <c>Files</c>: every file that is on a page, each content once. <c>Dumps</c>: null when the folder
/// cannot be read. <c>Disk</c>: null when the system does not say.
/// </summary>
public sealed record StorageUse(long Database, long Files, long? Dumps, DiskRoom? Disk, IReadOnlyList<PersonUse> People);

/// <summary>Changes that compaction refused (run 2.2b), of one page and one person. No person: a guest, or an account that is gone.</summary>
public sealed record RefusedChanges(
    PageRef Page, WorkspaceRef Workspace, PersonRef? Person, int Count, long Bytes, DateTimeOffset FirstAt, DateTimeOffset LastAt);

/// <param name="More">There are more lines than the newest <see cref="StorageEndpoints.MaxRefusedLines"/>.</param>
public sealed record RefusedList(IReadOnlyList<RefusedChanges> Refused, bool More);

/// <summary>What takes the room on this server, and whose it is, for the administrator (run 2.9). Numbers, and only the names they can see anyway.</summary>
public static class StorageEndpoints
{
    internal const int MaxRefusedLines = 200;

    public static IEndpointRouteBuilder MapStorageEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/admin/storage", Storage).RequireAuthorization(Policies.Admin);
        app.MapGet("/api/admin/refused", Refused).RequireAuthorization(Policies.Admin);
        return app;
    }

    /// <summary>
    /// What is in a workspace counts for its owner, whoever added it. Pages in the trash count too: they and their files are
    /// still there.
    /// </summary>
    private static async Task<IResult> Storage(
        HttpContext http, InkpactDbContext db, IPermissionService permissions, ServerFolders folders, CancellationToken cancellationToken)
    {
        var database = await db.Database.SqlQuery<long>($"""SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync(cancellationToken);
        var total = await db.Attachments.Select(a => new { a.Sha256, a.Size }).Distinct().SumAsync(f => f.Size, cancellationToken);

        var people = await db.Users.AsNoTracking().Select(u => new PersonRef(u.Id, u.DisplayName)).ToListAsync(cancellationToken);
        var workspaces = await db.Workspaces.AsNoTracking().Select(w => new { w.Id, w.OwnerId }).ToListAsync(cancellationToken);
        var pages = await db.Pages.GroupBy(p => p.WorkspaceId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var versions = await db.PageVersions.Join(db.Pages, v => v.PageId, p => p.Id, (v, p) => new { p.WorkspaceId, v.PayloadBytes })
            .GroupBy(v => v.WorkspaceId).Select(g => new { g.Key, Bytes = g.Sum(v => v.PayloadBytes) })
            .ToDictionaryAsync(g => g.Key, g => g.Bytes, cancellationToken);
        var placed = db.Attachments.Join(db.Pages, a => a.PageId, p => p.Id, (a, p) => new { a.Sha256, a.Size, p.WorkspaceId, p.Workspace!.OwnerId });
        var filesOfWorkspace = await placed.Select(f => new { f.WorkspaceId, f.Sha256, f.Size }).Distinct()
            .GroupBy(f => f.WorkspaceId).Select(g => new { g.Key, Bytes = g.Sum(f => f.Size) })
            .ToDictionaryAsync(g => g.Key, g => g.Bytes, cancellationToken);
        var filesOfOwner = await placed.Select(f => new { f.OwnerId, f.Sha256, f.Size }).Distinct()
            .GroupBy(f => f.OwnerId).Select(g => new { g.Key, Bytes = g.Sum(f => f.Size) })
            .ToDictionaryAsync(g => g.Key, g => g.Bytes, cancellationToken);
        var names = await SeenNames.LoadAsync(db, permissions, http.UserId(), workspaces.Select(w => w.Id), [], cancellationToken);

        var owned = workspaces.ToLookup(w => w.OwnerId, w => w.Id);
        var uses = people.Select(person =>
            {
                // A workspace made after the names were read is left for the next look.
                var theirs = owned[person.Id]
                    .Where(id => names.Workspace(id) is not null)
                    .Select(id => new WorkspaceUse(
                        names.Workspace(id)!, pages.GetValueOrDefault(id), filesOfWorkspace.GetValueOrDefault(id), versions.GetValueOrDefault(id)))
                    .OrderByDescending(w => w.Files + w.Versions).ThenByDescending(w => w.Pages).ThenBy(w => w.Workspace.Id)
                    .ToList();
                return new PersonUse(
                    person, theirs.Sum(w => w.Pages), filesOfOwner.GetValueOrDefault(person.Id), theirs.Sum(w => w.Versions), theirs);
            })
            .OrderByDescending(p => p.Files + p.Versions).ThenBy(p => p.Person.DisplayName).ThenBy(p => p.Person.Id)
            .ToList();
        return Results.Ok(new StorageUse(database, total, folders.DumpBytes(), folders.Disk(), uses));
    }

    /// <summary>A line for each page and person, the one with the newest first: one person can make very many.</summary>
    private static async Task<IResult> Refused(
        HttpContext http, InkpactDbContext db, IPermissionService permissions, CancellationToken cancellationToken)
    {
        var lines = await db.ArchivedPageUpdates.AsNoTracking()
            .Where(a => a.RefusedAt != null)
            .GroupBy(a => new { a.PageId, a.UserId })
            .Select(g => new
            {
                g.Key.PageId,
                g.Key.UserId,
                Count = g.Count(),
                Bytes = g.Sum(a => (long)a.Data.Length),
                First = g.Min(a => a.RefusedAt),
                Last = g.Max(a => a.RefusedAt),
            })
            .OrderByDescending(l => l.Last).ThenBy(l => l.PageId).ThenBy(l => l.UserId)
            .Take(MaxRefusedLines + 1)
            .ToListAsync(cancellationToken);
        var shown = lines.Take(MaxRefusedLines).ToList();

        var senders = shown.Select(l => l.UserId).OfType<Guid>().Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => senders.Contains(u.Id))
            .Select(u => new PersonRef(u.Id, u.DisplayName))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var names = await SeenNames.LoadAsync(db, permissions, http.UserId(), [], shown.Select(l => l.PageId), cancellationToken);
        return Results.Ok(new RefusedList(
            [.. shown
                .Where(l => names.Page(l.PageId) is not null)
                .Select(l => new RefusedChanges(
                    names.Page(l.PageId)!, names.WorkspaceOf(l.PageId)!, l.UserId is { } id ? people.GetValueOrDefault(id) : null,
                    l.Count, l.Bytes, l.First!.Value, l.Last!.Value))],
            lines.Count > shown.Count));
    }
}
