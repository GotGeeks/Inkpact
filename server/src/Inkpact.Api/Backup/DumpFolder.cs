using System.Globalization;
using System.Text.RegularExpressions;
using Inkpact.Data.Upgrade;
using Microsoft.Extensions.Options;

namespace Inkpact.Api.Backup;

public static class DumpKinds
{
    /// <summary>Made by the app every day.</summary>
    public const string Daily = "daily";

    /// <summary>Made because the administrator asked for one.</summary>
    public const string Manual = "manual";

    /// <summary>Made before a migration (run 1.13). Never removed by the app.</summary>
    public const string Migration = "migration";
}

/// <summary>A finished dump. The time is the one in its name: a copy of the folder that was put back has new times on the files.</summary>
public sealed record DumpFile(string Name, DateTimeOffset At, string Kind, long Bytes);

/// <summary>
/// The dumps on the data volume (run 2.9). Only a file with exactly the name of a dump is one, and only the daily ones and those
/// made by hand are ever removed: whatever else someone keeps in the folder stays.
/// </summary>
public sealed partial class DumpFolder(IOptions<DatabaseOptions> database, TimeProvider time)
{
    public string Path => database.Value.BackupDirectory;

    /// <summary>The dumps, the newest first; none when there is no folder yet. Throws when the folder cannot be read.</summary>
    public IReadOnlyList<DumpFile> List()
    {
        var folder = new DirectoryInfo(Path);
        if (!folder.Exists)
        {
            return [];
        }

        var dumps = new List<DumpFile>();
        foreach (var file in folder.EnumerateFiles("inkpact-*.dump"))
        {
            if (Read(file.Name) is not { } read)
            {
                continue;
            }

            try
            {
                dumps.Add(new DumpFile(file.Name, read.At, read.Kind, file.Length));
            }
            catch (FileNotFoundException)
            {
                // Removed since the folder was read.
            }
        }

        return [.. dumps.OrderByDescending(d => d.At).ThenBy(d => d.Name, StringComparer.Ordinal)];
    }

    /// <summary>As <see cref="List"/>, or null when the folder cannot be read.</summary>
    public IReadOnlyList<DumpFile>? TryList()
    {
        try
        {
            return List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The room the next dump should find: twice the newest one, whatever made that, so that a disk is never filled by it. Null
    /// when there is none to go by.
    /// </summary>
    public static long? RoomForNext(IReadOnlyList<DumpFile> dumps) => dumps is [var newest, ..] ? newest.Bytes * 2 : null;

    /// <summary>
    /// Removes the oldest of a kind, all but the newest <paramref name="keep"/>, and answers how many. A dump from the future, made
    /// while the clock was wrong, counts as the oldest: it must not push out the one that was just made.
    /// </summary>
    public int Prune(string kind, int keep)
    {
        if (keep <= 0 || kind is not (DumpKinds.Daily or DumpKinds.Manual))
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var old = List().Where(d => d.Kind == kind)
            .OrderBy(d => d.At > now)
            .ThenByDescending(d => d.At)
            .Skip(keep)
            .ToList();
        foreach (var dump in old)
        {
            File.Delete(System.IO.Path.Combine(Path, dump.Name));
        }

        return old.Count;
    }

    private static (DateTimeOffset At, string Kind)? Read(string name)
    {
        var match = DumpName().Match(name);
        if (!match.Success
            || !DateTimeOffset.TryParseExact(
                match.Groups["at"].ValueSpan, PgDumpBackup.TimeFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at))
        {
            return null;
        }

        var label = match.Groups["label"].Value;
        return (at, label is DumpKinds.Daily or DumpKinds.Manual ? label : DumpKinds.Migration);
    }

    [GeneratedRegex(@"\Ainkpact-(?<at>[0-9]{8}T[0-9]{6}Z)-(?<label>daily|manual|before-.+)\.dump\z", RegexOptions.CultureInvariant)]
    private static partial Regex DumpName();
}
