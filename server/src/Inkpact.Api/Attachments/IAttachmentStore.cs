namespace Inkpact.Api.Attachments;

/// <summary>
/// The SHA-256 of a stored file, as lower-case hex, its size, and its first bytes (up to <see cref="HeadLength"/>), so
/// the type can be told without reading the file again.
/// </summary>
public sealed record StoredFile(string Sha256, long Size)
{
    public const int HeadLength = 16;

    public byte[] Head { get; init; } = [];

    // The head follows from the content, as the hash does: the same hash is the same file.
    public bool Equals(StoredFile? other) => other is not null && Sha256 == other.Sha256 && Size == other.Size;

    public override int GetHashCode() => HashCode.Combine(Sha256, Size);
}

/// <summary>A file was larger than the limit it was stored with. Nothing of it is kept.</summary>
public sealed class FileTooLargeException(long maxSize) : Exception($"The file is larger than {maxSize} bytes.")
{
    public long MaxSize { get; } = maxSize;
}

/// <summary>A file that arrived whole and has no place yet. Disposing it drops what was not kept.</summary>
public abstract class ReceivedFile(StoredFile file) : IDisposable
{
    public StoredFile File { get; } = file;

    public abstract void Dispose();
}

/// <summary>A file in the store, and when it was last added (<see cref="IAttachmentStore.KeepAsync"/>).</summary>
public sealed record FileInStore(string Sha256, long Size, DateTimeOffset AddedAt);

/// <summary>
/// Where the bytes of attachments live, addressed by their SHA-256: the same content is stored once, however often it
/// is added. A local directory in phase 1A; an S3-compatible store can replace it without changing any caller. Files are added and
/// removed through <see cref="StoredFiles"/> only, which keeps the two from meeting.
/// </summary>
public interface IAttachmentStore
{
    /// <summary>
    /// Reads the stream to its end, without storing it under its hash yet. Throws <see cref="FileTooLargeException"/> as soon as
    /// more than <paramref name="maxSize"/> bytes arrive.
    /// </summary>
    Task<ReceivedFile> ReceiveAsync(Stream content, long maxSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the file, unless one with that content is already there: then that one counts as added now. An empty file is not
    /// stored (nothing could refer to it).
    /// </summary>
    Task KeepAsync(ReceivedFile received, CancellationToken cancellationToken = default);

    /// <summary>The stored file, or null when there is none with that hash.</summary>
    Task<Stream?> OpenReadAsync(string sha256, CancellationToken cancellationToken = default);

    /// <summary>Removes the file with this hash; nothing happens when there is none. Throws when it cannot be removed.</summary>
    Task RemoveAsync(string sha256, CancellationToken cancellationToken = default);

    /// <summary>Every file in the store. What is there and is not one of ours is left out.</summary>
    IEnumerable<FileInStore> List();
}
