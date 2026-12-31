using System.Buffers.Text;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inkpact.Api.Auth;
using Inkpact.Api.Crdt;
using Inkpact.Api.Permissions;
using Inkpact.Api.Sync;
using Inkpact.Api.Tags;
using Inkpact.Api.Web;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Mvc;

namespace Inkpact.Api.Pages;

/// <summary>
/// A new page. <c>Id</c> and <c>Content</c> are for a client that makes a page with content in one step (a copy of edits
/// that would be lost): the id it chose, so that sending the same request again gives the same page rather than a second
/// one, and the page's first Yjs update, in base64, stored with the page. <c>ExpectedUserId</c> binds an offline copy
/// to the account it belongs to if the browser's session changes before the request arrives. <c>IsTodo</c> makes the new
/// page a to-do (run 2.5). <c>Kind</c> is <c>page</c>, also when it is left out, or <c>folder</c> (run 2.10c).
/// </summary>
public sealed record CreatePageRequest(
    string? Title, Guid? ParentId, Guid? AfterId, Guid? BeforeId, Guid? Id = null, string? Content = null, Guid? ExpectedUserId = null,
    bool? IsTodo = null, string? Kind = null);

public sealed record RenamePageRequest(string? Title, int? ExpectedVersion);

/// <summary>
/// A page's icon: an emoji, or <c>null</c> for none. Read as it came, so that a request without the field is refused and does not
/// take the icon away.
/// </summary>
public sealed record IconRequest(JsonElement Icon, int? ExpectedVersion);

public sealed record MovePageRequest(Guid? ParentId, Guid? AfterId, Guid? BeforeId, int? ExpectedVersion);

public sealed record VersionedRequest(int? ExpectedVersion);

/// <summary>How many pages were deleted for good (run 2.9b).</summary>
public sealed record DeletedPages(int Deleted);

/// <summary>
/// A change to a page's to-do fields (run 2.5), naming only the fields that change. <c>DueAt</c> is read as it came, so that
/// a field that is not there (left as it is) and <c>null</c> (cleared) differ: a time with its offset, in ISO 8601.
/// </summary>
public sealed record TodoRequest(bool? IsTodo, bool? Completed, JsonElement DueAt);

/// <summary>A page with what the caller may do with it: <c>Role</c> is their role on this page (run 2.2).</summary>
public sealed record PageDetail(PageDto Page, bool InTrash, Guid WorkspaceId, IReadOnlyList<TagDto> Tags, string Role);

/// <summary>
/// The page tree over REST. Tree operations never go through the CRDT: they go here, one at a time. Reading needs
/// the viewer role on the page, changing it the editor role; changing where a page is also needs editor on every parent
/// involved, the top level counting as a parent that needs the workspace role (run 2.2, <see cref="PlaceRole"/>).
/// </summary>
public static class PageEndpoints
{
    public static IEndpointRouteBuilder MapPageEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/workspaces/{workspaceId}/pages", GetTree).RequireWorkspaceAccess().SendCompressed();
        app.MapGet("/api/workspaces/{workspaceId}/trash", GetTrash).RequireWorkspaceAccess();
        // Deleting for good (run 2.9b) is the owner's alone: it is the one step that nothing undoes.
        app.MapDelete("/api/workspaces/{workspaceId}/trash", EmptyTrash).RequireWorkspaceRole(WorkspaceRole.Owner);
        // Content may be as large as a page. The limit is set here and not in the handler: the JSON body is read while the
        // parameters are bound, before the handler runs. A little over the content, for the rest of the JSON.
        var sync = app.ServiceProvider.GetRequiredService<SyncOptions>();
        // Who may make a page depends on where it goes, which is in the body: the tree asks (PlaceRole), before it locks.
        app.MapPost("/api/workspaces/{workspaceId}/pages", Create)
            .RequireAuthorization(Policies.SignedIn)
            .WithMetadata(new RequestSizeLimitAttribute(MaxCreateBodyBytes(sync)));

