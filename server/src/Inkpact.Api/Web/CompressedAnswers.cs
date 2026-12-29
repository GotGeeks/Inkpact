using Microsoft.AspNetCore.ResponseCompression;

namespace Inkpact.Api.Web;

/// <summary>
/// Compresses the answers of the endpoints that ask for it with <see cref="SendCompressed"/>, and of no other.
/// <para>
/// The size of a compressed answer gives away whether two parts of it are alike (BREACH). Someone who can add to an answer
/// and sees the traffic of someone else who reads it can test guesses about what else is in it. So this is never on for
/// the whole API. The page list is the one that has it: by far the largest answer of a start, and what could be guessed in
/// it is a title (docs/threat-model.md, "Accepted risks"). An answer with a token, a key or a page's text never gets it.
/// </para>
/// </summary>
public static class CompressedAnswers
{
    /// <summary>On an endpoint whose answer is compressed.</summary>
    public sealed class Metadata;

    public static IServiceCollection AddCompressedAnswers(this IServiceCollection services) =>
        services.AddResponseCompression(options =>
        {
            // The framework leaves HTTPS out because of BREACH; here the endpoints are chosen one by one instead.
            options.EnableForHttps = true;
            // The best one first. Both at their fastest level, the default: the best level takes four times as long for a
            // tenth less.
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });

    /// <summary>Goes after the authorisation, so that only an answer to someone who may have it is compressed.</summary>
    public static IApplicationBuilder UseCompressedAnswers(this IApplicationBuilder app) =>
        app.UseWhen(
            context => context.GetEndpoint()?.Metadata.GetMetadata<Metadata>() is not null,
            compressed => compressed.UseResponseCompression());

    /// <summary>Read the warning on <see cref="CompressedAnswers"/> first. A test names every endpoint that has this.</summary>
    public static RouteHandlerBuilder SendCompressed(this RouteHandlerBuilder builder) => builder.WithMetadata(new Metadata());
}
