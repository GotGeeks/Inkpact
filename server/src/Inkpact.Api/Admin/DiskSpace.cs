using Inkpact.Api.Attachments;
using Inkpact.Api.Backup;

namespace Inkpact.Api.Admin;

/// <summary>The room on a disk, in bytes: what the app may still write, and how large the disk is.</summary>
public sealed record DiskRoom(long Free, long Total);

public interface IDiskSpace
{
    /// <summary>The disk this folder is on, or null when the system does not say.</summary>
    DiskRoom? Of(string folder);
}

public sealed class DiskSpace : IDiskSpace
{
    public DiskRoom? Of(string folder)
    {
        try
        {
            // A folder that was not made yet will be on the disk of the one above it.
            var existing = new DirectoryInfo(Path.GetFullPath(folder));
            while (!existing.Exists && existing.Parent is { } parent)
            {
                existing = parent;
            }

            // On Linux any path names the file system it is on, so a volume mounted for one folder is seen as itself.
            var disk = new DriveInfo(existing.FullName);
            return disk.TotalSize > 0 ? new DiskRoom(disk.AvailableFreeSpace, disk.TotalSize) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>A disk with too little room, and how much should be free on it.</summary>
public sealed record LowDisk(DiskRoom Disk, long Needed);

/// <summary>
/// What the administrator's page tells of the folders the app writes to (run 2.9). Files and dumps are under <c>/data</c> in the
/// image, and each can have a volume of its own.
/// </summary>
public sealed class ServerFolders(AttachmentOptions attachments, DumpFolder dumps, IDiskSpace disks)
{
    /// <summary>
    /// What should be free on any disk the app writes to: enough for the files and imports of a while. More is asked only of the
    /// disk the dumps are on, when they are large. Never a part of the disk's size: a tenth of a large disk is plenty of room, and
    /// a warning that is always there is not read.
    /// </summary>
    internal const long LowBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>The disk the files and the dumps are on; with a disk for each, one that is low, and else the one with the least room.</summary>
    public DiskRoom? Disk() => First()?.Disk;

    /// <summary>That disk when it has too little room: less than <see cref="LowBytes"/>, or no room for the next dump.</summary>
    public LowDisk? Low() => First() is { } first && IsLow(first) ? first : null;

    /// <summary>What the dumps take together; 0 when there is no folder yet, null when it cannot be read.</summary>
    public long? DumpBytes() => dumps.TryList()?.Sum(d => d.Bytes);

    private static bool IsLow(LowDisk disk) => disk.Disk.Free < disk.Needed;

    private LowDisk? First()
    {
        // The same number the dump itself goes by, so that the warning is there before or when a dump is not made.
        var forDump = Math.Max(LowBytes, DumpFolder.RoomForNext(dumps.TryList() ?? []) ?? 0);
        return new[] { (Folder: attachments.Directory, Needed: LowBytes), (Folder: dumps.Path, Needed: forDump) }
            .Select(f => disks.Of(f.Folder) is { } room ? new LowDisk(room, f.Needed) : null)
            .OfType<LowDisk>()
            .OrderByDescending(IsLow)
            .ThenBy(d => d.Disk.Free)
            .ThenByDescending(d => d.Needed)
            .FirstOrDefault();
    }
}
