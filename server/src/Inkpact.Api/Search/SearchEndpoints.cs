using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Data.Entities;

namespace Inkpact.Api.Search;

/// <summary>
/// Search over REST. Finding is limited to what the tree shows the person (run 2.3): the whole workspace for a member, the
/// pages their shares reach for someone else, and a 404 for a person with neither, never a title or a snippet.
/// </summary>
public static class SearchEndpoints
{
    public static IServiceCollection AddSearch(this IServiceCollection services) => services.AddScoped<SearchService>();

    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/workspaces/{workspaceId}/search", Search).RequireWorkspaceAccess();
        return app;
    }

    private static async Task<IResult> Search(
        Guid workspaceId, string? q, HttpContext http, SearchService search, CancellationToken cancellationToken) =>
        Results.Ok(await search.SearchAsync(http.UserId(), workspaceId, q, cancellationToken));
}
