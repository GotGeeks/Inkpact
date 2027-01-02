using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Inkpact.Data;

/// <summary>What of a workspace changed. The values of the lists are those of the message that tells of them (ListsChanged).</summary>
[Flags]
public enum WorkspaceParts
{
    /// <summary>The tags of a page, or the name of a tag.</summary>
    Tags = 1,

    /// <summary>The pages a person starred, which only that person sees.</summary>
    Favorites = 2,

    /// <summary>Who may see what: a share, a link, a member or a role. What someone sees of the tree can change with it.</summary>
    Sharing = 4,

    /// <summary>The page tree, which has a version and a message of its own.</summary>
    Tree = 8,
}

/// <summary>A change that was committed; with <paramref name="UserId"/>, one that only this person sees.</summary>
public readonly record struct WorkspaceChange(Guid WorkspaceId, WorkspaceParts Part, Guid? UserId = null);

/// <summary>
/// Tells when a change to something of a workspace that people have on a screen is committed (its page tree, tags, shares, a
/// person's favorites), so that it can be announced to them. Whoever changes it calls <see cref="Note"/> inside the
/// transaction, and <see cref="Committed"/> says it once that transaction is committed: never before, when a reader would
/// still find the old state, and not when it is rolled back. A change of the tree is noted by what raises the tree version, so
/// that none can forget to announce itself.
/// </summary>
public sealed class WorkspaceChanges : DbTransactionInterceptor
{
    private static readonly ConditionalWeakTable<DbContext, HashSet<WorkspaceChange>> Noted = [];

    /// <summary>Something changed. Called on the thread that committed: it must be quick and must not throw.</summary>
    public event Action<WorkspaceChange>? Committed;

    /// <summary>
    /// The transaction that is open on the context changes this part of the workspace; with <paramref name="userId"/>, only for
    /// this person. What is noted without a transaction is never announced, hence the exception.
    /// </summary>
    public static void Note(DbContext db, Guid workspaceId, WorkspaceParts part, Guid? userId = null)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A change is announced when its transaction commits, and there is none.");
        }

        Noted.GetOrCreateValue(db).Add(new WorkspaceChange(workspaceId, part, userId));
    }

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

    // A commit whose answer was lost may have been done: announcing a change that is not there costs one read.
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
        if (db is null || !Noted.TryGetValue(db, out var changes))
        {
            return;
        }

        Noted.Remove(db);
        foreach (var change in changes)
        {
            Committed?.Invoke(change);
        }
    }
}
