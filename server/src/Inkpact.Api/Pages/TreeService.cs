using System.Text.Json.Serialization;
using Inkpact.Api.History;
using Inkpact.Api.Import;
using Inkpact.Api.Reminders;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Pages;

/// <summary>
/// A page as the tree shows it. The to-do fields (run 2.5) are written only for a to-do, so a tree without to-dos is no
/// larger than before them: a page that is not a to-do has no due date and no completion. <c>Reminder</c> (run 2.6): the
/// person who asks has turned on the reminder of this to-do; only in what is read for one person. <c>DeletesAt</c> and
/// <c>PagesBelow</c> (run 2.9b) are only in the trash: when the page is deleted for good, unless the server keeps it until someone
/// does that, and how many pages go with it. <c>Icon</c>: the page's emoji (<see cref="PageIcon"/>), when it has one.
/// <c>Kind</c>: <c>folder</c> for a folder (run 2.10c), left out for a page.
/// </summary>
public sealed record PageDto(
    Guid Id,
    Guid? ParentId,
    string Title,
    string SortKey,
    int Version,
    DateTimeOffset UpdatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? DeletedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsTodo = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CompletedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? DueAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Reminder = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? DeletesAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PagesBelow = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Icon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null);

/// <summary>
/// A change to a page's to-do fields (run 2.5): only the fields given change. <c>DueGiven</c> tells a due date that is
/// cleared (<c>Due</c> null) from one that is left as it is.
/// </summary>
public sealed record TodoChange(bool? IsTodo, bool? Completed, bool DueGiven, DateTimeOffset? Due);

/// <summary>
/// The live tree of a workspace, flat and in tree order (a parent before its children, siblings by key), as one person may
/// see it. <c>Shares</c>: the shares to that person that count, on pages of this tree, and only for someone who is not an
/// editor of the workspace, as the client works out from them what they may change (run 2.3).
/// </summary>
public sealed record TreeDto(long TreeVersion, IReadOnlyList<PageDto> Pages, IReadOnlyList<TreeShareDto> Shares);

/// <summary>A share to the person who asks, on a page of the tree, with the role it gives.</summary>
public sealed record TreeShareDto(Guid PageId, string Role);

/// <summary>What a change did. <c>Conflict</c> means the page had changed since the version the client sent.</summary>
public sealed record PageChange(
    PageDto Page,
    bool Conflict,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RestoredTo = null);

/// <summary>
/// What a client gives a new page beyond its title and place: the id it chose, and the page's first Yjs update (opaque,
/// stored as it came, as the sync hub stores a client's update), written by <paramref name="UserId"/>.
/// </summary>
public sealed record PageSeed(Guid Id, byte[]? Content, Guid? UserId);

/// <summary>Where a page is wanted among its new siblings: between two of them, or at the end when neither is named.</summary>
public sealed record Position(Guid? ParentId, Guid? AfterId, Guid? BeforeId);

/// <summary>An operation that was refused: the status, the code the client translates, and the field it concerns.</summary>
public sealed record TreeError(int Status, string Code, string? Field = null);

/// <summary>
/// The caller's role on a place in a workspace's tree: under a parent (its role on that parent), or at the top level (null:
/// its role in the workspace). Changing where a page is takes editor on every parent involved (run 2.2), which is how
/// someone with a share on a notebook works inside it without moving or trashing the notebook itself.
/// </summary>
public delegate Task<WorkspaceRole> PlaceRole(Guid workspaceId, Guid? parentId, CancellationToken cancellationToken);

/// <summary>Either the result, or the reason there is none.</summary>
public readonly record struct TreeResult<T>(T? Value, TreeError? Error)
{
    public bool Succeeded => Error is null;

    public static implicit operator TreeResult<T>(T value) => new(value, null);

    public static implicit operator TreeResult<T>(TreeError error) => new(default, error);
}

/// <summary>
/// Every change to the page tree. Each one runs in its own transaction and starts by raising the workspace's tree
/// version, which locks the workspace row, so the changes to one workspace are applied one at a time and each one is
/// checked against the state the one before it left. That is what keeps two moves that are fine on their own from
/// making a cycle together.
/// </summary>
public sealed class TreeService(InkpactDbContext db, TimeProvider time, ILogger<TreeService> logger)
{
    public const int MaxTitleLength = 500;

    // ---- reading -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The pages that are not in the trash, nor below something that is: all of them, for what runs on the workspace's behalf
    /// (the import). What a person is shown is <see cref="GetVisibleTreeAsync"/>.
    /// </summary>
    public async Task<TreeDto> GetTreeAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var treeVersion = await ReadTreeVersionAsync(workspaceId, cancellationToken);

        // live_pages (migration AddSearch) reaches the pages from the top, and stops at trashed ones, so their children are
        // not reached either. Search reads the same function, so it can never find a page this hides.
        var rows = await db.Database.SqlQuery<PageRow>($"""
            SELECT p.id AS "Id", p.parent_id AS "ParentId", p.title AS "Title", p.icon AS "Icon", NULLIF(p.kind, 'page') AS "Kind", p.sort_key AS "SortKey",
                   p.version AS "Version", p.updated_at AS "UpdatedAt", NULL::timestamptz AS "DeletedAt",
                   p.is_todo AS "IsTodo", p.completed_at AS "CompletedAt", p.due_at AS "DueAt", FALSE AS "Reminder"
            FROM live_pages({workspaceId}) live JOIN pages p ON p.id = live.page_id
            """).ToListAsync(cancellationToken);

