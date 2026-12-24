using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Backup;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Admin;

/// <summary>What a workspace holds. <c>Files</c>: the bytes of its files, each content once. <c>Versions</c>: the bytes of its history.</summary>
public sealed record WorkspaceUse(WorkspaceRef Workspace, int Pages, long Files, long Versions);

/// <summary>
/// What the workspaces that someone owns hold together. A file that is in two of them counts once here, so <c>Files</c> can be
/// less than what their workspaces add up to; and one that two people have counts for both, so the people can add up to more than
/// the server's total. <c>Limit</c>: how large <c>Files</c> may get (run 2.9c); null when there is no limit.
/// </summary>
public sealed record PersonUse(PersonRef Person, int Pages, long Files, long Versions, long? Limit, IReadOnlyList<WorkspaceUse> Workspaces);

/// <summary>
/// The stored files that no page has any more (run 2.9b), not counted in the rest. The first goes on <c>From</c> and the last on
/// <c>Until</c>, or up to a day later; both null when there are none, or when the server keeps them for good.
/// <c>KeptForDump</c>: files whose time is over stay as long as the dump of this moment does, which may still name them.
/// </summary>
public sealed record UnusedFiles(int Count, long Bytes, DateTimeOffset? From, DateTimeOffset? Until, DateTimeOffset? KeptForDump);

/// <summary>
/// What is stored, in bytes. <c>Files</c>: every file that is on a page, each content once. <c>Dumps</c>: null when the folder
/// cannot be read. <c>Disk</c>: null when the system does not say.
/// </summary>
public sealed record StorageUse(long Database, long Files, long? Dumps, DiskRoom? Disk, UnusedFiles Unused, IReadOnlyList<PersonUse> People);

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
        HttpContext http, InkpactDbContext db, IPermissionService permissions, ServerFolders folders, DumpFolder dumps, AttachmentOptions attachments,
        FileQuota quota, TimeProvider time, CancellationToken cancellationToken)
    {
        var database = await db.Database.SqlQuery<long>($"""SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync(cancellationToken);
        var total = await db.Attachments.Select(a => new { a.Sha256, a.Size }).Distinct().SumAsync(f => f.Size, cancellationToken);

        var people = await db.Users.AsNoTracking().Select(u => new { Person = new PersonRef(u.Id, u.DisplayName), u.QuotaBytes }).ToListAsync(cancellationToken);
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
        var uses = people.Select(one =>
            {
                var person = one.Person;
                // A workspace made after the names were read is left for the next look.
                var theirs = owned[person.Id]
                    .Where(id => names.Workspace(id) is not null)
                    .Select(id => new WorkspaceUse(
                        names.Workspace(id)!, pages.GetValueOrDefault(id), filesOfWorkspace.GetValueOrDefault(id), versions.GetValueOrDefault(id)))
                    .OrderByDescending(w => w.Files + w.Versions).ThenByDescending(w => w.Pages).ThenBy(w => w.Workspace.Id)
                    .ToList();
                return new PersonUse(
                    person, theirs.Sum(w => w.Pages), filesOfOwner.GetValueOrDefault(person.Id), theirs.Sum(w => w.Versions),
                    quota.LimitOf(one.QuotaBytes), theirs);
            })
            .OrderByDescending(p => p.Files + p.Versions).ThenBy(p => p.Person.DisplayName).ThenBy(p => p.Person.Id)
            .ToList();
        return Results.Ok(new StorageUse(database, total, folders.DumpBytes(), folders.Disk(), await UnusedAsync(db, dumps, attachments, time, cancellationToken), uses));
    }

    /// <summary>As it is now, not as of the last daily look: whoever empties the trash sees at once that there is something to come back.</summary>
    private static async Task<UnusedFiles> UnusedAsync(
        InkpactDbContext db, DumpFolder dumps, AttachmentOptions attachments, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var unused = await db.StoredFiles.Where(f => !db.Attachments.Any(a => a.Sha256 == f.Sha256))
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Bytes = g.Sum(f => f.Size), First = g.Min(f => f.UnusedSince ?? now), Last = g.Max(f => f.UnusedSince ?? now) })
            .SingleOrDefaultAsync(cancellationToken);
        if (unused is null || attachments.KeepUnusedDays == 0)
        {
            return new UnusedFiles(unused?.Count ?? 0, unused?.Bytes ?? 0, null, null, null);
        }

        var dump = StoredFiles.OldestThatNeedsFiles(dumps.TryList() ?? [], now);
        var due = now.AddDays(-attachments.KeepUnusedDays);
        var kept = dump is not null
            && StoredFiles.NeedsSince(dump, now) is var since
            && await db.StoredFiles.AnyAsync(
                f => f.UnusedSince <= due && f.UnusedSince > since && !db.Attachments.Any(a => a.Sha256 == f.Sha256), cancellationToken);
        return new UnusedFiles(
            unused.Count, unused.Bytes, unused.First.AddDays(attachments.KeepUnusedDays), unused.Last.AddDays(attachments.KeepUnusedDays),
            kept ? dump!.At : null);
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
