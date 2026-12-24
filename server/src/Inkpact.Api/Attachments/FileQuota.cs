using System.Collections.Concurrent;
using Inkpact.Api.Pages;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Attachments;

/// <summary>How much one person may store, from the <c>Storage</c> configuration section.</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>The bytes of files that anyone may have in the workspaces they own; 0 is no limit. The administrator can give one person another (<c>users.quota_bytes</c>).</summary>
    public long QuotaPerPerson { get; set; }
}

/// <summary>The file does not fit in what the owner of the workspace may store.</summary>
public sealed class QuotaReachedException() : Exception("The owner of the workspace has no room for this file.");

/// <summary>A file by its content.</summary>
public readonly record struct FileContent(string Sha256, long Size);

/// <summary>
/// The limit on what someone's files take (run 2.9c). It counts as the administrator's storage page does: every file on a page of the
/// workspaces that a person owns, whoever added it, each content once, with the trash. It only ever refuses a new file, and one that
/// counts for the owner already is always welcome, as it takes no more room.
/// <para>
/// A file is let in under a lock on the owner's row, in the transaction that writes the page's row for it, so that several at once
/// do not all fit in the last bit of room. That lock comes before every other, as in the deletion of a workspace. An import is let in
/// as a whole before it makes anything: until it ends, everything it is going to add counts (<see cref="ReserveAsync"/>), in memory,
/// as only this process runs it.
/// </para>
/// </summary>
public sealed class FileQuota(StorageOptions options)
{
    private readonly ConcurrentDictionary<Guid, Reservation> _reservations = new();

    private sealed record Reservation(Guid WorkspaceId, IReadOnlyDictionary<string, long> Files);

    /// <summary>What someone may store: their own limit, or everyone's. Null: as much as they like.</summary>
    public long? LimitOf(long? own) => (own ?? options.QuotaPerPerson) is > 0 and var limit ? limit : null;

    /// <summary>The bytes of the files of a person's workspaces.</summary>
    public static Task<long> UsedAsync(InkpactDbContext db, Guid ownerId, CancellationToken cancellationToken) =>
        FilesOf(db, ownerId).SumAsync(f => f.Size, cancellationToken);

    /// <summary>Whether the owner of the workspace has a limit at all.</summary>
    public async Task<bool> IsLimitedAsync(InkpactDbContext db, Guid workspaceId, CancellationToken cancellationToken) =>
        (await OwnerAsync(db, workspaceId, cancellationToken))?.Limit is not null;

    /// <summary>
    /// Whether a file of this size could be let in, before its content is known. When it does not fit, it can still be one that
    /// counts already, so a file of the same size gives it the benefit of the doubt. The answer that counts is <see cref="AdmitAsync"/>.
    /// </summary>
    public async Task<bool> MayFitAsync(InkpactDbContext db, Guid workspaceId, long size, CancellationToken cancellationToken)
    {
        if (await OwnerAsync(db, workspaceId, cancellationToken) is not { Limit: { } limit } owner)
        {
            return true;
        }

        var reserved = await ReservedAsync(db, owner.Id, cancellationToken);
        return await CountedAsync(db, owner.Id, reserved, cancellationToken) + size <= limit
            || reserved.Values.Contains(size)
            || await FilesOf(db, owner.Id).AnyAsync(f => f.Size == size, cancellationToken);
    }

    /// <summary>As <see cref="AdmitAsync"/>, but without the lock: to refuse a file before it is kept in the store.</summary>
    public async Task<bool> FitsNowAsync(InkpactDbContext db, Guid workspaceId, FileContent file, CancellationToken cancellationToken) =>
        await OwnerAsync(db, workspaceId, cancellationToken) is not { Limit: { } limit } owner
        || (await RefusedAsync(db, owner.Id, limit, [file], cancellationToken)).Count == 0;

    /// <summary>
    /// Lets files into a workspace, in the caller's transaction, which goes on to write the rows for them and has taken no other lock.
    /// Answers the ones that do not fit, looked at in their order: each that fits leaves less for the next.
    /// </summary>
    public async Task<IReadOnlySet<string>> AdmitAsync(
        InkpactDbContext db, Guid workspaceId, IReadOnlyCollection<FileContent> files, CancellationToken cancellationToken) =>
        files.Count == 0 || await HoldOwnerAsync(db, workspaceId, cancellationToken) is not { Limit: { } limit } owner
            ? new HashSet<string>()
            : await RefusedAsync(db, owner.Id, limit, files, cancellationToken);

    /// <summary>
    /// Keeps room for everything an import is going to add, until <see cref="Release"/>. Answers how many bytes too few there are, and
    /// then keeps nothing; 0 when it all fits.
    /// </summary>
    public async Task<long> ReserveAsync(
        InkpactDbContext db, Guid importId, Guid workspaceId, IReadOnlyDictionary<string, long> files, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await HoldOwnerAsync(db, workspaceId, cancellationToken) is { Limit: { } limit } owner)
        {
            var reserved = await ReservedAsync(db, owner.Id, cancellationToken);
            var used = await CountedAsync(db, owner.Id, reserved, cancellationToken);
            var here = await HereAsync(db, owner.Id, files.Keys, cancellationToken);
            var more = files.Where(f => !here.Contains(f.Key) && !reserved.ContainsKey(f.Key)).Sum(f => f.Value);
            // An import that adds no file is welcome over the limit too.
            if (more > 0 && used + more > limit)
            {
                return used + more - limit;
            }
        }

