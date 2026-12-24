using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;
using Inkpact.Data.Entities;
using Microsoft.Net.Http.Headers;

namespace Inkpact.Api.Export;

/// <summary>
/// The export of a workspace as one zip (run 1.18b). Whoever may read the workspace may take all of it, which is why each one
/// that starts is a line in the security log, with the workspace.
/// </summary>
public static class ExportEndpoints
{
    /// <summary>The export cannot be made now (the sidecar does not answer); the client says so in the person's language.</summary>
    public const string Unavailable = "export_unavailable";

    /// <summary>The person has an export running, or as many run as the server makes at once (run 2.9c).</summary>
    public const string Busy = "export_busy";

    /// <summary>The person deletes for good what an export of theirs still reads (run 2.9c): that has to end first.</summary>
    public const string InProgress = "export_in_progress";

    public static IServiceCollection AddExport(this IServiceCollection services, IConfiguration config)
    {
        var options = new ExportOptions();
        config.GetSection(ExportOptions.SectionName).Bind(options);
        if (options.MaxAtOnce < 1)
        {
            throw new InvalidOperationException($"Export:MaxAtOnce is {options.MaxAtOnce}, but must be at least 1.");
        }

        services.AddSingleton(options);
        services.AddSingleton<ExportSlots>();
        return services.AddScoped<ExportService>();
    }

    public static IEndpointRouteBuilder MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/workspaces/{workspaceId}/export/check", Check).RequireWorkspaceRole(WorkspaceRole.Viewer);
        app.MapGet("/api/workspaces/{workspaceId}/export", Export).RequireWorkspaceRole(WorkspaceRole.Viewer);
        return app;
    }

    /// <summary>
    /// Asked by the client right before the download, which is a plain link the app cannot read the answer of: a session that
    /// ended or a sidecar that is down become a message here, as a code the client translates.
    /// </summary>
    private static async Task<IResult> Check(HttpContext http, ExportService export, ExportSlots slots, CancellationToken cancellationToken)
    {
        if (!slots.IsFree(http.UserId()))
        {
            return NoPlace();
        }

        return await export.CanExportAsync(cancellationToken)
            ? Results.NoContent()
            : Results.Json(new ApiError(Unavailable), statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult NoPlace() => ApiResults.Error(StatusCodes.Status429TooManyRequests, Busy);

    private static async Task<IResult> Export(
        Guid workspaceId,
        string? lang,
        HttpContext http,
        ExportService export,
        ExportSlots slots,
        IAuditLog audit,
        ILogger<ExportService> logger,
        CancellationToken cancellationToken)
    {
        var userId = http.UserId();
        // Until the last byte has left, or the download ended in any other way. One that hangs is ended by Kestrel, which cuts a
        // connection that takes the answer too slowly.
        using var slot = slots.TryTake(userId, workspaceId);
        if (slot is null)
        {
            return NoPlace();
        }

        async Task<Stream> StartAsync(string fileName, CancellationToken token)
        {
            // Written when the first byte is about to leave, not before: an export that ends as a 503 sent nothing.
            await audit.WriteAsync(http, AuditEventTypes.WorkspaceExported, userId, workspaceId: workspaceId, cancellationToken: token);
            var response = http.Response;
            response.ContentType = "application/zip";
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(fileName);
            response.Headers.ContentDisposition = disposition.ToString();
            // Everything of the library: never kept by a cache, and not by the browser either.
            response.Headers.CacheControl = "no-store";
            return response.Body;
        }

        try
        {
            var outcome = await export.WriteAsync(workspaceId, lang, StartAsync, cancellationToken);
            return outcome switch
            {
                ExportOutcome.Written => Results.Empty,
                ExportOutcome.SidecarUnavailable => Results.Json(new ApiError(Unavailable), statusCode: StatusCodes.Status503ServiceUnavailable),
                _ => Results.Json(new ApiError("not_found"), statusCode: StatusCodes.Status404NotFound),
            };
        }
        catch (Exception e) when (http.Response.HasStarted)
        {
            // Part of the zip is on its way, so the answer cannot change. The connection is cut instead of ended, so that the
            // download fails in the browser: a zip that looks whole and is not would be worse than none.
            if (e is not OperationCanceledException)
            {
                logger.LogError(e, "The export of workspace {WorkspaceId} failed after it had started; the connection was cut.", workspaceId);
            }

            http.Abort();
            return Results.Empty;
        }
    }
}
