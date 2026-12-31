using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Attachments;

/// <summary>What the client gets back for an attachment; <c>Inline</c> says whether the editor can show it as an image.</summary>
public sealed record AttachmentDto(Guid Id, string FileName, string ContentType, long Size, bool Inline)
{
    public static AttachmentDto From(Attachment attachment) =>
        new(attachment.Id, attachment.FileName, attachment.ContentType, attachment.Size, AttachmentFiles.IsInline(attachment.ContentType));
}

/// <summary>Adds files to pages and finds them again. The upload endpoint and the Joplin import use it.</summary>
public sealed class AttachmentService(
    InkpactDbContext db,
    IAttachmentStore store,
    StoredFiles files,
    AttachmentOptions options,
    FileQuota quota,
    IPermissionService permissions,
    TimeProvider time,
    ILogger<AttachmentService> logger)
{
    /// <summary>
    /// Stores the content and adds it to the page under the given name. Null when the file is empty. Throws
    /// <see cref="FileTooLargeException"/> when it is over the limit, and <see cref="QuotaReachedException"/> when the owner of the
    /// workspace has no room for it (run 2.9c). <paramref name="announced"/>: the size that was said beforehand, to refuse a file
    /// before it is sent. The caller has checked the role on the page.
    /// </summary>
    public async Task<AttachmentDto?> AddAsync(
        Guid pageId, Guid? userId, string? fileName, Stream content, long? announced = null, CancellationToken cancellationToken = default)
    {
        // A page that is gone has no workspace: then the row that refers to it is refused below, as it always was.
        var workspaceId = await WorkspaceOfAsync(pageId, cancellationToken);
        if (announced is { } size && !await quota.MayFitAsync(db, workspaceId, size, cancellationToken))
        {
            throw new QuotaReachedException();
        }

        var attachment = await StoreAsync(pageId, userId, fileName, content, cancellationToken, async file =>
        {
            if (!await quota.FitsNowAsync(db, workspaceId, new FileContent(file.Sha256, file.Size), cancellationToken))
            {
                throw new QuotaReachedException();
            }
        });
        if (attachment is null)
        {
            return null;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if ((await quota.AdmitAsync(db, workspaceId, [new FileContent(attachment.Sha256, attachment.Size)], cancellationToken)).Count > 0)
        {
            throw new QuotaReachedException();
        }

        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AttachmentDto.From(attachment);
    }

    /// <summary>Whether this is a folder (run 2.10c), which has no files.</summary>
    public Task<bool> IsFolderAsync(Guid pageId, CancellationToken cancellationToken) => PageKinds.IsFolderAsync(db, pageId, cancellationToken);

    /// <summary>Whether a file of this size could be added to the page (<see cref="FileQuota.MayFitAsync"/>).</summary>
    public async Task<bool> MayFitAsync(Guid pageId, long size, CancellationToken cancellationToken) =>
        await quota.MayFitAsync(db, await WorkspaceOfAsync(pageId, cancellationToken), size, cancellationToken);

    private Task<Guid> WorkspaceOfAsync(Guid pageId, CancellationToken cancellationToken) =>
        db.Pages.Where(p => p.Id == pageId).Select(p => p.WorkspaceId).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Stores the content and returns the row that adds it to the page, not yet added to the database: for a caller that
    /// writes the row in a transaction of its own (the import, which stores the files before it takes the workspace's
    /// lock). Null when the file is empty; throws <see cref="FileTooLargeException"/> when it is over the limit.
    /// </summary>
    public async Task<Attachment?> StoreAsync(
        Guid pageId, Guid? userId, string? fileName, Stream content, CancellationToken cancellationToken = default, Func<StoredFile, Task>? refuse = null)
    {
        var stored = await files.AddAsync(content, options.MaxFileSize, cancellationToken, refuse);
        if (stored.Size == 0)
        {
            return null;
        }

        var name = AttachmentFiles.CleanFileName(fileName);
        return new Attachment
        {
            PageId = pageId,
            FileName = name,
            ContentType = AttachmentFiles.DetectType(stored.Head, name),
            Size = stored.Size,
            Sha256 = stored.Sha256,
            CreatedAt = time.GetUtcNow(),
            CreatedBy = userId,
        };
    }

    /// <summary>How many ids one adopt request may hold.</summary>
    public const int MaxAdoptIds = 200;

    /// <summary>
    /// Gives the page a row of its own for each attachment id that came with something pasted or dropped into it (run 2.3),
    /// and answers which id to use instead of each. An id that is on this page answers itself; one the person may read on
    /// another page gets a new row here, with the same stored file, once: asking again finds
    /// it. An id that is unknown, or on a page the person may not read, is left out, so the answer does not say which. One that the
    /// owner of the workspace has no room for (run 2.9c: it does not count for them yet) is left out too, and named.
    /// The caller has checked the editor role on <paramref name="pageId"/>.
    /// </summary>
    public async Task<(IReadOnlyDictionary<Guid, Guid> Ids, IReadOnlyList<Guid> NoRoom)> AdoptAsync(
        Guid pageId, Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        // Two requests for the same id at once meet the unique index: once more, and the second finds the first's row.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await TryAdoptAsync(pageId, userId, ids, cancellationToken);
            }
            catch (Exception exception) when (attempt == 1 && AuthEndpoints.IsSerializationOrUniqueViolation(exception))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<(IReadOnlyDictionary<Guid, Guid> Ids, IReadOnlyList<Guid> NoRoom)> TryAdoptAsync(
        Guid pageId, Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Distinct().ToList();
        var found = await db.Attachments.AsNoTracking().Where(a => wanted.Contains(a.Id)).ToListAsync(cancellationToken);
        var copies = await db.Attachments.AsNoTracking()
            .Where(a => a.PageId == pageId && a.AdoptedFromId != null && wanted.Contains(a.AdoptedFromId.Value))
            .ToDictionaryAsync(a => a.AdoptedFromId!.Value, a => a.Id, cancellationToken);

        var answer = new Dictionary<Guid, Guid>();
        var readable = new Dictionary<Guid, bool>();
        var added = new List<Attachment>();
        var now = time.GetUtcNow();
        // In the order they were asked for: that is what goes first when not everything fits.
        foreach (var source in found.OrderBy(a => wanted.IndexOf(a.Id)))
        {
            if (source.PageId == pageId)
            {
                answer[source.Id] = source.Id;
            }
            else if (copies.TryGetValue(source.Id, out var copy))
            {
                // Its copy is on this page already, which the caller may read: nothing is given away by naming it.
                answer[source.Id] = copy;
            }
            else
            {
                // The role is read once, without the locks that a write resting on a role takes (`LockPageRoleAsync`). What is
                // lost to a share removed in the same moment is a copy of a file that person could have downloaded a moment
                // before; the locks would make every paste of a file wait for the share and membership rows. Accepted.
                if (!readable.TryGetValue(source.PageId, out var mayRead))
                {
                    mayRead = await permissions.GetPageRoleAsync(userId, source.PageId, cancellationToken) >= WorkspaceRole.Viewer;
                    readable[source.PageId] = mayRead;
                }

                if (!mayRead)
                {
                    continue;
                }

                // The external id stays behind: it names the file on the page the import put it on, and is unique per page.
                var made = new Attachment
                {
                    PageId = pageId,
                    FileName = source.FileName,
                    ContentType = source.ContentType,
                    Size = source.Size,
                    Sha256 = source.Sha256,
                    CreatedAt = now,
                    CreatedBy = userId,
                    AdoptedFromId = source.Id,
                };
                added.Add(made);
                answer[source.Id] = made.Id;
            }
        }

        var noRoom = new List<Guid>();
        if (added.Count > 0)
        {
            var workspaceId = await db.Pages.Where(p => p.Id == pageId).Select(p => p.WorkspaceId).SingleOrDefaultAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var refused = await quota.AdmitAsync(db, workspaceId, [.. added.Select(a => new FileContent(a.Sha256, a.Size))], cancellationToken);
            foreach (var file in added.Where(a => refused.Contains(a.Sha256)))
            {
                noRoom.Add(file.AdoptedFromId!.Value);
                answer.Remove(file.AdoptedFromId.Value);
            }

            added.RemoveAll(a => refused.Contains(a.Sha256));
            db.Attachments.AddRange(added);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Page {PageId} adopted {Count} attachments from other pages; {NoRoom} did not fit", pageId, added.Count, noRoom.Count);
        }

        await UseAgainAsync(answer, cancellationToken);

        return (answer, noRoom);
    }

    /// <summary>
    /// A file that the page has and did not use for a while is used again: it gets its full time back (run 2.9b), as the content that
    /// names it comes later than this. One that went at this very moment is left out of the answer.
    /// </summary>
    private async Task UseAgainAsync(Dictionary<Guid, Guid> answer, CancellationToken cancellationToken)
    {
        var ids = answer.Values.ToList();
        await db.Attachments.Where(a => ids.Contains(a.Id) && a.UnusedSince != null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.UnusedSince, (DateTimeOffset?)null), cancellationToken);
        var there = await db.Attachments.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToHashSetAsync(cancellationToken);
        foreach (var (asked, _) in answer.Where(a => !there.Contains(a.Value)).ToList())
        {
            answer.Remove(asked);
        }
    }

    /// <summary>The attachment and its content, or null when either is missing. The caller has checked the role.</summary>
    public async Task<(Attachment Attachment, Stream Content)?> OpenAsync(Guid attachmentId, CancellationToken cancellationToken = default)
    {
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId, cancellationToken);
        if (attachment is null)
        {
            return null;
        }

        var content = await store.OpenReadAsync(attachment.Sha256, cancellationToken);
        if (content is null)
        {
            // The row is there but the file is not: a volume that was lost or restored without it.
            logger.LogError("The file of attachment {AttachmentId} ({Sha256}) is missing from the store", attachment.Id, attachment.Sha256);
            return null;
        }

        return (attachment, content);
    }
}
