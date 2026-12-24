using System.Text.Json.Serialization;
using Inkpact.Api.Auth;
using Inkpact.Api.Backup;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Mail;
using Inkpact.Api.Permissions;
using Inkpact.Api.Versions;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Admin;

/// <summary>A page whose compaction fails: how many times in a row, and since when.</summary>
public sealed record StuckPage(PageRef Page, WorkspaceRef Workspace, int Times, DateTimeOffset Since);

/// <summary>Something the administrator should look at: a code the client has a text for, and the numbers that go with it.</summary>
public sealed record Attention(
    string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DiskRoom? Disk = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Needed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Count = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<StuckPage>? Pages = null);

public static class AttentionCodes
{
    /// <summary>The last dump of the database was not made (<c>reason</c>, one of <see cref="BackupFailureReasons"/>).</summary>
    public const string BackupFailed = "backup_failed";

    /// <summary>There has been no daily dump for two days, and nothing said why.</summary>
    public const string BackupOverdue = "backup_overdue";

    /// <summary>Little room on the disk with the files and the dumps (<c>disk</c>, and how much should be free in <c>needed</c>).</summary>
    public const string DiskLow = "disk_low";

    /// <summary>The Yjs sidecar is not there: compaction, history, search text and imports wait.</summary>
    public const string SidecarUnavailable = "sidecar_unavailable";

    /// <summary>Compaction refused changes in the last 30 days (<c>count</c>).</summary>
    public const string ChangesRefused = "changes_refused";

    /// <summary>Pages whose compaction fails (<c>count</c>, and the first of them in <c>pages</c>).</summary>
    public const string CompactionFailing = "compaction_failing";

    /// <summary>The last mail did not go out (<c>reason</c>, one of <see cref="MailFailureReasons"/>).</summary>
    public const string MailFailed = "mail_failed";
}

/// <param name="Version">The version that runs.</param>
/// <param name="Development">Whether that is no release.</param>
/// <param name="Update">A newer release, when there is one.</param>
/// <param name="Attention">What should be looked at.</param>
/// <param name="Mail">Whether a mail server is set (run 2.10).</param>
public sealed record ServerStatus(string Version, bool Development, AvailableUpdate? Update, IReadOnlyList<Attention> Attention, bool Mail);

/// <summary>How the server is doing, for the administrator (run 2.9). The menu asks it too, so it reads little.</summary>
public static class StatusEndpoints
{
    internal const int MaxStuckPages = 20;
    internal static readonly TimeSpan RefusedWithin = TimeSpan.FromDays(30);

    public static IEndpointRouteBuilder MapStatusEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/admin/status", Status).RequireAuthorization(Policies.Admin);
        return app;
    }

    private static async Task<IResult> Status(
        HttpContext http, InkpactDbContext db, IPermissionService permissions, AppVersion version, UpdateCheck updates, YjsSidecar sidecar,
        CompactionFailures failures, ServerFolders folders, DatabaseBackups backups, DumpFolder dumps, BackupOptions backupOptions, MailOptions mail, MailHealth mailHealth,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var attention = new List<Attention>();
        if (backupOptions.Daily && backups.Failure is { } failure)
        {
            attention.Add(new Attention(AttentionCodes.BackupFailed, Reason: failure.Reason));
        }
        else if (backups.IsOverdue(dumps.TryList() ?? []))
        {
            attention.Add(new Attention(AttentionCodes.BackupOverdue));
        }

        if (folders.Low() is { } low)
        {
            attention.Add(new Attention(AttentionCodes.DiskLow, Disk: low.Disk, Needed: low.Needed));
        }

        if (!sidecar.IsReady)
        {
            attention.Add(new Attention(AttentionCodes.SidecarUnavailable));
        }

        if (mailHealth.Failure is { } mailFailure)
        {
            attention.Add(new Attention(AttentionCodes.MailFailed, Reason: mailFailure));
        }

        var since = time.GetUtcNow() - RefusedWithin;
        if (await db.ArchivedPageUpdates.CountAsync(a => a.RefusedAt != null && a.RefusedAt >= since, cancellationToken) is > 0 and var refused)
        {
            attention.Add(new Attention(AttentionCodes.ChangesRefused, Count: refused));
        }

        if (failures.Current is { Count: > 0 } failing)
        {
            var names = await SeenNames.LoadAsync(db, permissions, http.UserId(), [], failing.Select(p => p.PageId), cancellationToken);
            // Without a page that was deleted for good since: nothing compacts it again, so nothing takes it off the list.
            var there = failing.Where(p => names.Page(p.PageId) is not null).ToList();
            if (there.Count > 0)
            {
                attention.Add(new Attention(
                    AttentionCodes.CompactionFailing,
                    Count: there.Count,
                    Pages: [.. there.Take(MaxStuckPages).Select(p => new StuckPage(names.Page(p.PageId)!, names.WorkspaceOf(p.PageId)!, p.Times, p.Since))]));
            }
        }

        return Results.Ok(new ServerStatus(version.Text, version.Release.IsDevelopment, updates.Update, attention, mail.Enabled));
    }
}
