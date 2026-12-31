using Inkpact.Api.Auth;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Security;
using Inkpact.Data.Entities;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Inkpact.Api.Attachments;

public sealed record AttachmentLimits(long MaxFileSize);

/// <summary>The ids that came with a paste or a drop into a page.</summary>
public sealed record AdoptRequest(List<Guid>? Ids);

/// <summary>
/// For each id that could be used on the page, the id to use there (see <see cref="AttachmentService.AdoptAsync"/>). <c>NoRoom</c>:
/// the ids that were left out because the owner of the workspace has no room for them.
/// </summary>
public sealed record AdoptedAttachments(Dictionary<Guid, Guid> Ids, IReadOnlyList<Guid> NoRoom);

/// <summary>
/// Files on pages. Uploading needs the editor role on the page, downloading the viewer role on the page the file was
/// added to. Content refers to a file by its id only, so these two addresses are the only way to it.
/// </summary>
public static class AttachmentEndpoints
{
    public static IServiceCollection AddAttachments(this IServiceCollection services, IConfiguration config)
    {
        var options = new AttachmentOptions();
        config.GetSection(AttachmentOptions.SectionName).Bind(options);
        if (options.KeepUnusedDays is < 0 or > AttachmentOptions.MaxKeepUnusedDays)
        {
            throw new InvalidOperationException(
                $"Attachments:KeepUnusedDays is {options.KeepUnusedDays}, but must be 0 (keep every file) to {AttachmentOptions.MaxKeepUnusedDays}.");
        }

        if (options.LookEvery <= TimeSpan.Zero || options.LookEvery.TotalMilliseconds > uint.MaxValue - 1
            || options.FirstLookAfter < TimeSpan.Zero || options.FirstLookAfter.TotalMilliseconds > uint.MaxValue - 1)
        {
            throw new InvalidOperationException(
                "Attachments:LookEvery must be positive, Attachments:FirstLookAfter not negative, and both no longer than the timer supports.");
        }

        var storage = new StorageOptions();
        config.GetSection(StorageOptions.SectionName).Bind(storage);
        if (storage.QuotaPerPerson < 0)
        {
            throw new InvalidOperationException($"Storage:QuotaPerPerson is {storage.QuotaPerPerson}, but must be 0 (no limit) or a number of bytes.");
        }

        services.AddSingleton(storage);
        services.AddSingleton<FileQuota>();
        services.AddSingleton(options);
        services.AddSingleton<IAttachmentStore>(_ => new LocalAttachmentStore(options));
        services.AddSingleton<StoredFiles>();
        services.AddSingleton<UnusedAttachments>();
        services.AddHostedService<StoredFilesWorker>();
        services.AddScoped<AttachmentService>();
        return services;
    }

    public static IEndpointRouteBuilder MapAttachmentEndpoints(this IEndpointRouteBuilder app)
    {
        // The client checks the size before it sends a file: refused unread, a large body would often reach the
        // browser as a reset connection rather than as the 413.
        app.MapGet("/api/attachments/limits", (AttachmentOptions options) => Results.Ok(new AttachmentLimits(options.MaxFileSize)))
            .RequireAuthorization(Policies.SignedIn);
        // And for the same reason it asks whether a large one fits in what the owner of the workspace may store.
        app.MapGet("/api/pages/{pageId}/attachments/room", HasRoom).RequirePageRole(WorkspaceRole.Editor);
        app.MapPost("/api/pages/{pageId}/attachments", Upload).RequirePageRole(WorkspaceRole.Editor).AcceptsFileUpload();
        app.MapPost("/api/pages/{pageId}/attachments/adopt", Adopt).RequirePageRole(WorkspaceRole.Editor);
        app.MapGet("/api/attachments/{attachmentId}", Download).RequireAttachmentRole(WorkspaceRole.Viewer).ServesUserFile();
        return app;
    }

    /// <summary>Whether a file of this size could be let in now, as the upload itself asks first; also for a guest of a share link.</summary>
    internal static async Task<IResult> HasRoom(Guid pageId, long size, AttachmentService attachments, CancellationToken cancellationToken) =>
        await attachments.IsFolderAsync(pageId, cancellationToken) ? IsFolder()
        : await attachments.MayFitAsync(pageId, size, cancellationToken) ? Results.NoContent()
        : NoRoom();

