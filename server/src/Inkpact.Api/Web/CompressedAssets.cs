using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Inkpact.Api.Web;

/// <summary>
/// The build writes the larger scripts and stylesheets three times: as they are, with Brotli (<c>.br</c>) and with gzip
/// (<c>.gz</c>), see <c>web/pwa/compressAssets.ts</c>. A browser gets the smallest one it takes, about a quarter of the size.
/// Browsers only take Brotli over HTTPS (and from localhost), so an install over plain HTTP on a LAN gets gzip.
/// <para>
/// Made at build time, not per request: the best level costs seconds, once. And only the bundle, which is the same for
/// everyone. The API's answers stay uncompressed on purpose: they mix what one person wrote with what another may not
/// see, and the size of a compressed answer gives away whether the two are alike (BREACH).
/// </para>
/// </summary>
public static class CompressedAssets
{
    /// <summary>The best one first.</summary>
    private static readonly (string Encoding, string Extension)[] Variants = [("br", ".br"), ("gzip", ".gz")];

    /// <summary>Sends a request for an asset on to its compressed file. Goes before the static files, which serve it.</summary>
    public static IApplicationBuilder UseCompressedAssets(this WebApplication app)
    {
        var files = app.Environment.WebRootFileProvider;
        return app.Use((context, next) =>
        {
            var request = context.Request;
            if (IsAsset(request.Path) && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)))
            {
                var accepted = request.GetTypedHeaders().AcceptEncoding;
                foreach (var (encoding, extension) in Variants)
                {
                    if (Accepts(accepted, encoding) && files.GetFileInfo(request.Path + extension).Exists)
                    {
                        request.Path += extension;
                        break;
                    }
                }
            }

            return next(context);
        });
    }

    /// <summary>What a browser or a cache in between must know of an asset: how it is compressed, and that others get it differently.</summary>
    public static void SetHeaders(StaticFileResponseContext context)
    {
        if (!IsAsset(context.Context.Request.Path))
        {
            return;
        }

        var headers = context.Context.Response.Headers;
        headers.Vary = HeaderNames.AcceptEncoding;
        if (VariantOf(context.File.Name) is { } variant)
        {
            headers.ContentEncoding = variant.Encoding;
        }
    }

    private static bool IsAsset(PathString path) => path.StartsWithSegments("/assets");

    /// <summary>Named, and not refused with <c>q=0</c>.</summary>
    private static bool Accepts(IList<StringWithQualityHeaderValue> accepted, string encoding) =>
        accepted.Any(value => value.Value.Equals(encoding, StringComparison.OrdinalIgnoreCase) && value.Quality != 0);

    private static (string Encoding, string Extension)? VariantOf(string file)
    {
        foreach (var variant in Variants)
        {
            if (file.EndsWith(variant.Extension, StringComparison.Ordinal))
            {
                return variant;
            }
        }

        return null;
    }

    /// <summary>The type of a compressed file is that of the file inside: a script, not an archive.</summary>
    public sealed class ContentTypes : IContentTypeProvider
    {
        private readonly FileExtensionContentTypeProvider _types = new();

        public bool TryGetContentType(string subpath, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string contentType) =>
            _types.TryGetContentType(
                VariantOf(subpath) is { } variant ? subpath[..^variant.Extension.Length] : subpath,
                out contentType);
    }
}