        return new TreeDto(treeVersion, InTreeOrder(rows.Select(r => r.ToDto())), []);
    }

    /// <summary>
    /// The tree's version, read before its pages: a change committed in between is then in the pages under a version that is
    /// too old, and the client, which is told the new one, reads once too often. The other way round it would take the old
    /// pages for the new version, and never see that change.
    /// </summary>
    private Task<long> ReadTreeVersionAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        db.Workspaces.AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.TreeVersion)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// The tree as one person may see it (run 2.3): all of it for a member, and for someone with shares only, the pages the
    /// shares reach (<c>visible_live_pages</c>). A page whose parent is not shown becomes a top-level page there, so the tree
    /// never names a page the person may not see. Someone who is not an editor of the workspace also gets their shares.
    /// </summary>
    public async Task<TreeDto> GetVisibleTreeAsync(
        Guid userId, WorkspaceRole workspaceRole, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var treeVersion = await ReadTreeVersionAsync(workspaceId, cancellationToken);
        var rows = await db.Database.SqlQuery<PageRow>($"""
            SELECT p.id AS "Id", p.parent_id AS "ParentId", p.title AS "Title", p.icon AS "Icon", NULLIF(p.kind, 'page') AS "Kind", p.sort_key AS "SortKey",
                   p.version AS "Version", p.updated_at AS "UpdatedAt", NULL::timestamptz AS "DeletedAt",
                   p.is_todo AS "IsTodo", p.completed_at AS "CompletedAt", p.due_at AS "DueAt",
                   p.is_todo AND EXISTS (SELECT 1 FROM reminders r WHERE r.page_id = p.id AND r.user_id = {userId}) AS "Reminder"
            FROM visible_live_pages({userId}, {workspaceId}) live JOIN pages p ON p.id = live.page_id
            """).ToListAsync(cancellationToken);

        var shown = rows.Select(r => r.Id).ToHashSet();
        var pages = rows.Select(r => r.ToDto()).Select(p => p.ParentId is { } parent && !shown.Contains(parent) ? p with { ParentId = null } : p);

        IReadOnlyList<TreeShareDto> shares = [];
        if (workspaceRole < WorkspaceRole.Editor)
        {
            shares = (await db.Database.SqlQuery<ShareRow>($"""
                SELECT c.page_id AS "PageId", c.role AS "Role" FROM counting_shares({userId}, {workspaceId}) c
                """).ToListAsync(cancellationToken))
                .Where(s => shown.Contains(s.PageId))
                .OrderBy(s => s.PageId)
                .Select(s => new TreeShareDto(s.PageId, s.Role))
                .ToList();
        }

        return new TreeDto(treeVersion, InTreeOrder(pages), shares);
    }

    /// <summary>
    /// The pages that can be restored (in the trash themselves, with nothing above them in the trash), as one person may see
    /// them (run 2.3): all of them for a member, and for someone with shares only, those on the pages the shares reach, or on
    /// pages below them. A page whose parent is not theirs to see has no parent in the answer.
    /// </summary>
    public async Task<IReadOnlyList<PageDto>> GetVisibleTrashAsync(
        Guid userId, Guid workspaceId, TrashOptions options, CancellationToken cancellationToken = default)
    {
        var rows = await db.Database.SqlQuery<TrashRow>($"""
            SELECT p.id AS "Id", p.parent_id AS "ParentId", p.title AS "Title", p.icon AS "Icon", NULLIF(p.kind, 'page') AS "Kind", p.sort_key AS "SortKey",
                   p.version AS "Version", p.updated_at AS "UpdatedAt", p.deleted_at AS "DeletedAt",
                   p.is_todo AS "IsTodo", p.completed_at AS "CompletedAt", p.due_at AS "DueAt", FALSE AS "Reminder",
                   p.trash_counts_from AS "TrashCountsFrom"
            FROM pages p
            WHERE p.workspace_id = {workspaceId} AND p.deleted_at IS NOT NULL
              AND (EXISTS (SELECT 1 FROM workspace_members m WHERE m.workspace_id = {workspaceId} AND m.user_id = {userId})
                   OR p.id IN (SELECT v.page_id FROM visible_pages({userId}, {workspaceId}) v))
              AND NOT EXISTS (
                WITH RECURSIVE above AS (
                    SELECT id, parent_id, deleted_at FROM pages WHERE id = p.parent_id
                  UNION
                    SELECT a.id, a.parent_id, a.deleted_at FROM pages a JOIN above c ON a.id = c.parent_id
                )
                SELECT 1 FROM above WHERE deleted_at IS NOT NULL)
            ORDER BY p.deleted_at DESC, p.id
            """).ToListAsync(cancellationToken);

        var shown = await VisiblePages.AmongAsync(
            db, userId, workspaceId, [.. rows.Where(r => r.ParentId is not null).Select(r => r.ParentId!.Value).Distinct()], cancellationToken);
        // In one walk for all of them: a walk for each takes a second for a trash of two thousand pages.
        var ids = rows.Select(r => r.Id).ToArray();
        var below = await db.Database.SqlQuery<PagesBelowRow>($"""
            WITH RECURSIVE below AS (
                SELECT parent_id AS top, id FROM pages WHERE parent_id = ANY({ids})
              UNION
                SELECT b.top, c.id FROM pages c JOIN below b ON c.parent_id = b.id
            )
            SELECT top AS "Id", count(*)::integer AS "Count" FROM below GROUP BY top
            """).ToDictionaryAsync(r => r.Id, r => r.Count, cancellationToken);
        return rows
            .Select(r => r.ToDto() with
            {
                ParentId = r.ParentId is { } parent && shown.Contains(parent) ? parent : null,
                DeletesAt = options.DeletesAt(r.DeletedAt!.Value, r.TrashCountsFrom),
                PagesBelow = below.GetValueOrDefault(r.Id),
            })
            .ToList();
    }

    /// <summary>One page, and whether it is in the trash, itself or through something above it.</summary>
    public async Task<(PageDto Page, bool InTrash, Guid WorkspaceId)?> GetPageAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        var page = await db.Pages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken);
        if (page is null)
        {
            return null;
        }

        var inTrash = (await GetChainAsync(pageId, cancellationToken)).Any(link => link.DeletedAt is not null);
        return (ToDto(page), inTrash, page.WorkspaceId);
    }

    /// <summary>Parents before children, and siblings by key, compared as bytes the way the database sorts them (<see cref="TreeOrder"/>).</summary>
    internal static List<PageDto> InTreeOrder(IEnumerable<PageDto> pages) =>
        TreeOrder.Of(pages, p => p.Id, p => p.ParentId, p => p.SortKey);

    // ---- changing ----------------------------------------------------------------------------------------------------

    public Task<TreeResult<PageChange>> CreateAsync(Guid workspaceId, string? title, Position position, CancellationToken cancellationToken = default) =>
        CreateAsync(workspaceId, title, position, seed: null, cancellationToken);

    /// <summary>
    /// Makes a page. With a <paramref name="seed"/>, the page gets the id it names and its content; when a page with that id
    /// is there already in this workspace, the same request came again (its answer was lost), and that page is the answer.
    /// With <paramref name="place"/>, the caller needs editor where the page goes, asked before the workspace is locked, so
    /// that someone without a role there cannot hold up its tree: no role at all is 404, as for a workspace that is not there.
    /// With <paramref name="isTodo"/>, the new page is a to-do (run 2.5). A folder (run 2.10c) is neither a to-do nor has content.
    /// </summary>
    public async Task<TreeResult<PageChange>> CreateAsync(
        Guid workspaceId, string? title, Position position, PageSeed? seed, CancellationToken cancellationToken = default, PlaceRole? place = null,
        bool isTodo = false, PageKind kind = PageKind.Page)
    {
        if (kind == PageKind.Folder && (isTodo || seed?.Content is not null))
        {
            return new TreeError(StatusCodes.Status409Conflict, PageKinds.IsFolder);
        }

        var cleanTitle = CleanTitle(title);
        if (cleanTitle is null)
        {
            return new TreeError(StatusCodes.Status400BadRequest, "title_invalid", "title");
        }

        if (await CheckPlaceAsync(place, workspaceId, position.ParentId, NotFound, cancellationToken) is { } placeError)
        {
            return placeError;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await LockWorkspaceAsync(workspaceId, cancellationToken))
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (seed is not null && await db.Pages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == seed.Id, cancellationToken) is { } made)
        {
            // The id is the client's: a page in another workspace that has it is not this request's, and neither is one the
            // caller may not see (someone with a share on one notebook could otherwise read any page's title by its id).
            return made.WorkspaceId == workspaceId && (place is null || await place(workspaceId, made.Id, cancellationToken) > WorkspaceRole.None)
                ? new PageChange(ToDto(made), Conflict: false)
                : new TreeError(StatusCodes.Status409Conflict, "page_exists", "id");
        }

        if (await CheckParentAsync(workspaceId, position.ParentId, cancellationToken) is { } parentError)
        {
            return parentError;
        }

        var key = await ResolveKeyAsync(workspaceId, movedPageId: null, position, cancellationToken);
        if (key.Error is not null)
        {
            return key.Error;
        }

        var now = time.GetUtcNow();
        var page = new Page
        {
            WorkspaceId = workspaceId,
            ParentId = position.ParentId,
            Title = cleanTitle,
            SortKey = key.Value!,
            CreatedAt = now,
            UpdatedAt = now,
            IsTodo = isTodo,
            Kind = kind,
        };
        if (seed is not null)
        {
            page.Id = seed.Id;
            if (seed.Content is { } content)
            {
                db.PageUpdates.Add(new PageUpdate { PageId = page.Id, UserId = seed.UserId, Data = content, CreatedAt = now });
            }
        }

        db.Pages.Add(page);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PageChange(ToDto(page), Conflict: false);
    }

    /// <summary>
    /// Gives a page another title. When the title really changes, the new title is also left for the history's capture
    /// worker (<see cref="PageTitleChange"/>): one insert in this transaction, so that two renames in a row leave two
    /// versions without this lock ever waiting for the Yjs sidecar (run B.5b). Whether the workspace keeps history is not
    /// asked here: the worker drops the row when it does not, so that rule is in one place. A folder has no history.
    /// </summary>
    public async Task<TreeResult<PageChange>> RenameAsync(
        Guid pageId, string? title, int? expectedVersion, CancellationToken cancellationToken = default, Guid? changedBy = null)
    {
        var cleanTitle = CleanTitle(title);
        if (cleanTitle is null)
        {
            return new TreeError(StatusCodes.Status400BadRequest, "title_invalid", "title");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await LockAndLoadAsync(pageId, cancellationToken);
        if (page is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (await IsInTrashAsync(pageId, cancellationToken))
        {
            return new TreeError(StatusCodes.Status409Conflict, "page_in_trash");
        }

        var conflict = NoteConflict(page, "rename", expectedVersion);
        var changed = page.Title != cleanTitle;
        page.Title = cleanTitle;
        Touch(page);
        if (changed && page.Kind != PageKind.Folder)
        {
            db.PageTitleChanges.Add(new PageTitleChange
            {
                PageId = page.Id,
                Title = cleanTitle,
                PageVersion = page.Version,
                ChangedAt = page.UpdatedAt,
                ChangedBy = changedBy,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PageChange(ToDto(page), conflict);
    }

    /// <summary>
    /// Gives a page another title as a rename does (the title cleaned; a new metadata version and time when it changes),
    /// for a caller that holds the workspace's tree lock in its own transaction and records the title itself: a restore of a
    /// version (run B.5b), whose own version holds the title, so no <see cref="PageTitleChange"/> row is left. The caller
    /// saves. False when the title was the page's already.
    /// </summary>
    internal bool RetitleUnderLock(Page page, string title)
    {
        var cleanTitle = CleanTitle(title) ?? throw new InvalidOperationException($"The title for page {page.Id} is not one a page can have.");
        if (page.Title == cleanTitle)
        {
            return false;
        }

        page.Title = cleanTitle;
        Touch(page);
        return true;
    }

    /// <summary>
    /// Gives a page an icon, or with null takes it away. It follows the rules of a title: last write wins, a new version, and a
    /// conflict that is said when the page had changed. The icon it has already changes nothing.
    /// </summary>
    public async Task<TreeResult<PageChange>> SetIconAsync(
        Guid pageId, string? icon, int? expectedVersion, Guid? changedBy = null, CancellationToken cancellationToken = default)
    {
        var clean = icon is null ? null : PageIcon.Clean(icon);
        if (icon is not null && clean is null)
        {
            return new TreeError(StatusCodes.Status400BadRequest, "icon_invalid", "icon");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await LockAndLoadAsync(pageId, cancellationToken);
        if (page is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (await IsInTrashAsync(pageId, cancellationToken))
        {
            return new TreeError(StatusCodes.Status409Conflict, "page_in_trash");
        }

        var conflict = NoteConflict(page, "icon", expectedVersion);
        if (page.Icon != clean)
        {
            var before = page.Icon;
            page.Icon = clean;
            Touch(page);
            await PageActivityLog.AddAsync(
                db, page.WorkspaceId, page.Id, changedBy, page.UpdatedAt, PageActivityLog.Icon(before, clean), cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PageChange(ToDto(page), conflict);
    }

    /// <summary>
    /// Changes a page's to-do fields (run 2.5). Last write wins per field, as the conflict table says: there is no expected
    /// version, and a field the change does not name is left as it is, so a tick on one device and a new due date on another
    /// both stay. It takes the tree's lock, which raises the workspace's tree version, and raises the page's time of change,
    /// but not its version: that counts changes to the place, the title and the icon, as the re-import has it, so a tick never shows
    /// as a conflict to a rename. A page that is not a to-do has no due date and no completion (the re-import's rule too), so
    /// setting one on such a page is <c>page_not_todo</c>; clearing one is not, as it leaves what it asks for. Completing a
    /// done to-do keeps the time it was done. The page's reminders follow the change (<see cref="ReminderRules.FollowTodoAsync"/>):
    /// a due date where there was none reminds <paramref name="actorId"/>, who set it. The answer says whether the actor has a
    /// reminder of the page.
    /// </summary>
    public async Task<TreeResult<PageChange>> ChangeTodoAsync(
        Guid pageId, TodoChange change, Guid? actorId = null, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await LockAndLoadAsync(pageId, cancellationToken);
        if (page is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (await IsInTrashAsync(pageId, cancellationToken))
        {
            return new TreeError(StatusCodes.Status409Conflict, "page_in_trash");
        }

        if (page.Kind == PageKind.Folder)
        {
            return new TreeError(StatusCodes.Status409Conflict, PageKinds.IsFolder);
        }

        var isTodo = change.IsTodo ?? page.IsTodo;
        if (!isTodo && (change.Completed == true || change.Due is not null))
        {
            return new TreeError(StatusCodes.Status409Conflict, "page_not_todo");
        }

        var (wasTodo, oldCompleted, oldDue) = (page.IsTodo, page.CompletedAt, page.DueAt);
        page.IsTodo = isTodo;
        if (!isTodo)
        {
            page.CompletedAt = null;
            page.DueAt = null;
        }
        else
        {
            if (change.Completed == true && page.CompletedAt is null)
            {
                page.CompletedAt = ToMilliseconds(time.GetUtcNow());
            }
            else if (change.Completed == false)
            {
                page.CompletedAt = null;
            }

            if (change.DueGiven)
            {
                page.DueAt = change.Due is { } due ? ToMilliseconds(due) : null;
            }
        }

        var now = time.GetUtcNow();
        if (page.IsTodo != wasTodo || page.CompletedAt != oldCompleted || page.DueAt != oldDue)
        {
            page.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await ReminderRules.FollowTodoAsync(
                db, page.Id, new TodoState(wasTodo, oldDue), new TodoState(page.IsTodo, page.DueAt), actorId, now, cancellationToken);
            await PageActivityLog.AddAsync(
                db, page.WorkspaceId, page.Id, actorId, now,
                PageActivityLog.Todo(wasTodo, oldCompleted, oldDue, page.IsTodo, page.CompletedAt, page.DueAt), cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        var reminder = actorId is { } actor && page.IsTodo
            && await db.Reminders.AnyAsync(r => r.PageId == page.Id && r.UserId == actor, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PageChange(ToDto(page) with { Reminder = reminder }, Conflict: false);
    }

    /// <summary>
    /// Turns a person's reminder of a to-do on or off (run 2.6). On: at the to-do's due date, also set to go off again when it
    /// went off already and the date is still to come; a to-do without a due date, a page that is not one, or one in the trash
    /// is refused. Off: their reminder goes, whatever the page is now. It takes the tree's lock, as the tree says whether the
    /// person has a reminder, and so that a due date that moves at the same moment moves this reminder too.
    /// </summary>
    public async Task<TreeError?> SetReminderAsync(Guid pageId, Guid userId, bool on, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await LockAndLoadAsync(pageId, cancellationToken);
        if (page is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (on)
        {
            if (await IsInTrashAsync(pageId, cancellationToken))
            {
                return new TreeError(StatusCodes.Status409Conflict, "page_in_trash");
            }

            if (!page.IsTodo)
            {
                return new TreeError(StatusCodes.Status409Conflict, "page_not_todo");
            }

            if (page.DueAt is not { } due)
            {
                return new TreeError(StatusCodes.Status409Conflict, "reminder_no_due");
            }

            await ReminderRules.SetAsync(db, pageId, userId, due, time.GetUtcNow(), cancellationToken);
        }
        else
        {
            await db.Reminders.Where(r => r.PageId == pageId && r.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>A time in whole milliseconds and in UTC: what Joplin and a browser hold, and what the re-import compares.</summary>
    private static DateTimeOffset ToMilliseconds(DateTimeOffset value) =>
        new(value.UtcTicks - value.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);

    /// <summary>
    /// Moves a page. With <paramref name="place"/>, the caller needs editor on the page's parent and on the new one (the top
    /// level counts as a parent that needs the workspace role); a new parent they cannot see at all is <c>parent_invalid</c>,
    /// as one that does not exist.
    /// </summary>
    public async Task<TreeResult<PageChange>> MoveAsync(
        Guid pageId, Position position, int? expectedVersion, CancellationToken cancellationToken = default, PlaceRole? place = null, Guid? changedBy = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await LockAndLoadAsync(pageId, cancellationToken);
        if (page is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (await IsInTrashAsync(pageId, cancellationToken))
        {
            return new TreeError(StatusCodes.Status409Conflict, "page_in_trash");
        }

        if (await CheckPlaceAsync(place, page.WorkspaceId, page.ParentId, Forbidden, cancellationToken) is { } placeError)
        {
            return placeError;
        }

        // A parent the caller cannot see is one that is not there. The top level of a workspace they have a page in is not.
        var unseen = position.ParentId is null ? Forbidden : new TreeError(StatusCodes.Status400BadRequest, "parent_invalid", "parentId");
        if (await CheckPlaceAsync(place, page.WorkspaceId, position.ParentId, unseen, cancellationToken) is { } newPlaceError)
        {
            return newPlaceError;
        }

        if (await CheckMoveAsync(pageId, page.WorkspaceId, position.ParentId, cancellationToken) is { } moveError)
        {
            return moveError;
        }

        var key = await ResolveKeyAsync(page.WorkspaceId, pageId, position, cancellationToken);
        if (key.Error is not null)
        {
            return key.Error;
        }

        var conflict = NoteConflict(page, "move", expectedVersion);
        var from = page.ParentId;
        page.ParentId = position.ParentId;
        page.SortKey = key.Value!;
        Touch(page);
        await PageActivityLog.AddAsync(
            db, page.WorkspaceId, page.Id, changedBy, page.UpdatedAt, PageActivityLog.Moved(from, page.ParentId), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PageChange(ToDto(page), conflict);
    }

    /// <summary>
    /// Whether a page may go under this parent (null: the top level): the parent is a folder of the workspace that is not in the
    /// trash, and it is not the page nor anything below it, which would cut the page off from the tree. Reads on the caller's
    /// transaction, so the Joplin import applies the same rules as a person's move.
    /// </summary>
    internal async Task<TreeError?> CheckMoveAsync(Guid pageId, Guid workspaceId, Guid? parentId, CancellationToken cancellationToken)
    {
        if (await CheckParentAsync(workspaceId, parentId, cancellationToken) is { } parentError)
        {
            return parentError;
        }

        if (parentId is { } parent && (await GetChainAsync(parent, cancellationToken)).Any(link => link.Id == pageId))
        {
            return new TreeError(StatusCodes.Status409Conflict, "move_cycle", "parentId");
        }

        return null;
    }

    /// <summary>
    /// Puts a page in the trash. Its children are not touched: they are in the trash because the page is. With
    /// <paramref name="place"/>, the caller needs editor on the page's parent too.
    /// </summary>
    public async Task<TreeResult<PageChange>> TrashAsync(
        Guid pageId, int? expectedVersion, CancellationToken cancellationToken = default, PlaceRole? place = null, Guid? changedBy = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await LockAndLoadAsync(pageId, cancellationToken);
        if (page is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (await CheckPlaceAsync(place, page.WorkspaceId, page.ParentId, Forbidden, cancellationToken) is { } placeError)
        {
            return placeError;
        }

        if (page.DeletedAt is null && !await IsInTrashAsync(pageId, cancellationToken))
        {
            var conflict = NoteConflict(page, "trash", expectedVersion);
            page.DeletedAt = time.GetUtcNow();
            Touch(page);
            await PageActivityLog.AddAsync(
                db, page.WorkspaceId, page.Id, changedBy, page.UpdatedAt, [new PageActivity { Kind = PageActivityKinds.Trashed }], cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new PageChange(ToDto(page), conflict);
        }

        // Already in the trash, itself or through a parent: nothing to do, and the answer says where things stand.
        await transaction.CommitAsync(cancellationToken);
        return new PageChange(ToDto(page), Conflict: false);
    }

    /// <summary>
    /// Takes a page out of the trash, back to where it was when that place is still valid, else to the end of the top level.
    /// With <paramref name="place"/>, the caller needs editor on where it goes back to.
    /// </summary>
    public async Task<TreeResult<PageChange>> RestoreAsync(
        Guid pageId, int? expectedVersion, CancellationToken cancellationToken = default, PlaceRole? place = null, Guid? changedBy = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var page = await LockAndLoadAsync(pageId, cancellationToken);
        if (page is null)
        {
            return new TreeError(StatusCodes.Status404NotFound, "not_found");
        }

        if (page.DeletedAt is null)
        {
            // Hidden only because something above it is in the trash: that is the thing to restore.
            if (await IsInTrashAsync(pageId, cancellationToken))
            {
                return new TreeError(StatusCodes.Status409Conflict, "restore_the_parent");
            }

            await transaction.CommitAsync(cancellationToken);
            return new PageChange(ToDto(page), Conflict: false);
        }

        // Something that was in the trash already when its workspace got folders may have been in a page (run 2.10c).
        var parentUsable = page.ParentId is not { } parentId
            || (await PageKinds.IsFolderAsync(db, parentId, cancellationToken) && !await IsInTrashAsync(parentId, cancellationToken));
        if (await CheckPlaceAsync(place, page.WorkspaceId, parentUsable ? page.ParentId : null, Forbidden, cancellationToken) is { } placeError)
        {
            return placeError;
        }

        var conflict = NoteConflict(page, "restore", expectedVersion);
        var restoredTo = "original";
        var from = page.ParentId;

        if (parentUsable)
        {
            // Where it was, if its key is still free; otherwise just after the nearest key below it.
            var taken = await LiveSiblings(page.WorkspaceId, page.ParentId, pageId).AnyAsync(p => p.SortKey == page.SortKey, cancellationToken);
            if (taken)
            {
                var below = await LiveSiblings(page.WorkspaceId, page.ParentId, pageId)
                    .Where(p => string.Compare(p.SortKey, page.SortKey) < 0)
                    .OrderByDescending(p => p.SortKey)
                    .Select(p => p.SortKey)
                    .FirstOrDefaultAsync(cancellationToken);
                var above = await NextKeyAfterAsync(page.WorkspaceId, page.ParentId, pageId, below, cancellationToken);
                page.SortKey = FractionalIndex.KeyBetween(below, above);
            }
        }
        else
        {
            restoredTo = "root";
            var last = await LastKeyAsync(page.WorkspaceId, null, pageId, cancellationToken);
            page.ParentId = null;
            page.SortKey = FractionalIndex.KeyBetween(last, null);
        }

        page.DeletedAt = null;
        Touch(page);
        await PageActivityLog.AddAsync(
            db, page.WorkspaceId, page.Id, changedBy, page.UpdatedAt,
            [new PageActivity { Kind = PageActivityKinds.Restored, FromParentId = from, ToParentId = page.ParentId }], cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PageChange(ToDto(page), conflict, restoredTo);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------

    private static readonly TreeError NotFound = new(StatusCodes.Status404NotFound, "not_found");

    private static readonly TreeError Forbidden = new(StatusCodes.Status403Forbidden, "forbidden");

    /// <summary>
    /// Whether the caller may change what is under this place: editor or owner there. No role at all answers
    /// <paramref name="unseen"/>, which says no more than a place that is not there; viewer answers 403. Nothing to check
    /// without <paramref name="place"/> (the Joplin import, which checks its starter's role itself).
    /// </summary>
    private static async Task<TreeError?> CheckPlaceAsync(
        PlaceRole? place, Guid workspaceId, Guid? parentId, TreeError unseen, CancellationToken cancellationToken)
    {
        if (place is null)
        {
            return null;
        }

        var role = await place(workspaceId, parentId, cancellationToken);
        return role switch
        {
            WorkspaceRole.None => unseen,
            < WorkspaceRole.Editor => Forbidden,
            _ => null,
        };
    }

    /// <summary>
    /// Whether the caller may make a page in this place, with the answer <see cref="CreateAsync"/> gives otherwise: for a
    /// caller that has costly work to do before it (checking a new page's content).
    /// </summary>
    public static Task<TreeError?> CheckMayCreateAsync(PlaceRole place, Guid workspaceId, Guid? parentId, CancellationToken cancellationToken) =>
        CheckPlaceAsync(place, workspaceId, parentId, NotFound, cancellationToken);

    /// <summary>Raises the workspace's tree version. That locks its row until the transaction ends. False when there is no such workspace.</summary>
    private Task<bool> LockWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken) =>
        LockWorkspaceAsync(db, workspaceId, cancellationToken);

    /// <summary>
    /// The same lock for the Joplin import, which adds pages in its own transactions: it takes the lock the tree operations
    /// take, so its pages and a person's changes to the tree are applied one at a time.
    /// </summary>
    internal static async Task<bool> LockWorkspaceAsync(InkpactDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        // Whoever has the tree on a screen hears of it once the transaction is committed (ChangeAnnouncements).
        WorkspaceChanges.Note(db, workspaceId, WorkspaceParts.Tree);
        return await db.Workspaces.Where(w => w.Id == workspaceId)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.TreeVersion, w => w.TreeVersion + 1), cancellationToken) == 1;
    }

    /// <summary>The same lock without a new version, for what changes something else that the tree's lock keeps in order.</summary>
    internal static async Task<bool> HoldWorkspaceAsync(InkpactDbContext db, Guid workspaceId, CancellationToken cancellationToken) =>
        await db.Workspaces.Where(w => w.Id == workspaceId)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.TreeVersion, w => w.TreeVersion), cancellationToken) == 1;

    /// <summary>Locks the page's workspace, then reads the page, so what is read is what the last operation left.</summary>
    private async Task<Page?> LockAndLoadAsync(Guid pageId, CancellationToken cancellationToken)
    {
        var workspaceId = await db.Pages.AsNoTracking()
            .Where(p => p.Id == pageId)
            .Select(p => (Guid?)p.WorkspaceId)
            .SingleOrDefaultAsync(cancellationToken);
        if (workspaceId is null || !await LockWorkspaceAsync(workspaceId.Value, cancellationToken))
        {
            return null;
        }

        return await db.Pages.SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken);
    }

    private Task<List<ChainLink>> GetChainAsync(Guid pageId, CancellationToken cancellationToken) => GetChainAsync(db, pageId, cancellationToken);

    /// <summary>The page and everything above it, up to the top, each with the time it was trashed, if it was.</summary>
    private static async Task<List<ChainLink>> GetChainAsync(InkpactDbContext db, Guid pageId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<ChainLink>($"""
            WITH RECURSIVE chain AS (
                SELECT id, parent_id, deleted_at FROM pages WHERE id = {pageId}
              UNION
                SELECT p.id, p.parent_id, p.deleted_at FROM pages p JOIN chain c ON p.id = c.parent_id
            )
            SELECT id AS "Id", deleted_at AS "DeletedAt" FROM chain
            """).ToListAsync(cancellationToken);

    private Task<bool> IsInTrashAsync(Guid pageId, CancellationToken cancellationToken) => IsInTrashAsync(db, pageId, cancellationToken);

    /// <summary>Whether the page is in the trash, itself or through what is above it.</summary>
    internal static async Task<bool> IsInTrashAsync(InkpactDbContext db, Guid pageId, CancellationToken cancellationToken) =>
        (await GetChainAsync(db, pageId, cancellationToken)).Any(link => link.DeletedAt is not null);

    /// <summary>Whether the page exists and is in the tree: neither it nor anything above it is in the trash.</summary>
    internal async Task<bool> IsLiveAsync(Guid pageId, CancellationToken cancellationToken)
    {
        var chain = await GetChainAsync(pageId, cancellationToken);
        return chain.Count > 0 && chain.All(link => link.DeletedAt is null);
    }

    /// <summary>The parent must be a folder of this workspace that is not in the trash. No parent means the top level.</summary>
    private async Task<TreeError?> CheckParentAsync(Guid workspaceId, Guid? parentId, CancellationToken cancellationToken)
    {
        if (parentId is null)
        {
            return null;
        }

        var parent = await db.Pages.AsNoTracking()
            .Where(p => p.Id == parentId)
            .Select(p => new { p.WorkspaceId, p.Kind })
            .SingleOrDefaultAsync(cancellationToken);
        if (parent?.WorkspaceId != workspaceId)
        {
            return new TreeError(StatusCodes.Status400BadRequest, "parent_invalid", "parentId");
        }

        if (parent.Kind != PageKind.Folder)
        {
            return new TreeError(StatusCodes.Status409Conflict, PageKinds.ParentNotFolder, "parentId");
        }

        return await IsInTrashAsync(parentId.Value, cancellationToken)
            ? new TreeError(StatusCodes.Status409Conflict, "parent_in_trash", "parentId")
            : null;
    }

    private IQueryable<Page> LiveSiblings(Guid workspaceId, Guid? parentId, Guid? exceptPageId) =>
        db.Pages.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.ParentId == parentId && p.DeletedAt == null && p.Id != exceptPageId);

    private async Task<string?> LastKeyAsync(Guid workspaceId, Guid? parentId, Guid? exceptPageId, CancellationToken cancellationToken) =>
        await LiveSiblings(workspaceId, parentId, exceptPageId).OrderByDescending(p => p.SortKey).Select(p => p.SortKey).FirstOrDefaultAsync(cancellationToken);

    /// <summary>The smallest key above <paramref name="key"/>, or the first key when <paramref name="key"/> is null.</summary>
    internal async Task<string?> NextKeyAfterAsync(Guid workspaceId, Guid? parentId, Guid? exceptPageId, string? key, CancellationToken cancellationToken)
    {
        var siblings = LiveSiblings(workspaceId, parentId, exceptPageId);
        if (key is not null)
        {
            siblings = siblings.Where(p => string.Compare(p.SortKey, key) > 0);
        }

        return await siblings.OrderBy(p => p.SortKey).Select(p => p.SortKey).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// The key for a page that is to go between two siblings. The neighbours must be live children of the parent, and
    /// next to each other when both are named; with neither named the page goes last.
    /// </summary>
    private async Task<TreeResult<string>> ResolveKeyAsync(Guid workspaceId, Guid? movedPageId, Position position, CancellationToken cancellationToken)
    {
        var (parentId, afterId, beforeId) = position;
        TreeError Invalid() => new(StatusCodes.Status400BadRequest, "position_invalid", "position");

        if (afterId is not null && afterId == beforeId || afterId is not null && afterId == movedPageId || beforeId is not null && beforeId == movedPageId)
        {
            return Invalid();
        }

        string? lower = null;
        string? upper = null;
        if (afterId is not null)
        {
            lower = await LiveSiblings(workspaceId, parentId, movedPageId).Where(p => p.Id == afterId).Select(p => p.SortKey).SingleOrDefaultAsync(cancellationToken);
            if (lower is null)
            {
                return Invalid();
            }

            upper = await NextKeyAfterAsync(workspaceId, parentId, movedPageId, lower, cancellationToken);
            if (beforeId is not null)
            {
                var named = await LiveSiblings(workspaceId, parentId, movedPageId).Where(p => p.Id == beforeId).Select(p => p.SortKey).SingleOrDefaultAsync(cancellationToken);
                if (named is null || named != upper)
                {
                    return Invalid();
                }
            }
        }
        else if (beforeId is not null)
        {
            upper = await LiveSiblings(workspaceId, parentId, movedPageId).Where(p => p.Id == beforeId).Select(p => p.SortKey).SingleOrDefaultAsync(cancellationToken);
            if (upper is null)
            {
                return Invalid();
            }

            lower = await LiveSiblings(workspaceId, parentId, movedPageId)
                .Where(p => string.Compare(p.SortKey, upper) < 0)
                .OrderByDescending(p => p.SortKey)
                .Select(p => p.SortKey)
                .FirstOrDefaultAsync(cancellationToken);
        }
        else
        {
            lower = await LastKeyAsync(workspaceId, parentId, movedPageId, cancellationToken);
        }

        return FractionalIndex.KeyBetween(lower, upper);
    }

    /// <summary>Raises the version and the time of change. Called for every change to a page's title, place or icon.</summary>
    private void Touch(Page page)
    {
        page.Version++;
        page.UpdatedAt = time.GetUtcNow();
    }

    /// <summary>
    /// Last write wins, as the architecture says, so a change is never refused for being based on an old version.
    /// But it is logged, and the answer says so, so conflicts can be seen.
    /// </summary>
    private bool NoteConflict(Page page, string operation, int? expectedVersion)
    {
        if (expectedVersion is null || expectedVersion == page.Version)
        {
            return false;
        }

        logger.LogWarning(
            "tree_conflict: {Operation} of page {PageId} was based on version {Expected}, the page is at {Actual}",
            operation, page.Id, expectedVersion, page.Version);
        return true;
    }

    /// <summary>
    /// The title as it is kept (one line without control characters, trimmed, as the import and the tags do it), or null when
    /// it is too long. A title may be empty: the client shows "Untitled".
    /// </summary>
    private static string? CleanTitle(string? title)
    {
        var clean = ContentRules.CleanLine(title);
        return clean.Length > MaxTitleLength ? null : clean;
    }

    private static PageDto ToDto(Page page) =>
        new(page.Id, page.ParentId, page.Title, page.SortKey, page.Version, page.UpdatedAt, page.DeletedAt, page.IsTodo, page.CompletedAt, page.DueAt, Icon: page.Icon, Kind: PageKinds.Of(page.Kind));

    // What a raw query returns; the names match the aliases in the SQL.
    private sealed class TrashRow : PageRow
    {
        public DateTimeOffset? TrashCountsFrom { get; set; }
    }

    private sealed class PagesBelowRow
    {
        public Guid Id { get; set; }

        public int Count { get; set; }
    }

    private class PageRow
    {
        public Guid Id { get; set; }

        public Guid? ParentId { get; set; }

        public string Title { get; set; } = "";

        public string? Icon { get; set; }

        public string? Kind { get; set; }

        public string SortKey { get; set; } = "";

        public int Version { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public DateTimeOffset? DeletedAt { get; set; }

        public bool IsTodo { get; set; }

        public DateTimeOffset? CompletedAt { get; set; }

        public DateTimeOffset? DueAt { get; set; }

        public bool Reminder { get; set; }

        public PageDto ToDto() => new(Id, ParentId, Title, SortKey, Version, UpdatedAt, DeletedAt, IsTodo, CompletedAt, DueAt, Reminder, Icon: Icon, Kind: Kind);
    }

    private sealed class ShareRow
    {
        public Guid PageId { get; set; }

        public string Role { get; set; } = "";
    }

    private sealed class ChainLink
    {
        public Guid Id { get; set; }

        public DateTimeOffset? DeletedAt { get; set; }
    }
}
