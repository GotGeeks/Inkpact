using Inkpact.Api.Auth;
using Inkpact.Api.Permissions;

namespace Inkpact.Api.Backup;

/// <summary>
/// The dumps on the server. <c>Dumps</c>: the newest first, null when the folder cannot be read. <c>Failure</c>: why the last one
/// was not made, gone once one works.
/// </summary>
public sealed record BackupState(bool Daily, int Keep, bool Running, BackupFailure? Failure, IReadOnlyList<DumpFile>? Dumps);

/// <summary>
/// The dumps, for the administrator (run 2.9): which there are, and making one now. No download and no restore: a dump holds
/// everyone's notes and password hashes, and a stolen session should not be enough to take that.
/// </summary>
public static class BackupEndpoints
{
    public static IEndpointRouteBuilder MapBackupEndpoints(this IEndpointRouteBuilder app)
    {
        var backups = app.MapGroup("/api/admin/backups").RequireAuthorization(Policies.Admin);
        backups.MapGet("/", (DatabaseBackups made, DumpFolder folder, BackupOptions options) => State(made, folder, options));
        backups.MapPost("/", Make);
        return app;
    }

    /// <summary>Starts one and answers at once, as a large database takes minutes: <c>Running</c> says when it is done.</summary>
    private static IResult Make(DatabaseBackups made, DumpFolder folder, BackupOptions options) => made.TryAsk()
        ? Results.Json(State(made, folder, options) with { Running = true }, statusCode: StatusCodes.Status202Accepted)
        : ApiResults.Error(StatusCodes.Status409Conflict, "backup_running");

    private static BackupState State(DatabaseBackups made, DumpFolder folder, BackupOptions options)
    {
        // Whether one is being made is read first: one that is done after that is then in the list, or shown at the next look.
        var running = made.Running;
        return new BackupState(options.Daily, options.Keep, running, made.Failure, folder.TryList());
    }
}