        app.MapGet("/api/pages/{pageId}", GetPage).RequirePageRole(WorkspaceRole.Viewer);
        app.MapPatch("/api/pages/{pageId}", Rename).RequirePageRole(WorkspaceRole.Editor);
        app.MapPatch("/api/pages/{pageId}/icon", SetIcon).RequirePageRole(WorkspaceRole.Editor);
        app.MapPost("/api/pages/{pageId}/move", Move).RequirePageRole(WorkspaceRole.Editor);
        app.MapPost("/api/pages/{pageId}/trash", Trash).RequirePageRole(WorkspaceRole.Editor);
        app.MapPost("/api/pages/{pageId}/restore", Restore).RequirePageRole(WorkspaceRole.Editor);
        app.MapDelete("/api/pages/{pageId}", Delete).RequirePageRole(WorkspaceRole.Owner);
        app.MapPatch("/api/pages/{pageId}/todo", ChangeTodo).RequirePageRole(WorkspaceRole.Editor);
        // A person's own reminder of a to-do (run 2.6): anyone who may see the to-do may be reminded of it.
        app.MapPut("/api/pages/{pageId}/reminder", TurnReminderOn).RequirePageRole(WorkspaceRole.Viewer);
        app.MapDelete("/api/pages/{pageId}/reminder", TurnReminderOff).RequirePageRole(WorkspaceRole.Viewer);

