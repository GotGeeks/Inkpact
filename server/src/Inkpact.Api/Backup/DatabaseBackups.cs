using System.Diagnostics;
using System.Threading.Channels;
using Inkpact.Api.Admin;
using Inkpact.Data;
using Inkpact.Data.Upgrade;

namespace Inkpact.Api.Backup;

/// <summary>Why the last dump was not made: a code the client has a text for.</summary>
public static class BackupFailureReasons
{
    /// <summary>The disk has less room than the dump should find (<see cref="DumpFolder.RoomForNext"/>).</summary>
    public const string NoRoom = "no_room";

    /// <summary>The folder of the dumps cannot be read or written.</summary>
    public const string Folder = "folder";

    /// <summary>There is no <c>pg_dump</c>: not the image, but the app started in another way.</summary>
    public const string ToolMissing = "tool_missing";

    /// <summary><c>pg_dump</c> failed: the database was away, or is newer than the image's <c>pg_dump</c>.</summary>
    public const string DumpFailed = "dump_failed";
}

/// <summary>What came of a look or a request.</summary>
public enum BackupOutcome
{
    Made,

    /// <summary>The newest daily dump is not a day old.</summary>
    NotDue,

    /// <summary>Nobody has an account yet.</summary>
    NothingToKeep,

    /// <summary>Another one is being made.</summary>
    Busy,

    Failed,
}

public sealed record BackupFailure(string Reason, DateTimeOffset At);

