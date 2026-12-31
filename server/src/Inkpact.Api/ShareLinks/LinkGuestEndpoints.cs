using System.Text.Json.Serialization;
using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Security;
using Inkpact.Api.Sync;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.ShareLinks;

/// <summary>A page of the link's subtree, as a guest sees it. The link's own page has no parent: what is above it is not theirs.</summary>
public sealed record GuestPage(Guid Id, Guid? ParentId, string Title, string SortKey, DateTimeOffset UpdatedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Icon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Kind = null);

/// <summary>The link's page and the live pages below it, flat and in tree order (a parent before its children, siblings by key), with the link's role.</summary>
public sealed record GuestTree(string Role, IReadOnlyList<GuestPage> Pages);

public sealed record GuestPageDetail(GuestPage Page, string Role);

/// <summary>
/// What someone who opened a share link may do (run 2.4), under <c>/api/links/{linkId}</c>: read the page and the pages below
/// it, fetch their files, and with an edit link add files. The cookie of the link is read here and nowhere else; no existing
/// endpoint knows a guest. An edit link changes text and files only, so there is nothing here that makes, renames, moves or
/// trashes a page.
/// </summary>
public static class LinkGuestEndpoints
{
    public static IEndpointRouteBuilder MapLinkGuestEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/links/{linkId}/tree", GetTree).RequireLinkRole(WorkspaceRole.Viewer, routeParameter: null);
        app.MapGet("/api/links/{linkId}/pages/{pageId}", GetPage).RequireLinkRole(WorkspaceRole.Viewer);
        // The largest file a guest may add, for the client to check before it sends one, as /api/attachments/limits does for
        // people: a large body the server refuses unread often reaches the browser as a reset connection, not as the 413. A
        // literal segment, so it is never read as an attachment's id.
        app.MapGet("/api/links/{linkId}/attachments/limits", (AttachmentOptions options) => Results.Ok(new AttachmentLimits(options.MaxFileSize)))
            .RequireLinkRole(WorkspaceRole.Viewer, routeParameter: null);
        app.MapGet("/api/links/{linkId}/attachments/{attachmentId}", AttachmentEndpoints.Download)
            .RequireLinkAttachmentRole(WorkspaceRole.Viewer)
            .ServesUserFile();
        // The guest's socket (run 2.4): the same hub and frames as /api/sync. Which pages it may receive is decided per page.
        app.MapGet("/api/links/{linkId}/sync", Connect).RequireLinkRole(WorkspaceRole.Viewer, routeParameter: null);
        app.MapGet("/api/links/{linkId}/pages/{pageId}/attachments/room", AttachmentEndpoints.HasRoom).RequireLinkRole(WorkspaceRole.Editor);
        app.MapPost("/api/links/{linkId}/pages/{pageId}/attachments", Upload)
            .RequireLinkRole(WorkspaceRole.Editor)
            .AcceptsFileUpload();
        return app;
    }

    private static async Task<IResult> Connect(HttpContext http, SyncHub hub)
    {
        if (!http.WebSockets.IsWebSocketRequest)
        {
            return Results.Json(new ApiError("websocket_required"), statusCode: StatusCodes.Status400BadRequest);
        }

        // As for a person's socket: the cookie travels with a WebSocket from any site, so only the app's own pages may open one.
        if (!SyncEndpoints.IsSameOrigin(http.Request))
        {
            return Results.Json(new ApiError("origin_invalid"), statusCode: StatusCodes.Status403Forbidden);
        }

        var guest = http.GetLinkGuest();
        if (!hub.TryReserveGuestConnection(guest.LinkId, guest.SessionHandle))
        {
            return Results.Json(new ApiError("too_many_connections"), statusCode: StatusCodes.Status429TooManyRequests);
        }

        try
        {
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            await hub.RunAsync(socket, SyncPrincipal.Guest(guest.LinkId, guest.SessionHandle), http.RequestAborted);
        }
        finally
        {
            hub.ReleaseGuestConnection(guest.LinkId, guest.SessionHandle);
        }

        return Results.Empty;
    }

    private static async Task<IResult> GetTree(HttpContext http, InkpactDbContext db, ILinkPermissions permissions, CancellationToken cancellationToken)
    {
        var guest = http.GetLinkGuest();
        var rows = await db.Database.SqlQuery<PageRow>($"""
            WITH RECURSIVE sub AS (
                SELECT id, parent_id, title, icon, kind, sort_key, updated_at, 1 AS depth FROM pages WHERE id = {guest.PageId} AND deleted_at IS NULL
              UNION ALL
                SELECT p.id, p.parent_id, p.title, p.icon, p.kind, p.sort_key, p.updated_at, s.depth + 1
                FROM pages p JOIN sub s ON p.parent_id = s.id
                WHERE p.deleted_at IS NULL AND s.depth < 10000
            )
            SELECT id AS "Id", parent_id AS "ParentId", title AS "Title", icon AS "Icon", NULLIF(kind, 'page') AS "Kind", sort_key AS "SortKey", updated_at AS "UpdatedAt" FROM sub
            """).ToListAsync(cancellationToken);

        var role = await permissions.GetPageRoleAsync(guest.LinkId, guest.PageId, cancellationToken);
        return Results.Ok(new GuestTree(RoleNames.Of(role), InTreeOrder(rows, guest.PageId)));
    }

    private static async Task<IResult> GetPage(
        Guid pageId, HttpContext http, InkpactDbContext db, ILinkPermissions permissions, CancellationToken cancellationToken)
    {
        var guest = http.GetLinkGuest();
        // The role was asked by the endpoint's filter: it is in the request's cache. A page that is gone is a role of none.
        var page = await db.Pages.AsNoTracking()
            .Where(p => p.Id == pageId)
            .Select(p => new PageRow { Kind = PageKinds.Of(p.Kind), Id = p.Id, ParentId = p.ParentId, Title = p.Title, Icon = p.Icon, SortKey = p.SortKey, UpdatedAt = p.UpdatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (page is null)
        {
            return ApiResults.NotFound();
        }

        var role = await permissions.GetPageRoleAsync(guest.LinkId, pageId, cancellationToken);
        return Results.Ok(new GuestPageDetail(ToGuestPage(page, guest.PageId), RoleNames.Of(role)));
    }

    private static Task<IResult> Upload(
        Guid pageId, string? name, HttpContext http, AttachmentService attachments, AttachmentOptions options, CancellationToken cancellationToken) =>
        // Attributed to no one: a guest has no account, and whoever else the browser is signed in as has nothing to do with it.
        AttachmentEndpoints.UploadAsync(pageId, userId: null, name, http, attachments, options, cancellationToken);

    private static GuestPage ToGuestPage(PageRow row, Guid rootId) =>
        new(row.Id, row.Id == rootId ? null : row.ParentId, row.Title, row.SortKey, row.UpdatedAt, row.Icon, row.Kind);

    /// <summary>The pages in tree order: a parent before its children, siblings by key (compared ordinally, as the tree's own are).</summary>
    private static List<GuestPage> InTreeOrder(List<PageRow> rows, Guid rootId)
    {
        var children = rows.Where(r => r.Id != rootId && r.ParentId is not null).GroupBy(r => r.ParentId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(r => r.SortKey, StringComparer.Ordinal).ThenBy(r => r.Id).ToList());
        var ordered = new List<GuestPage>(rows.Count);
        var stack = new Stack<PageRow>(rows.Where(r => r.Id == rootId));
        while (stack.Count > 0)
        {
            var row = stack.Pop();
            ordered.Add(ToGuestPage(row, rootId));
            if (children.TryGetValue(row.Id, out var below))
            {
                // Pushed in reverse, so the first sibling is taken first.
                for (var i = below.Count - 1; i >= 0; i--)
                {
                    stack.Push(below[i]);
                }
            }
        }

        return ordered;
    }

    // What the raw query returns; the names match the aliases in the SQL.
    private sealed class PageRow
    {
        public Guid Id { get; set; }

        public Guid? ParentId { get; set; }

        public string Title { get; set; } = "";

        public string? Icon { get; set; }

        public string? Kind { get; set; }

        public string SortKey { get; set; } = "";

        public DateTimeOffset UpdatedAt { get; set; }
    }
}
