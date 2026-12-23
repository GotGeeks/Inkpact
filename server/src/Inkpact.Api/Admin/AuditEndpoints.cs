using System.Globalization;
using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Admin;

/// <summary>
/// A line of the security log. <c>Person</c>: who it was about, null for nobody, a guest, or an account that is gone.
/// <c>Email</c>: an address that was typed at a login, or that something was shared with.
/// </summary>
public sealed record AuditLine(
    long Id, DateTimeOffset At, string Type, PersonRef? Person, string? Email, string? Ip, string? UserAgent, WorkspaceRef? Workspace, PageRef? Page);

/// <param name="Next">What to give as <c>before</c> for the lines that come next; null at the end.</param>
public sealed record AuditPage(IReadOnlyList<AuditLine> Events, long? Next);

/// <summary>
/// The security log for the administrator (run 2.9), which was written since phase 1A and could not be read. Reading it is not an
/// event itself.
/// </summary>
public static class AuditEndpoints
{
    internal const int PageSize = 50;

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/admin/audit", List).RequireAuthorization(Policies.Admin);
        return app;
    }

    /// <summary>
    /// Newest first, by the row's number: two events can have the same time, never the same number, so a page of the log ends
    /// exactly where the next one starts.
    /// </summary>
    private static async Task<IResult> List(
        string? before, string? person, string? kind, HttpContext http, InkpactDbContext db, IPermissionService permissions,
        CancellationToken cancellationToken)
    {
        var events = db.AuditEvents.AsNoTracking();
        if (before is not null)
        {
            if (!long.TryParse(before, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "cursor_invalid", "before");
            }

            events = events.Where(e => e.Id < number);
        }

        if (kind is not null)
        {
            if (AuditKinds.TypesOf(kind) is not { } types)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "kind_invalid", "kind");
            }

            events = events.Where(e => types.Contains(e.Type));
        }

        if (person is not null)
        {
            if (!Guid.TryParse(person, out var id))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "person_invalid", "person");
            }

            // A login that was refused before anyone looked for the account (too many attempts) has only the address, as it was typed.
            var address = await db.Users.Where(u => u.Id == id).Select(u => u.NormalizedEmail).SingleOrDefaultAsync(cancellationToken);
            events = events.Where(e => e.UserId == id || (e.UserId == null && address != null && e.Email!.ToLower() == address));
        }

        var rows = await events.OrderByDescending(e => e.Id).Take(PageSize + 1).ToListAsync(cancellationToken);
        var shown = rows.Take(PageSize).ToList();

        var ids = shown.Select(e => e.UserId).OfType<Guid>().Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new PersonRef(u.Id, u.DisplayName))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var names = await SeenNames.LoadAsync(
            db, permissions, http.UserId(),
            shown.Select(e => e.WorkspaceId).OfType<Guid>(), shown.Select(e => e.PageId).OfType<Guid>(), cancellationToken);
        return Results.Ok(new AuditPage(
            [.. shown.Select(e => new AuditLine(
                e.Id, e.OccurredAt, e.Type, e.UserId is { } id ? people.GetValueOrDefault(id) : null, e.Email, e.Ip, e.UserAgent,
                names.Workspace(e.WorkspaceId), names.Page(e.PageId)))],
            rows.Count > shown.Count ? shown[^1].Id : null));
    }
}
