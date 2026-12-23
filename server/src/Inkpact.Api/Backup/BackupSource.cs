using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Backup;

/// <summary>What the daily dump wants to know of the database before it starts.</summary>
public interface IBackupSource
{
    /// <summary>Whether anyone has an account: until then there is nothing to keep.</summary>
    Task<bool> HasAccountsAsync(CancellationToken cancellationToken);

    Task<long> SizeAsync(CancellationToken cancellationToken);
}

public sealed class BackupSource(IDbContextFactory<InkpactDbContext> dbFactory) : IBackupSource
{
    public async Task<bool> HasAccountsAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Users.AnyAsync(cancellationToken);
    }

    public async Task<long> SizeAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.SqlQuery<long>($"""SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync(cancellationToken);
    }
}
