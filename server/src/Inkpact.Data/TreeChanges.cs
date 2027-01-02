using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Inkpact.Data;

/// <summary>
/// Tells when a change to a workspace's page tree is committed, so that it can be announced to everyone who has the tree on a
/// screen. What raises the tree version calls <see cref="Note"/> inside its transaction, and <see cref="Committed"/> says the
/// workspace once that transaction is committed: never before, when a reader would still find the old tree, and not when it is
/// rolled back. It hangs on the transaction and not on each caller, so that no change can forget to announce itself.
/// </summary>
public sealed class TreeChanges : DbTransactionInterceptor
{
    private static readonly ConditionalWeakTable<DbContext, HashSet<Guid>> Noted = [];

    /// <summary>A workspace's tree changed. Called on the thread that committed: it must be quick and must not throw.</summary>
    public event Action<Guid>? Committed;

    /// <summary>The context's transaction changes this workspace's tree.</summary>
    public static void Note(DbContext db, Guid workspaceId) => Noted.GetOrCreateValue(db).Add(workspaceId);

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Forget(eventData.Context);
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        // What an earlier transaction of this context noted and never committed.
        Forget(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Announce(eventData.Context);

    public override Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Announce(eventData.Context);
        return Task.CompletedTask;
    }

    // A commit whose answer was lost may have been done: announcing a change that is not there costs one read of the tree.
    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => Announce(eventData.Context);

    public override Task TransactionFailedAsync(
        DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Announce(eventData.Context);
        return Task.CompletedTask;
    }

    private static void Forget(DbContext? db)
    {
        if (db is not null)
        {
            Noted.Remove(db);
        }
    }

    private void Announce(DbContext? db)
    {
        if (db is null || !Noted.TryGetValue(db, out var workspaces))
        {
            return;
        }

        Noted.Remove(db);
        foreach (var workspaceId in workspaces)
        {
            Committed?.Invoke(workspaceId);
        }
    }
}
