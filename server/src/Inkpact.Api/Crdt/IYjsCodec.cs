namespace Inkpact.Api.Crdt;

/// <summary>What a client with a given state vector is missing, and the state vector of the page as the server has it.</summary>
public sealed record YjsDiff(byte[] Update, byte[] StateVector);

/// <summary>
/// The update that replaces a page's content, and the page right after it: its state vector, its fingerprint (as
/// <see cref="IYjsCodec.FingerprintAsync"/> gives it) and its text for search; and the page's fingerprint before it, which
/// tells whether it was edited, from the same replay.
/// </summary>
public sealed record YjsReplacement(byte[] Update, byte[] StateVector, byte[] Fingerprint, string Text, byte[] Before);

/// <summary>A page as the editor's document: ProseMirror JSON (UTF-8), and how many things the editor's schema does not have were left out of it.</summary>
public sealed record YjsRead(byte[] Json, int Skipped);

/// <summary>What an update did to a page. The values are the sidecar's.</summary>
public enum YjsEffect : byte
{
    /// <summary>The page had all of it: an edit sent twice, or the whole delete set that a client sends when it opens a page.</summary>
    Nothing = 0,

    /// <summary>It added content (and may have deleted some).</summary>
    Added = 1,

    /// <summary>It added nothing, and deleted something that was still there.</summary>
    OnlyDeleted = 2,

    /// <summary>It holds content that waits for an update the page does not have, and shows nothing yet.</summary>
    WaitingContent = 3,

    /// <summary>It holds only deletions, of content the page does not have.</summary>
    WaitingDeletions = 4,

    /// <summary>It held content that waited, and showed when a later one of the updates came.</summary>
    AddedLater = 5,
}

/// <summary>
/// What each update did, in order, and whether the page waited for an update it does not have before them, and after them.
/// </summary>
public sealed record YjsEffects(IReadOnlyList<YjsEffect> Updates, bool WaitedBefore, bool Waiting);

/// <summary>
/// The result of replaying a page's snapshot and updates. The two fingerprints are those of the inputs replayed and of
/// <see cref="State"/> decoded on its own fresh document; equal fingerprints mean the encoding lost nothing.
/// <see cref="Links"/> are the pages the content links to (sorted, once each): the targets of its link marks whose address is
/// <c>/p/&lt;id&gt;</c>, on this origin or any other (run B.1).
/// </summary>
public sealed record YjsCompaction(
    byte[] State, byte[] StateVector, byte[] ReplayFingerprint, byte[] StateFingerprint, string Text, IReadOnlyList<Guid> Links);

/// <summary>
/// Everything the server does with the inside of a Yjs update. Updates are opaque to the rest of the app: this is the
/// only place that decodes them. Every method either answers, or throws one of the two exceptions below, within its
/// timeout.
/// </summary>
public interface IYjsCodec
{
    /// <summary>
    /// What a client holding <paramref name="stateVector"/> is missing of the page made by <paramref name="updates"/>.
    /// An empty state vector means the client has nothing and gets the full state.
    /// </summary>
    Task<YjsDiff> DiffAsync(ReadOnlyMemory<byte> stateVector, IReadOnlyList<byte[]> updates, CancellationToken cancellationToken);

    /// <summary>Replays <paramref name="inputs"/> (the snapshot first, if any, then the updates) into one state.</summary>
    Task<YjsCompaction> CompactAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken);

    /// <summary>The fingerprint of replaying <paramref name="updates"/> in order: the state vector and the delete set.</summary>
    Task<byte[]> FingerprintAsync(IReadOnlyList<byte[]> updates, CancellationToken cancellationToken);

    /// <summary>
    /// The Yjs update of a new page whose content is <paramref name="content"/>, a ProseMirror document as JSON
    /// (<c>{"type":"doc","content":[...]}</c>). It starts from the page's fixed first-paragraph update, so a client that applies
    /// that update afterwards changes nothing. Content with a node, mark or attribute that the editor does not know is
    /// rejected with <see cref="YjsRejectedException"/>.
    /// </summary>
    Task<byte[]> BuildAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>
    /// The Yjs update that replaces the content of an existing page, made of <paramref name="inputs"/> (its snapshot first,
    /// if any, then its updates), with <paramref name="content"/> (a ProseMirror document as JSON). It deletes every block the
    /// page has and writes the new content after them, and holds only what the inputs lack. An edit made meanwhile is merged
    /// only where it does not depend on a deleted block: text typed into an old block is deleted with it, so the caller makes
    /// sure the page has no update the inputs lack (see <c>SyncHub.PublishAsync</c>). The same content rules as
    /// <see cref="BuildAsync"/> apply, and are refused the same way. The sidecar checks the update by replaying the inputs and
    /// it, and answers with the page after it as well.
    /// </summary>
    Task<YjsReplacement> ReplaceAsync(IReadOnlyList<byte[]> inputs, ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>
    /// A page, made of <paramref name="inputs"/> (its snapshot first, if any, then its updates), as the editor's document: ProseMirror
    /// JSON in the names and attributes of the editor's schema, the inverse of <see cref="BuildAsync"/>. What the schema does not have
    /// is left out and counted. Nothing is changed or stored.
    /// </summary>
    Task<YjsRead> ReadAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken);

    /// <summary>
    /// The pages that the page made of <paramref name="inputs"/> links to, as <see cref="YjsCompaction.Links"/> has them, and
    /// nothing else: no state is encoded and nothing is read back. For indexing the links of a page without compacting it (run B.1).
    /// </summary>
    Task<IReadOnlyList<Guid>> LinksAsync(IReadOnlyList<byte[]> inputs, CancellationToken cancellationToken);

    /// <summary>What each of <paramref name="updates"/> does, applied in order to the page made of <paramref name="before"/> (run 2.7).</summary>
    Task<YjsEffects> EffectsAsync(IReadOnlyList<byte[]> before, IReadOnlyList<byte[]> updates, CancellationToken cancellationToken);
}

/// <summary>
/// The Yjs sidecar cannot answer right now: it is not running, died while the call waited, or took too long. Expected
/// while it restarts; nothing is wrong with the input.
/// </summary>
public sealed class YjsUnavailableException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>There was no process to ask, so this says nothing about the input. False when it went away or took too long during the call.</summary>
    public bool NotRunning { get; init; }
}

/// <summary>The sidecar answered with an error: the input does not decode. Trying again gives the same answer.</summary>
public class YjsRejectedException(string message, bool invalidContent = false) : Exception(message)
{
    /// <summary>
    /// The content given to build or replace a page was refused by the editor's schema (the sidecar's own status for it),
    /// rather than the page or the request: a fault in the conversion.
    /// </summary>
    public bool IsInvalidContent { get; } = invalidContent;
}

/// <summary>
/// Some of the updates the codec was asked to replay do not apply: bytes that are not a Yjs update (run 2.2b). It is a
/// <see cref="YjsRejectedException"/> too, so a caller that does not care which updates they were needs no new <c>catch</c>.
/// </summary>
public sealed class YjsBadUpdateException(IReadOnlyList<int> indexes)
    : YjsRejectedException($"{indexes.Count} update(s) of the list sent to the Yjs sidecar do not apply")
{
    /// <summary>
    /// Where they are in the list of updates the call replayed, in order: the snapshot first when the call had one, and not counting
    /// the client's state vector or the new content, which the call also carries. Every one, not only the first.
    /// </summary>
    public IReadOnlyList<int> Indexes { get; } = indexes;
}