/// <summary>
/// Makes the dumps of a running app (run 2.9), one at a time: every day by itself, and when the administrator asks. What went
/// wrong is kept until the next one works; in memory, as a restart tries again within minutes.
/// </summary>
public sealed class DatabaseBackups(
    IDatabaseBackup backup,
    IConfiguration configuration,
    IBackupSource source,
    DumpFolder folder,
    IDiskSpace disks,
    BackupOptions options,
    TimeProvider time,
    ILogger<DatabaseBackups> logger)
{
    private static readonly TimeSpan OverdueAfter = TimeSpan.FromDays(2);

    // Someone who asked for a dump has the turn already; the worker takes it from here.
    private readonly Channel<bool> _asked = Channel.CreateBounded<bool>(1);

    // In ticks: the start of the app, or the last time there was nothing to keep yet.
    private long _countFrom = time.GetUtcNow().UtcTicks;
    private volatile BackupFailure? _failure;
    private int _running;

    public bool Running => Volatile.Read(ref _running) == 1;

    public BackupFailure? Failure => _failure;

    /// <summary>Has the worker make a dump now; false when one is being made already.</summary>
    public bool TryAsk()
    {
        if (!TakeTurn())
        {
            return false;
        }

        _asked.Writer.TryWrite(true);
        return true;
    }

    /// <summary>Makes the dumps that are asked for, until the app stops.</summary>
    public async Task ServeAsync(CancellationToken cancellationToken)
    {
        await foreach (var _ in _asked.Reader.ReadAllAsync(cancellationToken))
        {
            await MakeAsync(DumpKinds.Manual, cancellationToken);
        }
    }

    /// <summary>Makes the daily dump when it is due.</summary>
    public async Task<BackupOutcome> LookAsync(CancellationToken cancellationToken) =>
        TakeTurn() ? await MakeAsync(DumpKinds.Daily, cancellationToken) : BackupOutcome.Busy;

    /// <summary>
    /// Whether the daily dump has not been made for two days, without a failure that says why: the job hangs, say. Counted from
    /// the start of the app at the earliest, as a server that was off for a week makes one a minute after it starts.
    /// </summary>
    public bool IsOverdue(IReadOnlyList<DumpFile> dumps)
    {
        var now = time.GetUtcNow();
        var last = dumps.Where(d => d.Kind == DumpKinds.Daily && d.At <= now).Select(d => d.At).Append(new DateTimeOffset(Volatile.Read(ref _countFrom), TimeSpan.Zero)).Max();
        return options.Daily && now - last > OverdueAfter;
    }

    private bool TakeTurn() => Interlocked.CompareExchange(ref _running, 1, 0) == 0;

    /// <summary>With the turn taken, which it gives back.</summary>
    private async Task<BackupOutcome> MakeAsync(string kind, CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await DumpAsync(kind, cancellationToken);
            if (outcome == BackupOutcome.Made)
            {
                // Only once there is a new one do the oldest go; when they cannot, there is still a new one.
                Prune(kind);
            }

            return outcome;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    /// <summary>Nothing but the app's end gets out of here as an exception.</summary>
    private async Task<BackupOutcome> DumpAsync(string kind, CancellationToken cancellationToken)
    {
        try
        {
            var now = time.GetUtcNow();
            var dumps = folder.List();
            // One from the future, made while the clock was wrong, does not count: there would be none until then.
            if (kind == DumpKinds.Daily && dumps.Any(d => d.Kind == DumpKinds.Daily && d.At <= now && now - d.At < options.Every))
            {
                return BackupOutcome.NotDue;
            }

            // An app that was started before its database was restored has an empty one. A dump of that would be the newest, the
            // one a restore takes, and after a week of them the good ones would be gone.
            if (kind == DumpKinds.Daily && !await source.HasAccountsAsync(cancellationToken))
            {
                Volatile.Write(ref _countFrom, now.UtcTicks);
                return BackupOutcome.NothingToKeep;
            }

            // Without a dump to go by, the size of the database: a dump is compressed and has no indexes, so it is smaller.
            var needed = DumpFolder.RoomForNext(dumps) ?? await source.SizeAsync(cancellationToken);
            if (disks.Of(folder.Path) is { } room && room.Free < needed)
            {
                // More than what is kept is only there when fewer are kept than before: that is how someone makes room.
                Prune(DumpKinds.Daily);
                Prune(DumpKinds.Manual);
                room = disks.Of(folder.Path) ?? room;
                if (room.Free < needed)
                {
                    Failed(BackupFailureReasons.NoRoom);
                    logger.LogError("No {Kind} dump of the database: the disk has {Free} bytes free, and it should have {Needed}", kind, room.Free, needed);
                    return BackupOutcome.Failed;
                }
            }

            var watch = Stopwatch.StartNew();
            var path = await backup.BackupAsync(
                configuration.GetConnectionString(DataServiceCollectionExtensions.ConnectionStringName)!, folder.Path, kind, cancellationToken);
            _failure = null;
            logger.LogInformation(
                "Made a {Kind} dump of the database: {File}, in {Seconds:0.0} s", kind, Path.GetFileName(path), watch.Elapsed.TotalSeconds);
            return BackupOutcome.Made;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (BackupFailedException ex)
        {
            // Without the exception: its message has the words of pg_dump, which can quote what is in the database.
            var reason = ex.ToolMissing ? BackupFailureReasons.ToolMissing : BackupFailureReasons.DumpFailed;
            Failed(reason);
            logger.LogError("No {Kind} dump of the database ({Reason}, exit code {ExitCode})", kind, reason, ex.ExitCode);
            return BackupOutcome.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failed(BackupFailureReasons.Folder);
            logger.LogError(ex, "No {Kind} dump of the database: the folder of the dumps cannot be used", kind);
            return BackupOutcome.Failed;
        }
        catch (Exception ex)
        {
            Failed(BackupFailureReasons.DumpFailed);
            logger.LogError(ex, "No {Kind} dump of the database", kind);
            return BackupOutcome.Failed;
        }

        void Failed(string reason) => _failure = new BackupFailure(reason, time.GetUtcNow());
    }

    private void Prune(string kind)
    {
        try
        {
            if (folder.Prune(kind, options.Keep) is > 0 and var removed)
            {
                logger.LogInformation("Removed {Count} old {Kind} dump(s)", removed, kind);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove an old {Kind} dump", kind);
        }
    }
}
