using Inkpact.Api.Attachments;
using Inkpact.Data.Upgrade;
using Microsoft.Extensions.Options;

namespace Inkpact.Api.Admin;

/// <summary>The room on a disk, in bytes: what the app may still write, and how large the disk is.</summary>
public sealed record DiskRoom(long Free, long Total)
{
    private const long LowBytes = 2L * 1024 * 1024 * 1024;
    private const int LowPercent = 10;

    /// <summary>Whether the administrator should make room: less than a tenth is free, or less than 2 GB.</summary>
    public bool IsLow() => Free < LowBytes || (decimal)Free * 100 < (decimal)Total * LowPercent;
}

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

/// <summary>
/// What the administrator's page tells of the folders the app writes to (run 2.9). Files and dumps are under <c>/data</c> in the
/// image, and each can have a volume of its own.
/// </summary>
public sealed class ServerFolders(AttachmentOptions attachments, IOptions<DatabaseOptions> database, IDiskSpace disks)
{
    /// <summary>The disk the files and the dumps are on; with a disk for each, one that is low, and else the one with the least room.</summary>
    public DiskRoom? Disk() =>
        new[] { disks.Of(attachments.Directory), disks.Of(database.Value.BackupDirectory) }
            .Where(room => room is not null)
            .OrderByDescending(room => room!.IsLow())
            .ThenBy(room => room!.Free)
            .FirstOrDefault();

    /// <summary>What the dumps take together; 0 when there is no folder yet, null when it cannot be read.</summary>
    public long? DumpBytes()
    {
        try
        {
            var folder = new DirectoryInfo(database.Value.BackupDirectory);
            return folder.Exists ? folder.EnumerateFiles("inkpact-*.dump").Sum(file => file.Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
