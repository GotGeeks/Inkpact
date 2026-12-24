using Inkpact.Api.Auth;
using Inkpact.Api.Mail;
using Inkpact.Api.Permissions;
using Inkpact.Api.Texts;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Admin;

public sealed record MailTestRequest(string? Language);

/// <param name="Sent">Whether the mail server took it.</param>
/// <param name="Reason">Why not, one of <see cref="MailFailureReasons"/>.</param>
/// <param name="Code">The number the mail server answered with, where it did.</param>
public sealed record MailTestResult(bool Sent, string? Reason, int? Code);

/// <summary>Trying out the settings for mail (run 2.10).</summary>
public static class MailEndpoints
{
    public static IEndpointRouteBuilder MapMailEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/admin/mail/test", Test).RequireAuthorization(Policies.Admin).RequireRateLimiting(ThrottleOptions.ResetPolicy);
        return app;
    }

    /// <summary>
    /// A mail to the administrator's own address, and no other, sent while they wait: once, so that what is wrong is known at once.
    /// </summary>
    private static async Task<IResult> Test(
        MailTestRequest request, HttpContext http, InkpactDbContext db, MailOptions options, MailTexts texts, MailSender sender, MailHealth health,
        CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return ApiResults.Error(StatusCodes.Status409Conflict, "mail_off");
        }

        var userId = http.UserId();
        var email = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).SingleAsync(cancellationToken);
        var result = await sender.SendAsync(texts.Test(ServerTexts.LanguageOf(request.Language), email), cancellationToken);
        health.Note(result, email);
        return Results.Ok(new MailTestResult(result.Sent, result.Reason, result.Code));
    }
}
