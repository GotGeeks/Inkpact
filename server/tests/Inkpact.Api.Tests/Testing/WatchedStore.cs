using Inkpact.Api.Attachments;

namespace Inkpact.Api.Tests.Testing;

/// <summary>The real store, which a test can stop on both sides of what it does.</summary>
internal sealed class WatchedStore(IAttachmentStore inner) : IAttachmentStore
{
    public Func<string, Task>? BeforeKeep { get; set; }

    public Func<string, Task>? AfterKeep { get; set; }

    public Func<string, Task>? BeforeRemove { get; set; }

    public Func<string, Task>? AfterRemove { get; set; }

    public Task<ReceivedFile> ReceiveAsync(Stream content, long maxSize, CancellationToken cancellationToken) =>
        inner.ReceiveAsync(content, maxSize, cancellationToken);

    public async Task KeepAsync(ReceivedFile received, CancellationToken cancellationToken)
    {
        await (BeforeKeep?.Invoke(received.File.Sha256) ?? Task.CompletedTask);
        await inner.KeepAsync(received, cancellationToken);
        await (AfterKeep?.Invoke(received.File.Sha256) ?? Task.CompletedTask);
    }

    public Task<Stream?> OpenReadAsync(string sha256, CancellationToken cancellationToken) => inner.OpenReadAsync(sha256, cancellationToken);

    public async Task RemoveAsync(string sha256, CancellationToken cancellationToken)
    {
        await (BeforeRemove?.Invoke(sha256) ?? Task.CompletedTask);
        await inner.RemoveAsync(sha256, cancellationToken);
        await (AfterRemove?.Invoke(sha256) ?? Task.CompletedTask);
    }

    public IEnumerable<FileInStore> List() => inner.List();
}