        // Before the lock goes: the next one who takes it sees this.
        _reservations[importId] = new Reservation(workspaceId, files);
        await transaction.CommitAsync(cancellationToken);
        return 0;
    }

    /// <summary>The import has ended: what it added is on its pages, and counts there.</summary>
    public void Release(Guid importId) => _reservations.TryRemove(importId, out _);

    private async Task<IReadOnlySet<string>> RefusedAsync(
        InkpactDbContext db, Guid ownerId, long limit, IReadOnlyCollection<FileContent> files, CancellationToken cancellationToken)
    {
        var reserved = await ReservedAsync(db, ownerId, cancellationToken);
        var used = await CountedAsync(db, ownerId, reserved, cancellationToken);
        var counted = await HereAsync(db, ownerId, files.Select(f => f.Sha256), cancellationToken);
        counted.UnionWith(reserved.Keys);
        var refused = new HashSet<string>();
        foreach (var file in files.Where(f => !counted.Contains(f.Sha256)))
        {
            if (used + file.Size > limit)
            {
                refused.Add(file.Sha256);
            }
            else
            {
                used += file.Size;
                counted.Add(file.Sha256);
            }
        }

        return refused;
    }

    private static IQueryable<FileRow> FilesOf(InkpactDbContext db, Guid ownerId) =>
        db.Attachments.Where(a => db.Pages.Any(p => p.Id == a.PageId && p.Workspace!.OwnerId == ownerId))
            .Select(a => new FileRow { Sha256 = a.Sha256, Size = a.Size })
            .Distinct();

    private static async Task<HashSet<string>> HereAsync(InkpactDbContext db, Guid ownerId, IEnumerable<string> hashes, CancellationToken cancellationToken)
    {
        var asked = hashes.ToList();
        return asked.Count == 0
            ? []
            : await FilesOf(db, ownerId).Where(f => asked.Contains(f.Sha256)).Select(f => f.Sha256).ToHashSetAsync(cancellationToken);
    }

    /// <summary>What the imports that run in someone's workspaces are going to add or have added.</summary>
    private async Task<IReadOnlyDictionary<string, long>> ReservedAsync(InkpactDbContext db, Guid ownerId, CancellationToken cancellationToken)
    {
        var running = _reservations.Values.ToList();
        if (running.Count == 0)
        {
            return new Dictionary<string, long>();
        }

        var ids = running.Select(r => r.WorkspaceId).Distinct().ToList();
        var theirs = await db.Workspaces.Where(w => ids.Contains(w.Id) && w.OwnerId == ownerId).Select(w => w.Id).ToHashSetAsync(cancellationToken);
        return running.Where(r => theirs.Contains(r.WorkspaceId)).SelectMany(r => r.Files).DistinctBy(f => f.Key).ToDictionary(f => f.Key, f => f.Value);
    }

    /// <summary>
    /// What counts for the owner: everything that is reserved, and what they have besides that. An import writes what it has reserved
    /// without the lock, so a file of it can come at any moment; it counts the same before and after.
    /// </summary>
    private static async Task<long> CountedAsync(
        InkpactDbContext db, Guid ownerId, IReadOnlyDictionary<string, long> reserved, CancellationToken cancellationToken)
    {
        var hashes = reserved.Keys.ToList();
        return reserved.Values.Sum() + await FilesOf(db, ownerId).Where(f => !hashes.Contains(f.Sha256)).SumAsync(f => f.Size, cancellationToken);
    }

    private async Task<Owner?> OwnerAsync(InkpactDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        var owner = await db.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId)
            .Join(db.Users, w => w.OwnerId, u => u.Id, (w, u) => new { u.Id, u.QuotaBytes })
            .SingleOrDefaultAsync(cancellationToken);
        return owner is null ? null : new Owner(owner.Id, LimitOf(owner.QuotaBytes));
    }

    /// <summary>
    /// The owner, with their row locked until the transaction ends when they have a limit. The workspace cannot change hands under that
    /// lock; when it did just before it, the new owner is the one to lock.
    /// </summary>
    private async Task<Owner?> HoldOwnerAsync(InkpactDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        var owner = await OwnerAsync(db, workspaceId, cancellationToken);
        while (owner is { Limit: not null })
        {
            await WorkspaceDeletion.LockOwnerAsync(db, owner.Id, cancellationToken);
            var now = await OwnerAsync(db, workspaceId, cancellationToken);
            if (now?.Id == owner.Id)
            {
                return now;
            }

            owner = now;
        }

        return owner;
    }

    private sealed record Owner(Guid Id, long? Limit);

    // A class with setters, so that Entity Framework can go on asking about the distinct rows.
    private sealed class FileRow
    {
        public string Sha256 { get; set; } = "";

        public long Size { get; set; }
    }
}