        return app;
    }

    /// <summary>What the rest of a create request (title, ids, JSON) may add to its content.</summary>
    internal const long RequestOverhead = 64 * 1024;

    /// <summary>
    /// The route's limit for the body of a create request: a coarse cap that Kestrel enforces before the body is read, so a
    /// body far too large is never bound. The exact limit on the content is <see cref="ReadContent"/>'s.
    /// </summary>
    internal static long MaxCreateBodyBytes(SyncOptions sync) =>
        Base64.GetMaxEncodedToUtf8Length(checked((int)sync.MaxCopyBytes)) + RequestOverhead;

    /// <summary>
    /// The content of a create request, decoded: an error when it is not base64, empty, or larger than <paramref name="max"/>
    /// bytes. The length of the text is checked first, so content far too large is never decoded; it is checked again after
    /// decoding, because base64 rounds up to whole groups of three bytes and up to two bytes more would pass the first check.
    /// </summary>
    internal static TreeError? ReadContent(string encoded, long max, out byte[]? content)
    {
        content = null;
        if (encoded.Length > Base64.GetMaxEncodedToUtf8Length(checked((int)max)))
        {
            return new TreeError(StatusCodes.Status413PayloadTooLarge, "content_too_large", "content");
        }

        try
        {
            content = Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return new TreeError(StatusCodes.Status400BadRequest, "content_invalid", "content");
        }

        if (content.Length == 0)
        {
            content = null;
            return new TreeError(StatusCodes.Status400BadRequest, "content_invalid", "content");
        }

        if (content.Length > max)
        {
            content = null;
            return new TreeError(StatusCodes.Status413PayloadTooLarge, "content_too_large", "content");
        }

        return null;
    }

    private static async Task<IResult> GetTree(
        Guid workspaceId, HttpContext http, TreeService tree, IPermissionService permissions, CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        var role = await permissions.GetWorkspaceRoleAsync(userId, workspaceId, cancellationToken);
        return Results.Ok(await tree.GetVisibleTreeAsync(userId, role, workspaceId, cancellationToken));
    }

    private static async Task<IResult> GetTrash(
        Guid workspaceId, HttpContext http, TreeService tree, TrashOptions options, CancellationToken cancellationToken) =>
        Results.Ok(await tree.GetVisibleTrashAsync(http.UserId(), workspaceId, options, cancellationToken));

    /// <summary>
    /// Everything in the workspace's trash. Not cancelled with the request, as <see cref="Delete"/>: a large notebook can take longer
    /// than a proxy waits for the answer, and would otherwise never go.
    /// </summary>
    private static async Task<IResult> EmptyTrash(Guid workspaceId, HttpContext http, PageDeletion deletion, TimeProvider time) =>
        Results.Ok(new DeletedPages(await deletion.EmptyTrashAsync(workspaceId, () => Deleted(http, time, workspaceId), CancellationToken.None)));

    /// <summary>A page that is in the trash, with everything below it.</summary>
    private static async Task<IResult> Delete(Guid pageId, HttpContext http, PageDeletion deletion, TimeProvider time)
    {
        var result = await deletion.DeletePageAsync(pageId, workspaceId => Deleted(http, time, workspaceId), CancellationToken.None);
        return result.Error is { } error ? Respond(error) : Results.Ok(new DeletedPages(result.Value));
    }

    /// <summary>Who deleted something in which workspace; not what.</summary>
    private static AuditEvent Deleted(HttpContext http, TimeProvider time, Guid workspaceId) =>
        AuditLog.Create(http, time, AuditEventTypes.PagesDeleted, http.UserId(), email: null, workspaceId);

    private static async Task<IResult> GetPage(
        Guid pageId, HttpContext http, TreeService tree, TagService tags, IPermissionService permissions, CancellationToken cancellationToken)
    {
        if (await tree.GetPageAsync(pageId, cancellationToken) is not { } found)
        {
            return ApiResults.NotFound();
        }

        var pageTags = await tags.GetPageTagsAsync(pageId, cancellationToken);
        // Asked by the endpoint's filter already: the answer comes from the request's cache.
        var role = await permissions.GetPageRoleAsync(http.UserId(), pageId, cancellationToken);
        return Results.Ok(new PageDetail(found.Page, found.InTrash, found.WorkspaceId, pageTags, RoleNames.Of(role)));
    }

    /// <summary>The caller's role on places in the tree, for the rules of <see cref="TreeService"/>.</summary>
    private static PlaceRole PlacesOf(HttpContext http, IPermissionService permissions)
    {
        var userId = http.UserId();
        return (workspaceId, parentId, cancellationToken) => permissions.GetPlaceRoleAsync(userId, workspaceId, parentId, cancellationToken);
    }

    private static async Task<IResult> Create(
        Guid workspaceId, CreatePageRequest request, HttpContext http, TreeService tree, IPermissionService permissions, SyncOptions sync,
        IYjsCodec codec, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        if (request.ExpectedUserId is { } expected
            && (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actual) || actual != expected))
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "session_changed");
        }

        if (PageKinds.Read(request.Kind) is not { } kind)
        {
            return Respond(new TreeError(StatusCodes.Status400BadRequest, "kind_invalid", "kind"));
        }

        if (kind == PageKind.Folder && request.Content is not null)
        {
            // Before the content is read, which is megabytes for nothing.
            return Respond(new TreeError(StatusCodes.Status409Conflict, PageKinds.IsFolder));
        }

        var place = PlacesOf(http, permissions);
        PageSeed? seed = null;
        if (request.Id is { } id)
        {
            // Version 8 is what the import gives the pages it makes (PageIds), worked out in advance so links can point to
            // them: a client that took one first would keep that note from being imported.
            if (id == Guid.Empty || id.Version == 8)
            {
                return Respond(new TreeError(StatusCodes.Status400BadRequest, "id_invalid", "id"));
            }

            byte[]? content = null;
            if (request.Content is { } encoded)
            {
                // Before the content, which is megabytes for the one Yjs sidecar to check: only from someone who may add it.
                if (await TreeService.CheckMayCreateAsync(place, workspaceId, request.ParentId, cancellationToken) is { } placeError)
                {
                    return Respond(placeError);
                }

                // Content larger than a page that can be opened could not be used anyway (SyncOptions.MaxCopyBytes).
                if (ReadContent(encoded, sync.MaxCopyBytes, out content) is { } error)
                {
                    return Respond(error);
                }

                if (content is not null && !await IsYjsUpdateAsync(codec, content, loggers, cancellationToken))
                {
                    return Respond(new TreeError(StatusCodes.Status400BadRequest, "content_invalid", "content"));
                }
            }

            Guid? userId = http.UserId();
            seed = new PageSeed(id, content, userId);
        }
        else if (request.Content is not null)
        {
            // Content only comes with an id: sent twice without one, it would make two pages.
            return Respond(new TreeError(StatusCodes.Status400BadRequest, "id_invalid", "id"));
        }

        var position = new Position(request.ParentId, request.AfterId, request.BeforeId);
        var result = await tree.CreateAsync(
            workspaceId, request.Title, position, seed, cancellationToken, place, isTodo: request.IsTodo == true, kind: kind);
        return Respond(result, StatusCodes.Status201Created);
    }

    /// <summary>
    /// Whether the content of a create is something Yjs can apply (run 2.2b). Creating is rare, so it is checked here, which updates
    /// the hub appends are not. Only bytes the sidecar names as not an update are refused: a sidecar that is not available, or that fails
    /// in some other way, lets the content through unchecked, since compaction sets a bad one aside later and a copy of someone's offline
    /// edits is not lost because Node is restarting.
    /// </summary>
    private static async Task<bool> IsYjsUpdateAsync(IYjsCodec codec, byte[] content, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        try
        {
            await codec.FingerprintAsync([content], cancellationToken);
            return true;
        }
        catch (YjsBadUpdateException)
        {
            return false;
        }
        catch (Exception ex) when (ex is YjsUnavailableException or YjsRejectedException)
        {
            loggers.CreateLogger("Inkpact.Api.Pages.PageEndpoints").LogWarning(ex, "The content of a new page was stored unchecked: the Yjs sidecar could not check it");
            return true;
        }
    }

    private static async Task<IResult> Rename(Guid pageId, RenamePageRequest request, HttpContext http, TreeService tree, CancellationToken cancellationToken) =>
        Respond(await tree.RenameAsync(pageId, request.Title, request.ExpectedVersion, cancellationToken, changedBy: http.UserId()));

    private static async Task<IResult> SetIcon(Guid pageId, IconRequest request, HttpContext http, TreeService tree, CancellationToken cancellationToken) =>
        Respond(ReadIcon(request, out var icon) is { } error
            ? error
            : await tree.SetIconAsync(pageId, icon, request.ExpectedVersion, http.UserId(), cancellationToken));

    /// <summary>The icon a request names; an error when it names none, or something that is no text. Whether it is an emoji is the tree's to say.</summary>
    private static TreeError? ReadIcon(IconRequest request, out string? icon)
    {
        icon = null;
        try
        {
            if (request.Icon.ValueKind == JsonValueKind.Null || (request.Icon.ValueKind == JsonValueKind.String && (icon = request.Icon.GetString()) is not null))
            {
                return null;
            }
        }
        catch (InvalidOperationException)
        {
            // Half of a character, which JSON can write and no text has.
        }

        return new TreeError(StatusCodes.Status400BadRequest, "icon_invalid", "icon");
    }

    private static async Task<IResult> Move(
        Guid pageId, MovePageRequest request, HttpContext http, TreeService tree, IPermissionService permissions, SyncHub hub,
        CancellationToken cancellationToken)
    {
        var result = await tree.MoveAsync(
            pageId, new Position(request.ParentId, request.AfterId, request.BeforeId), request.ExpectedVersion, cancellationToken,
            PlacesOf(http, permissions), http.UserId());
        if (result.Value is { } moved)
        {
            // A move out of a shared notebook takes away what the share gave; open pages hear it at once.
            await hub.RecheckMovedAsync(moved.Page.Id);
        }

        return Respond(result);
    }

    private static async Task<IResult> Trash(
        Guid pageId, VersionedRequest request, HttpContext http, TreeService tree, IPermissionService permissions, SyncHub hub,
        CancellationToken cancellationToken)
    {
        var result = await tree.TrashAsync(pageId, request.ExpectedVersion, cancellationToken, PlacesOf(http, permissions), http.UserId());
        if (result.Value is { } trashed)
        {
            // A guest of a share link never sees the trash: the sockets they have open on it end at once.
            await hub.RecheckTrashedAsync(trashed.Page.Id);
        }

        return Respond(result);
    }

    private static async Task<IResult> Restore(
        Guid pageId, VersionedRequest request, HttpContext http, TreeService tree, IPermissionService permissions, SyncHub hub,
        CancellationToken cancellationToken)
    {
        var result = await tree.RestoreAsync(pageId, request.ExpectedVersion, cancellationToken, PlacesOf(http, permissions), http.UserId());
        if (result.Value is { } restored)
        {
            // A restore to the top level, when the old parent is gone, is a move: it leaves the shares above it behind.
            await hub.RecheckMovedAsync(restored.Page.Id);
        }

        return Respond(result);
    }

    private static async Task<IResult> ChangeTodo(
        Guid pageId, TodoRequest request, HttpContext http, TreeService tree, CancellationToken cancellationToken) =>
        Respond(ReadTodo(request, out var change) is { } error ? error : await tree.ChangeTodoAsync(pageId, change, http.UserId(), cancellationToken));

    private static async Task<IResult> TurnReminderOn(Guid pageId, HttpContext http, TreeService tree, CancellationToken cancellationToken) =>
        Respond(await tree.SetReminderAsync(pageId, http.UserId(), on: true, cancellationToken));

    private static async Task<IResult> TurnReminderOff(Guid pageId, HttpContext http, TreeService tree, CancellationToken cancellationToken) =>
        Respond(await tree.SetReminderAsync(pageId, http.UserId(), on: false, cancellationToken));

    /// <summary>A due date: a date and a time with its offset (a <c>Z</c> or <c>+01:00</c>), never one the server would have to place.</summary>
    private static readonly Regex DueFormat = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>The earliest due date, the start of 1970: what a browser's date field and a JavaScript date both hold.</summary>
    internal static readonly DateTimeOffset EarliestDue = new(1970, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// What a to-do request changes, or why it is refused: <c>todo_invalid</c> when it names no field, <c>todo_due_invalid</c>
    /// when its due date is not a time with an offset, or is before 1970 or after the year 9999.
    /// </summary>
    internal static TreeError? ReadTodo(TodoRequest request, out TodoChange change)
    {
        change = new TodoChange(request.IsTodo, request.Completed, DueGiven: false, Due: null);
        DateTimeOffset? due = null;
        switch (request.DueAt.ValueKind)
        {
            case JsonValueKind.Undefined:
                if (request.IsTodo is null && request.Completed is null)
                {
                    return new TreeError(StatusCodes.Status400BadRequest, "todo_invalid");
                }

                return null;
            case JsonValueKind.Null:
                break;
            case JsonValueKind.String
                when request.DueAt.GetString() is { } text
                     && DueFormat.IsMatch(text)
                     && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                     && parsed >= EarliestDue:
                due = parsed;
                break;
            default:
                return new TreeError(StatusCodes.Status400BadRequest, "todo_due_invalid", "dueAt");
        }

        change = change with { DueGiven = true, Due = due };
        return null;
    }

    private static IResult Respond(TreeError? error) =>
        error is null ? Results.NoContent() : ApiResults.Error(error.Status, error.Code, error.Field);

    private static IResult Respond(TreeResult<PageChange> result, int successStatus = StatusCodes.Status200OK) =>
        result.Error is { } error
            ? ApiResults.Error(error.Status, error.Code, error.Field)
            : Results.Json(result.Value, statusCode: successStatus);

}
