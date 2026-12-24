using System.Security.Cryptography;
using System.Text;
using Inkpact.Api.Attachments;
using Inkpact.Data;
using Inkpact.Data.Entities;

namespace Inkpact.Api.Import;

/// <summary>
/// Whether the files of an export fit in what the owner of the workspace may store (run 2.9c). That is known before the first page is
/// made, so an import never stops half way with half of the pictures.
/// </summary>
public sealed partial class ImportRunner
{
    /// <summary>
    /// Keeps room for every file the import is going to add, or ends it with the number of bytes that is missing. Without a limit it
    /// costs nothing: with one, the notes and the files they use are read once more than otherwise.
    /// </summary>
    private async Task ReserveRoomAsync(Run run, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        if (!await quota.IsLimitedAsync(db, run.WorkspaceId, cancellationToken))
        {
            return;
        }

        var files = await FilesToAddAsync(run, cancellationToken);
        var missing = await quota.ReserveAsync(db, run.Id, run.WorkspaceId, files, cancellationToken);
        if (missing > 0)
        {
            run.Counts.MissingBytes = missing;
            throw new ImportAbortedException("import_no_room");
        }

        run.Reserved = files;
    }

    /// <summary>
    /// The files of the notes that are new here or whose content changed in Joplin, by their hash. It can be a little more than what is
    /// added in the end (a page that was changed here is not converted again by a newer converter), but not less, except for a note that
    /// turns out too large for a page only once it has been converted: its text becomes a file, which <see cref="AdmitAsync"/> looks at
    /// by itself.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, long>> FilesToAddAsync(Run run, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, long>(StringComparer.Ordinal);
        var looked = new HashSet<string>(StringComparer.Ordinal);
        // What is in the trash or was deleted here, and what is new in a notebook that is: as TryFindParent says it later. A notebook
        // comes before what is in it.
        var left = new HashSet<string>(run.InTrash.Concat(run.DeletedHere), StringComparer.Ordinal);
        foreach (var step in run.Plan.Steps)
        {
            var existing = run.Existing.GetValueOrDefault(step.Id);
            if (left.Contains(step.Id) || (existing is null && step.ParentId is { } parent && left.Contains(parent)))
            {
                left.Add(step.Id);
                continue;
            }

            if (step.Kind != StepKind.Note)
            {
                continue;
            }

            var note = run.Index.Notes[step.Id];
            var bytes = await ReadItemAsync(run, note.Offset, note.Length, cancellationToken);
            var text = Encoding.UTF8.GetString(bytes);
            if (existing is not null && IsUnchanged(existing, ContentHashOf(run, note, bytes, text)))
            {
                continue;
            }

            if (JexItem.Parse(text)?.Body is not { } body)
            {
                continue;
            }

            if (existing is { ConverterVersion: >= ImportOptions.ConverterVersion }
                && !IsContentChanged(existing, ImportBase.FromJson((await ReadItemRowAsync(existing.Id, cancellationToken)).Base), HashOf(bytes), ContentKeyOf(run, note, body)))
            {
                continue;
            }

            var size = Encoding.UTF8.GetByteCount(body);
            if (size > options.MaxNoteTextBytes)
            {
                if (size > attachmentOptions.MaxFileSize)
                {
                    continue;
                }

                files[HashOf(Encoding.UTF8.GetBytes(body))] = size;
            }

            foreach (var resource in ResourcesOf(run, body))
            {
                if (resource.DataOffset >= 0 && resource.DataLength > 0 && resource.DataLength <= attachmentOptions.MaxFileSize && looked.Add(resource.Id))
                {
                    await using var content = JexArchive.OpenSlice(run.Path, resource.DataOffset, resource.DataLength);
                    files[Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken))] = resource.DataLength;
                }
            }
        }

        return files;
    }

    /// <summary>
    /// Asks for room for what was not foreseen, before the transaction takes the workspace's lock. A note whose text does not fit as a
    /// file is skipped, with the reason in the report.
    /// </summary>
    private async Task AdmitAsync(Run run, InkpactDbContext db, IReadOnlyList<Attachment> files, CancellationToken cancellationToken)
    {
        if (run.Reserved is not { } reserved)
        {
            return;
        }

        var unforeseen = files.Where(f => !reserved.ContainsKey(f.Sha256)).Select(f => new FileContent(f.Sha256, f.Size)).ToList();
        if ((await quota.AdmitAsync(db, run.WorkspaceId, unforeseen, cancellationToken)).Count > 0)
        {
            throw new NoteNotKeptException(NoteCodes.NoRoom);
        }
    }
}
