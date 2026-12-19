namespace Inkpact.Data.Entities;

/// <summary>
/// The server's VAPID key pair (run 2.6, RFC 8292), made on first use: one row, with <see cref="Id"/> 1. Browsers subscribe with
/// its public key, and every message to a push service is signed with its private key, so it lives in the database next to the
/// subscriptions it signs for: a restore brings back both together. Not encrypted: whoever reads the database already reads
/// every note and every subscription.
/// </summary>
public class PushKey
{
    public const int SingleId = 1;

    public int Id { get; set; } = SingleId;

    /// <summary>The P-256 public key, uncompressed (65 bytes): the browser's <c>applicationServerKey</c>.</summary>
    public byte[] PublicKey { get; set; } = [];

    /// <summary>The P-256 private key (32 bytes).</summary>
    public byte[] PrivateKey { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }
}
