using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.History;

/// <summary>
/// Records what changed on a page outside its text (run 2.7b), for whoever makes the change: a person through the tree and tag
/// services, or a re-import. The rows are added to the caller's context, so they are stored with the change or not at all.
/// </summary>
internal static class PageActivityLog
{
    /// <summary>
    /// Adds a row for each of these changes to one page, by one person at one moment; the caller saves. Nothing is added while
    /// the workspace keeps no history. The rows get times a microsecond apart (what Postgres keeps), so that they stay in this
    /// order.
    /// </summary>
    internal static async Task AddAsync(
        InkpactDbContext db, Guid workspaceId, Guid pageId, Guid? userId, DateTimeOffset at, IReadOnlyList<PageActivity> changes,
        CancellationToken cancellationToken, bool byImport = false)
    {
        if (changes.Count == 0
            || !await db.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => w.HistoryEnabled).SingleAsync(cancellationToken))
        {
            return;
        }

        for (var i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            change.PageId = pageId;
            change.UserId = userId;
            change.At = at.AddMicroseconds(i);
            change.ByImport = byImport;
        }

        db.PageActivities.AddRange(changes);
    }

    /// <summary>What a change of the to-do fields did.</summary>
    internal static List<PageActivity> Todo(
        bool wasTodo, DateTimeOffset? oldCompleted, DateTimeOffset? oldDue, bool isTodo, DateTimeOffset? completed, DateTimeOffset? due)
    {
        var changes = new List<PageActivity>();
        if (!isTodo)
        {
            if (wasTodo)
            {
                changes.Add(new PageActivity { Kind = PageActivityKinds.TodoOff });
            }

            return changes;
        }

        if (!wasTodo)
        {
            changes.Add(new PageActivity { Kind = PageActivityKinds.TodoOn });
        }

        if (due != oldDue)
        {
            changes.Add(due is null
                ? new PageActivity { Kind = PageActivityKinds.DueCleared }
                : new PageActivity { Kind = PageActivityKinds.DueSet, DueAt = due });
        }

        // A done to-do that is done at another moment (a re-import can say so) is still done.
        if (completed is null != oldCompleted is null)
        {
            changes.Add(new PageActivity { Kind = completed is null ? PageActivityKinds.Reopened : PageActivityKinds.Completed });
        }

        return changes;
    }

    internal static List<PageActivity> Moved(Guid? from, Guid? to) =>
        from == to ? [] : [new PageActivity { Kind = PageActivityKinds.Moved, FromParentId = from, ToParentId = to }];

    internal static List<PageActivity> Icon(string? from, string? to) =>
        from == to ? [] : [new PageActivity { Kind = to is null ? PageActivityKinds.IconRemoved : PageActivityKinds.IconSet, Icon = to }];

    /// <summary>Removed first, as the services write them; each by name.</summary>
    internal static List<PageActivity> Tags(IEnumerable<string> removed, IEnumerable<string> added) =>
    [
        .. removed.Order(StringComparer.OrdinalIgnoreCase).Select(name => new PageActivity { Kind = PageActivityKinds.TagRemoved, TagName = name }),
        .. added.Order(StringComparer.OrdinalIgnoreCase).Select(name => new PageActivity { Kind = PageActivityKinds.TagAdded, TagName = name }),
    ];
}
