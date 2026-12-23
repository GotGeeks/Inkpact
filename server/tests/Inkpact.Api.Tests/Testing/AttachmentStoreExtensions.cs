using Inkpact.Api.Attachments;

namespace Inkpact.Api.Tests.Testing;

internal static class AttachmentStoreExtensions
{
    /// <summary>Stores the content without the list of the stored files: for tests of the store, and for files that are only read.</summary>
    public static async Task<StoredFile> PutAsync(this IAttachmentStore store, Stream content, long maxSize, CancellationToken cancellationToken = default)
    {
        using var received = await store.ReceiveAsync(content, maxSize, cancellationToken);
        await store.KeepAsync(received, cancellationToken);
        return received.File;
    }
}
