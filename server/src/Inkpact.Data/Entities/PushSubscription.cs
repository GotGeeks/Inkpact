namespace Inkpact.Data.Entities;

/// <summary>
/// A device that takes reminders (run 2.6): the browser's web push subscription, stored for the session that made it, so
/// every way a session ends (signing out, a remote sign-out, a password change, expiry) also stops that device's reminders.
/// One per session; an endpoint is unique, so a browser that signs in as someone else moves its subscription along.
/// </summary>
public class PushSubscription
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    /// <summary>The session that made it; deleted with it.</summary>
    public string SessionId { get; set; } = "";

    /// <summary>
    /// The push service's address for this browser. A secret: whoever holds it (and the keys) can send to the device, so it is
    /// never logged or shown.
    /// </summary>
    public string Endpoint { get; set; } = "";

    /// <summary>The browser's P-256 public key, uncompressed (65 bytes), for the message's encryption (RFC 8291).</summary>
    public byte[] P256dh { get; set; } = [];

    /// <summary>The browser's authentication secret (16 bytes).</summary>
    public byte[] Auth { get; set; } = [];

    /// <summary>The app's language on that device when reminders were turned on, for the notification's words.</summary>
    public string Locale { get; set; } = "";

    /// <summary>The origin the subscription was made from (scheme and host): the VAPID subject when none is configured.</summary>
    public string Origin { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When a push service last took a message for it; null: never yet.</summary>
    public DateTimeOffset? LastDeliveredAt { get; set; }
}
