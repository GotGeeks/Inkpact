namespace Inkpact.Data.Entities;

/// <summary>
/// A person's wish to be reminded of a to-do at its due date (run 2.6): one per person per page at most. Setting a due date
/// makes one for whoever sets it (the Joplin import for whoever imports), the bell turns it on and off, and moving the due
/// date moves it and sets it to go off again. The reminder job sends it once when its time comes, as web push and by mail (run 2.10),
/// each with a state of its own; one set for a time already past is stored as delivered, so it never goes off late.
/// </summary>
public class Reminder
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PageId { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset RemindAt { get; set; }

    /// <summary>Null until web push is done with it: sent, given up, or nothing to send.</summary>
    public DateTimeOffset? DeliveredAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Tries that no push service took, for want of a connection or an answer (run 2.6).</summary>
    public int Attempts { get; set; }

    /// <summary>
    /// Not before then: the next try after a failed one, or the end of the lease of the round that is sending it now.
    /// Null: when its time comes.
    /// </summary>
    public DateTimeOffset? NextAttemptAt { get; set; }

    /// <summary>
    /// As <see cref="DeliveredAt"/>, for mail (run 2.10). Stays null for someone who does not want them by mail: whether they do is
    /// asked when its time comes.
    /// </summary>
    public DateTimeOffset? MailDeliveredAt { get; set; }

    /// <summary>As <see cref="Attempts"/>, for mail.</summary>
    public int MailAttempts { get; set; }

    /// <summary>As <see cref="NextAttemptAt"/>, for mail.</summary>
    public DateTimeOffset? MailNextAttemptAt { get; set; }
}
