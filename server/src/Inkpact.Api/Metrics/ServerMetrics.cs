using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Mail;
using Inkpact.Api.Reminders;

namespace Inkpact.Api.Metrics;

/// <summary>
/// What the server counts about itself (run 2.10, decision 5): a small fixed list, in memory, for <c>GET /metrics</c>. The parts of the
/// app write to it as they work; reading it asks nobody anything.
/// </summary>
public sealed class ServerMetrics(MetricsOptions options)
{
    /// <summary>What kind of address a request was for. A route has names in it and no ids, but there are more than a hundred.</summary>
    public static class Areas
    {
        /// <summary>Searching: it has a target of its own.</summary>
        public const string Search = "search";

        /// <summary>Attachments, imports and exports: as slow as they are large.</summary>
        public const string Files = "files";

        /// <summary>The rest of the API.</summary>
        public const string Api = "api";

        /// <summary>The app's own pages and scripts, and addresses that do not exist.</summary>
        public const string Web = "web";

        public static readonly IReadOnlyList<string> All = [Search, Files, Api, Web];

        /// <param name="route">The pattern of the endpoint, such as <c>/api/pages/{pageId}</c>; null for a file of the app, or for nothing.</param>
        public static string Of(string? route) =>
            route is null || !route.StartsWith("/api/", StringComparison.Ordinal) ? Web
            : route.EndsWith("/search", StringComparison.Ordinal) ? Search
            : route.Contains("/attachments", StringComparison.Ordinal) || route.Contains("/imports", StringComparison.Ordinal)
                || route.Contains("/export", StringComparison.Ordinal) ? Files
            : Api;
    }

    private const string SentWord = "sent";
    private const string NotSentWord = "not_sent";
    private const string TryAgainWord = "try_again";
    private const string GivenUpWord = "given_up";
    private const string RefusedWord = "refused";
    private const string UnavailableWord = "unavailable";

    /// <summary>Whether anyone can read this. Only for what costs something to find out: counting itself costs next to nothing.</summary>
    public bool Enabled => options.Enabled;

    public Family<Histogram> Requests { get; } = new(
        "inkpact_http_request_duration_seconds", "How long requests took, by what they were for and the kind of answer. Without the sync connections, the health checks and this page.",
        ("area", "status"), Areas.All, ["2xx", "3xx", "4xx", "5xx"]);

    public Family<Histogram> PageOpens { get; } = new(
        "inkpact_page_open_duration_seconds", "From a client asking for a page's content until the answer was on its way.");

    public Family<Histogram> UpdatesStored { get; } = new(
        "inkpact_sync_update_duration_seconds", "From a change's arrival until it was stored and on its way to the others who have the page open.");

    public Family<Counter> Compactions { get; } = new(
        "inkpact_compactions_total", "Compactions of a page, by how they ended.", "outcome", Enum.GetValues<CompactionResult>().Select(WordOf));

    public Family<Histogram> CompactionTime { get; } = new(
        "inkpact_compaction_duration_seconds", "How long the compactions took that folded something.");

    public Family<Histogram> SidecarCalls { get; } = new(
        "inkpact_sidecar_call_duration_seconds", "How long the Yjs sidecar took to answer or to fail, with the wait for the calls before it.",
        "operation", Enum.GetValues<SidecarOp>().Where(op => op != SidecarOp.Ping).Select(WordOf));

    public Family<Counter> SidecarFailures { get; } = new(
        "inkpact_sidecar_calls_failed_total", "Calls the Yjs sidecar refused, or did not answer (unavailable).", "reason", [RefusedWord, UnavailableWord]);

    public Family<Counter> Reminders { get; } = new(
        "inkpact_reminders_total", "Reminders whose time had come, by how they went out and what became of each try.",
        ("way", "outcome"), ReminderWays.All, [SentWord, NotSentWord, TryAgainWord, GivenUpWord]);

    public Family<Counter> Mails { get; } = new(
        "inkpact_mails_total", "Tries to hand a mail to the mail server: sent, or why not.", "outcome", [SentWord, .. MailFailureReasons.All]);

    public Family<Histogram> DatabaseCommands { get; } = new(
        "inkpact_db_command_duration_seconds", "How long the database took for a command.");

    public Family<Counter> DatabaseFailures { get; } = new(
        "inkpact_db_commands_failed_total", "Commands the database refused or did not finish.");

    public Family<Counter> DatabaseTimeouts { get; } = new(
        "inkpact_db_connection_timeouts_total", "Times that no database connection came free in time.");

    /// <summary>
    /// The changes that no compaction has folded yet, as the compaction job last counted them; null when it does not run, or could not.
    /// </summary>
    public long? UpdatesWaiting
    {
        get => Volatile.Read(ref _updatesWaiting) is >= 0 and var count ? count : null;
        set => Volatile.Write(ref _updatesWaiting, value ?? -1);
    }

    private long _updatesWaiting = -1;

    /// <summary>One request that was answered. A sync connection is none: it stays open for hours, and has status 101.</summary>
    internal void Request(string? route, int status, double seconds) =>
        Requests.Of(Areas.Of(route), status is >= 200 and < 600 ? $"{status / 100}xx" : "")?.Observe(seconds);

    internal void PageOpened(long started) => PageOpens.Of()!.ObserveSince(started);

    internal void UpdateStored(long arrived) => UpdatesStored.Of()!.ObserveSince(arrived);

    internal void Compaction(CompactionResult result, long started)
    {
        Compactions.Of(WordOf(result))?.Add();
        if (result == CompactionResult.Compacted)
        {
            CompactionTime.Of()!.ObserveSince(started);
        }
    }

    internal void SidecarCall(SidecarOp op, long started) => SidecarCalls.Of(WordOf(op))?.ObserveSince(started);

    internal void SidecarRefused() => SidecarFailures.Of(RefusedWord)!.Add();

    internal void SidecarUnavailable() => SidecarFailures.Of(UnavailableWord)!.Add();

    internal void Reminder(string way, ReminderRound round)
    {
        Reminders.Of(way, SentWord)?.Add(round.Sent);
        Reminders.Of(way, NotSentWord)?.Add(round.NotSent);
        Reminders.Of(way, TryAgainWord)?.Add(round.ToTryAgain);
        Reminders.Of(way, GivenUpWord)?.Add(round.GivenUp);
    }

    internal void Mail(MailResult result) => Mails.Of(result.Reason ?? SentWord)?.Add();

    // Written out, so that a new one is a decision and not whatever its name happens to be.
    private static string WordOf(CompactionResult result) => result switch
    {
        CompactionResult.Compacted => "compacted",
        CompactionResult.Skipped => "skipped",
        CompactionResult.NothingToDo => "nothing_to_do",
        CompactionResult.Unavailable => UnavailableWord,
        CompactionResult.Failed => "failed",
        CompactionResult.Refused => RefusedWord,
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
    };

    private static string WordOf(SidecarOp op) => op switch
    {
        SidecarOp.Diff => "diff",
        SidecarOp.Compact => "compact",
        SidecarOp.Fingerprint => "fingerprint",
        SidecarOp.Build => "build",
        SidecarOp.Replace => "replace",
        SidecarOp.Read => "read",
        SidecarOp.Links => "links",
        SidecarOp.Effects => "effects",
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
    };
}
