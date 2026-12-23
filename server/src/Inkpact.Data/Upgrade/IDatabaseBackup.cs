namespace Inkpact.Data.Upgrade;

public interface IDatabaseBackup
{
    /// <summary>
    /// Writes a dump of the database, <c>inkpact-(time)-(label).dump</c>, and returns the path of the file. The file has that
    /// name only once it is complete. Throws <see cref="BackupFailedException"/>, or what the file system throws. One at a time:
    /// it removes what an earlier one left unfinished.
    /// </summary>
    Task<string> BackupAsync(string connectionString, string directory, string label, CancellationToken cancellationToken);
}
