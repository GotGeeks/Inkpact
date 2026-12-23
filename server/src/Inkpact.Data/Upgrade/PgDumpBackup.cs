using Npgsql;

namespace Inkpact.Data.Upgrade;

public class PgDumpBackup(IPgDumpRunner runner, TimeProvider timeProvider) : IDatabaseBackup
{
    /// <summary>The time in a dump's name, in UTC.</summary>
    public const string TimeFormat = "yyyyMMdd'T'HHmmss'Z'";

    /// <summary>What a dump has behind its name until it is complete.</summary>
    public const string UnfinishedSuffix = ".partial";

    public async Task<string> BackupAsync(
        string connectionString, string directory, string label, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        var request = new PgDumpRequest(
            connection.Host ?? "localhost",
            connection.Port,
            connection.Database ?? throw new BackupFailedException("The connection string has no database name."),
            connection.Username ?? throw new BackupFailedException("The connection string has no user name."),
            connection.Password,
            OutputPath: "")
        {
            Tls = TlsOf(connection),
        };

        Directory.CreateDirectory(directory);
        RemoveUnfinished(directory);
        var timestamp = timeProvider.GetUtcNow().ToString(TimeFormat, System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.GetFullPath(Path.Combine(directory, $"inkpact-{timestamp}-{label}.dump"));

        // Under another name until it is complete: when the app is killed halfway, nothing is left that looks like a good dump.
        var unfinished = path + UnfinishedSuffix;
        try
        {
            CreateForOwnerOnly(unfinished);
            await runner.RunAsync(request with { OutputPath = unfinished }, cancellationToken);
            if (!File.Exists(unfinished) || new FileInfo(unfinished).Length == 0)
            {
                throw new BackupFailedException($"pg_dump reported success but {unfinished} is missing or empty.");
            }

            File.Move(unfinished, path, overwrite: true);
        }
        catch
        {
            File.Delete(unfinished);
            throw;
        }

        return path;
    }

    /// <summary>Removes the dumps that were cut off, by a crash or a container that was stopped too hard.</summary>
    public static void RemoveUnfinished(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(directory, $"inkpact-*.dump{UnfinishedSuffix}"))
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// What the connection string says of TLS, for <c>pg_dump</c>: a dump is everything there is, and must not go over a connection
    /// that is checked less than the app's own. Nothing for the default, which is the same for both (<c>prefer</c>).
    /// </summary>
    private static Dictionary<string, string> TlsOf(NpgsqlConnectionStringBuilder connection)
    {
        var tls = new Dictionary<string, string>();
        var mode = connection.SslMode switch
        {
            SslMode.Disable => "disable",
            SslMode.Allow => "allow",
            SslMode.Require => "require",
            SslMode.VerifyCA => "verify-ca",
            SslMode.VerifyFull => "verify-full",
            _ => null,
        };
        if (mode is not null)
        {
            tls["PGSSLMODE"] = mode;
        }

        if (connection.RootCertificate is { Length: > 0 } root)
        {
            tls["PGSSLROOTCERT"] = root;
        }
        else if (connection.SslMode is SslMode.VerifyFull or SslMode.VerifyCA)
        {
            // Npgsql then trusts what the system trusts; libpq has a word for that, but takes it with verify-full only.
            tls["PGSSLROOTCERT"] = connection.SslMode == SslMode.VerifyFull ? "system" : "/etc/ssl/certs/ca-certificates.crt";
        }

        // A certificate without a key beside it is a PFX file, which libpq does not read.
        if (connection.SslCertificate is { Length: > 0 } certificate && connection.SslKey is { Length: > 0 } key)
        {
            tls["PGSSLCERT"] = certificate;
            tls["PGSSLKEY"] = key;
        }

        return tls;
    }

    /// <summary>A dump holds everyone's notes and password hashes. <c>pg_dump</c> writes into the file that is there and keeps its mode.</summary>
    private static void CreateForOwnerOnly(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        new FileStream(path, options).Dispose();
    }
}
