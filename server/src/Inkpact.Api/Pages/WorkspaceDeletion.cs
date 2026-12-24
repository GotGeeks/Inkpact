using Inkpact.Api.Compaction;
using Inkpact.Api.Export;
using Inkpact.Api.History;
using Inkpact.Api.Import;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Pages;

/// <summary>
/// Deletes a workspace for good (run 2.9c), with all of its pages, live and in the trash, and everything that belongs to them, its
/// members, invites, tags and imports. Nothing brings it back.
/// <para>
/// It is one transaction, and the order of its locks is what keeps it from waiting for someone who waits for it: the owner's
/// account (<see cref="LockOwnerAsync"/>), the tree, the history, the pages, the invites, the members, and only then the workspace
/// itself in a way that keeps others from referring to it. Whoever writes something of a page, an invite or a member holds that row
/// and then refers to the workspace, in a line of the security log for one.
/// </para>
/// </summary>
public sealed class WorkspaceDeletion(
    IDbContextFactory<InkpactDbContext> dbFactory, SyncHub hub, CompactionFailures failures, ImportQueue imports, ExportSlots exports,
    ILogger<WorkspaceDeletion> logger)
{
    /// <summary>
    /// Deletes the workspace when this person owns it and typed its name. The reason why not is the answer, and then nothing has
    /// changed. What <paramref name="audit"/> makes is stored with it.
    /// </summary>
    public async Task<TreeError?> DeleteAsync(
        Guid workspaceId, Guid ownerId, string? name, Func<AuditEvent> audit, CancellationToken cancellationToken)
    {
        TreeResult<List<Guid>> result;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                result = await DeleteOnceAsync(workspaceId, ownerId, name, audit, cancellationToken);
                break;
            }
            catch (Exception ex) when (attempt < PageDeletion.MaxAttempts && PageDeletion.IsDeadlock(ex))
            {
                logger.LogInformation("Deleting workspace {WorkspaceId} met another job on its pages; trying again", workspaceId);
            }
        }

        if (result.Error is { } error)
        {
            return error;
        }

        var pages = result.Value!;
        logger.LogInformation("Deleted workspace {WorkspaceId} for good, with {Count} pages", workspaceId, pages.Count);
        await AnnounceAsync(pages);
        return null;
    }

    private async Task<TreeResult<List<Guid>>> DeleteOnceAsync(
        Guid workspaceId, Guid ownerId, string? name, Func<AuditEvent> audit, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(PageDeletion.StatementTimeout);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockOwnerAsync(db, ownerId, cancellationToken);
        if (!await TreeService.LockWorkspaceAsync(db, workspaceId, cancellationToken))
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        // All of it under the locks: it may have been renamed or handed over since the person asked.
        var workspace = await db.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => new { w.Name, w.OwnerId }).SingleAsync(cancellationToken);
        if (workspace.OwnerId != ownerId)
        {
            return new TreeError(StatusCodes.Status403Forbidden, "forbidden");
        }

        if (name?.Trim() != workspace.Name)
        {
            return new TreeError(StatusCodes.Status400BadRequest, "workspace_name_wrong", "name");
        }

        if (await IsLastOwnedAsync(db, ownerId, cancellationToken))
        {
            return new TreeError(StatusCodes.Status409Conflict, "last_workspace");
        }

        // The question offers the export first. Only their own holds it back: another member could go on with one after the other.
        if (exports.IsExporting(ownerId, workspaceId))
        {
            return new TreeError(StatusCodes.Status409Conflict, ExportEndpoints.InProgress);
        }

        // Asked here as well, so that the usual case is an answer before anything large is done.
        if (await IsImportingAsync(db, workspaceId, cancellationToken) || await RemoveAsync(db, workspaceId, cancellationToken) is not { } pages)
        {
            return new TreeError(StatusCodes.Status409Conflict, "import_in_progress");
        }

        db.AuditEvents.Add(audit());
        await db.SaveChangesAsync(cancellationToken);
        // Not cancelled from here: whoever has one of these pages open has to hear it.
        await transaction.CommitAsync(CancellationToken.None);
        return pages;
    }

    /// <summary>
    /// Removes the workspace and everything in it. The caller holds the tree's lock. Answers the pages that went, or null when an
    /// import is at work in it: the caller then gives up the transaction. An import holds an uploaded file and the workspace's id in
    /// memory, and would break off halfway.
    /// </summary>
    private async Task<List<Guid>?> RemoveAsync(InkpactDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        await WorkspaceHistoryLock.TakeAsync(db, workspaceId, cancellationToken);
        var pages = await DeletePagesAsync(db, [workspaceId], cancellationToken);
        await LockForGoodAsync(db, [workspaceId], cancellationToken);

        // From here no import can start: its row refers to the workspace.
        if (await IsImportingAsync(db, workspaceId, cancellationToken))
        {
            return null;
        }

        await db.Workspaces.Where(w => w.Id == workspaceId).ExecuteDeleteAsync(cancellationToken);
        return pages;
    }

    /// <summary>
    /// Deletes all pages of these workspaces and locks their invites and members, in the caller's transaction, which holds the
    /// trees' and the histories' locks. No new page can come: that takes the tree's lock. The files of these pages need no other page
    /// to go to (as in <see cref="PageDeletion"/>): none in these workspaces stays, and a page of another one has rows of its own.
    /// </summary>
    internal static async Task<List<Guid>> DeletePagesAsync(InkpactDbContext db, List<Guid> workspaceIds, CancellationToken cancellationToken)
    {
        var pages = await db.Pages.AsNoTracking().Where(p => workspaceIds.Contains(p.WorkspaceId)).Select(p => p.Id).ToListAsync(cancellationToken);
        // In the order that others take several of them in.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM pages WHERE id = ANY({pages}) ORDER BY id FOR UPDATE", cancellationToken);
        await db.Pages.Where(p => workspaceIds.Contains(p.WorkspaceId)).ExecuteDeleteAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM workspace_invites WHERE workspace_id = ANY({workspaceIds}) ORDER BY id FOR UPDATE", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM workspace_members WHERE workspace_id = ANY({workspaceIds}) ORDER BY workspace_id, user_id FOR UPDATE", cancellationToken);
        return pages;
    }

    /// <summary>Locks the workspaces so that nothing new can refer to them, after everything else.</summary>
    internal static Task LockForGoodAsync(InkpactDbContext db, List<Guid> workspaceIds, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM workspaces WHERE id = ANY({workspaceIds}) ORDER BY id FOR UPDATE", cancellationToken);

    /// <summary>After the commit: these pages are gone, for the compactor's list and for whoever has one open.</summary>
    internal async Task AnnounceAsync(List<Guid> pages)
    {
        foreach (var pageId in pages)
        {
            failures.Cleared(pageId);
        }

        await hub.RecheckDeletedAsync(pages);
    }

    private Task<bool> IsImportingAsync(InkpactDbContext db, Guid workspaceId, CancellationToken cancellationToken) =>
        IsImportingAsync(db.Imports.Where(i => i.WorkspaceId == workspaceId), cancellationToken);

    /// <summary>
    /// Whether one of these imports is at work. A row that says it runs and that no job here works on was left by one that ended
    /// without a word, and holds nothing back.
    /// </summary>
    internal async Task<bool> IsImportingAsync(IQueryable<ImportRun> of, CancellationToken cancellationToken) =>
        (await of.AsNoTracking()
            .Where(i => i.State == ImportStates.Queued || i.State == ImportStates.Running)
            .Select(i => i.Id)
            .ToListAsync(cancellationToken))
        .Any(imports.IsActive);

    /// <summary>
    /// Locks the account of someone who is about to own a workspace less, until the transaction ends. Everything that takes one away
    /// starts with it, so two of those at once cannot take the last two. "No key": what refers to the account goes on, and could
    /// otherwise hold the tree while it waits for this.
    /// </summary>
    internal static Task LockOwnerAsync(InkpactDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM users WHERE id = {userId} FOR NO KEY UPDATE", cancellationToken);

    /// <summary>Whether the person would own none without one of theirs: the app needs a workspace to open. Under <see cref="LockOwnerAsync"/>.</summary>
    internal static async Task<bool> IsLastOwnedAsync(InkpactDbContext db, Guid userId, CancellationToken cancellationToken) =>
        await db.Workspaces.CountAsync(w => w.OwnerId == userId, cancellationToken) <= 1;
}