    /// <summary>The raw file is the body; its name is in the query, as headers cannot carry every name a file can have.</summary>
    private static Task<IResult> Upload(
        Guid pageId,
        string? name,
        HttpContext http,
        AttachmentService attachments,
        AttachmentOptions options,
        CancellationToken cancellationToken) =>
        UploadAsync(pageId, http.UserId(), name, http, attachments, options, cancellationToken);

    /// <summary>
    /// The upload itself. <paramref name="userId"/> is who the file is attributed to: null for a guest of a share link (run 2.4),
    /// never read from the request here, as a guest's browser may also hold a session of someone else.
    /// </summary>
    internal static async Task<IResult> UploadAsync(
        Guid pageId,
        Guid? userId,
        string? name,
        HttpContext http,
        AttachmentService attachments,
        AttachmentOptions options,
        CancellationToken cancellationToken)
    {
        if (await attachments.IsFolderAsync(pageId, cancellationToken))
        {
            return IsFolder();
        }

        var max = options.MaxFileSize;
        if (http.Request.ContentLength > max)
        {
            return TooLarge();
        }

        if (http.Request.ContentLength == 0)
        {
            return Empty();
        }

        // Kestrel's own limit (30 MB) is for JSON; here it is the setting, one byte over, so the store's count
        // is what refuses a file without a length, with a clear code.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = max + 1;
        }

        AttachmentDto? added;
        try
        {
            added = await attachments.AddAsync(pageId, userId, name, http.Request.Body, http.Request.ContentLength, cancellationToken);
        }
        catch (FileTooLargeException)
        {
            return TooLarge();
        }
        catch (QuotaReachedException)
        {
            return NoRoom();
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return TooLarge();
        }

        return added is null ? Empty() : Results.Json(added, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>
    /// A file pasted or dropped from another page gets a row of its own here (run 2.3), so that it shows to everyone who can
    /// read this page and stays when the other page goes. The editor role on this page is asked by the route; the other
    /// pages are asked here, one by one, and an id of a page the caller may not read is left out like an unknown one.
    /// </summary>
    private static async Task<IResult> Adopt(
        Guid pageId, AdoptRequest request, HttpContext http, AttachmentService attachments, CancellationToken cancellationToken)
    {
        if (request.Ids is not { Count: > 0 and <= AttachmentService.MaxAdoptIds } ids)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "attachment_ids_invalid", "ids");
        }

        if (await attachments.IsFolderAsync(pageId, cancellationToken))
        {
            return IsFolder();
        }

        var (adopted, noRoom) = await attachments.AdoptAsync(pageId, http.UserId(), ids, cancellationToken);
        return Results.Ok(new AdoptedAttachments(adopted.ToDictionary(pair => pair.Key, pair => pair.Value), noRoom));
    }

    internal static async Task<IResult> Download(Guid attachmentId, HttpContext http, AttachmentService attachments, CancellationToken cancellationToken)
    {
        if (await attachments.OpenAsync(attachmentId, cancellationToken) is not { } opened)
        {
            return ApiResults.NotFound();
        }

        var (attachment, content) = opened;
        // Images the server recognised are shown; everything else, SVG and HTML included, is only ever downloaded.
        var disposition = new ContentDispositionHeaderValue(AttachmentFiles.IsInline(attachment.ContentType) ? "inline" : "attachment");
        disposition.SetHttpFileName(attachment.FileName);
        var headers = http.Response.Headers;
        headers.ContentDisposition = disposition.ToString();

        // Asked again on every use (a 304 when nothing changed), so access that is taken away is never served
        // from a cache. The content under an id never changes, so its hash is the tag.
        headers.CacheControl = "private, no-cache";

        return Results.File(
            content,
            attachment.ContentType,
            entityTag: new EntityTagHeaderValue($"\"{attachment.Sha256}\""),
            enableRangeProcessing: true);
    }

    private static IResult IsFolder() => ApiResults.Error(StatusCodes.Status409Conflict, PageKinds.IsFolder);

    private static IResult NoRoom() => ApiResults.Error(StatusCodes.Status409Conflict, "quota_reached");

    private static IResult TooLarge() => ApiResults.Error(StatusCodes.Status413PayloadTooLarge, "attachment_too_large");

    private static IResult Empty() => ApiResults.Error(StatusCodes.Status400BadRequest, "attachment_empty");
}
