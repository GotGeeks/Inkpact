using Inkpact.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inkpact.Api.Auth;

/// <summary>
/// The answer to a request of someone whose account was deleted for good (run 2.9c) while it was on its way: not signed in, as for the
/// next one. Without this, writing down who did it would be a server error.
/// </summary>
public sealed class AccountGoneMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http)
    {
        try
        {
            await next(http);
        }
        catch (Exception ex) when (!http.Response.HasStarted && http.User.Identity?.IsAuthenticated == true && MissesARow(ex))
        {
            var userId = http.User.UserId();
            // A context of its own: the request's may be in the transaction that just failed.
            await using var db = await http.RequestServices.GetRequiredService<IDbContextFactory<InkpactDbContext>>().CreateDbContextAsync(http.RequestAborted);
            if (await db.Users.AnyAsync(u => u.Id == userId, http.RequestAborted))
            {
                throw;
            }

            http.Response.Clear();
            await Account.AccountEndpoints.NotSignedIn().ExecuteAsync(http);
        }
    }

    /// <summary>A write that refers to a row that is not there, or that was to change one.</summary>
    internal static bool MissesARow(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is DbUpdateConcurrencyException or PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                return true;
            }
        }

        return false;
    }
}
