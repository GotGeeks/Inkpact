namespace Inkpact.Data.Entities;

/// <summary>What a <see cref="PageActivity"/> says happened: stored and sent to the client by these names.</summary>
public static class PageActivityKinds
{
    public const string TodoOn = "todo_on";

    /// <summary>No longer a to-do: its tick and its due date went with it.</summary>
    public const string TodoOff = "todo_off";

    public const string Completed = "completed";
    public const string Reopened = "reopened";
    public const string DueSet = "due_set";
    public const string DueCleared = "due_cleared";

    /// <summary>To another parent. A new order under the same one is not recorded.</summary>
    public const string Moved = "moved";

    public const string IconSet = "icon_set";
    public const string IconRemoved = "icon_removed";

    public const string TagAdded = "tag_added";
    public const string TagRemoved = "tag_removed";
    public const string Trashed = "trashed";
    public const string Restored = "restored";
}

/// <summary>
/// A change of a page outside its text (run 2.7b): what happened, who did it and when. Written in the change's own
/// transaction, and only for a change that did something. Kept until the end of the history's last window.
/// </summary>
public class PageActivity
{
    /// <summary>Made like a version's id, so that one cursor goes through both.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PageId { get; set; }

    /// <summary>Who did it. Cleared when the user is deleted.</summary>
    public Guid? UserId { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>One of <see cref="PageActivityKinds"/>.</summary>
    public string Kind { get; set; } = "";

    /// <summary>A re-import did it, started by <see cref="UserId"/>.</summary>
    public bool ByImport { get; set; }

    /// <summary>For a move and a restore: the parent before it (null: the top level). Not a foreign key: that page can be gone.</summary>
    public Guid? FromParentId { get; set; }

    /// <summary>For a move and a restore: the parent after it.</summary>
    public Guid? ToParentId { get; set; }

    /// <summary>For a tag: its name as it was then.</summary>
    public string? TagName { get; set; }

    /// <summary>For an icon that was set.</summary>
    public string? Icon { get; set; }

    /// <summary>For a due date that was set.</summary>
    public DateTimeOffset? DueAt { get; set; }
}
