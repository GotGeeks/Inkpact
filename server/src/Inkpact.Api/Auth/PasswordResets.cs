using System.Collections.Concurrent;
using Inkpact.Api.Account;
using Inkpact.Api.Mail;
using Inkpact.Api.Permissions;
using Inkpact.Api.Texts;
using Inkpact.Data;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Inkpact.Api.Auth;

/// <summary>
/// The links for a new password, and the mails about a password (run 2.10). A link only ever goes to the mailbox of the account:
/// nobody sees it here, the administrator included, and it is in no log and not in the database.
/// </summary>
public sealed class PasswordResets(MailOptions mail, PasswordLogin passwordLogin, MailQueue queue, MailTexts texts, TimeProvider time)
{
    /// <summary>How long a link works.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>How long a mailbox has rest after a mail that someone on the login page asked for.</summary>
    public static readonly TimeSpan Between = TimeSpan.FromMinutes(5);

    /// <summary>How many of those mails a mailbox gets in a day at most.</summary>
    public const int MaxPerDay = 5;

    /// <summary>The mails a stranger asked for that are made and not sent yet: the account, and the hash of the link in it.</summary>
    private readonly ConcurrentDictionary<Guid, byte[]> _waiting = new();

    /// <summary>Whether a forgotten password can be replaced by mail here: mail is set, and a password signs people in.</summary>
    public bool Available => mail.Enabled && passwordLogin.Enabled;

    /// <summary>The answer when it cannot; null when it can.</summary>
    internal IResult? Refuse() =>
        !passwordLogin.Enabled ? PasswordLogin.Off()
        : !mail.Enabled ? ApiResults.Error(StatusCodes.Status409Conflict, "mail_off")
        : null;

    /// <summary>
    /// Someone on the login page asks for a link. Only the question goes in the queue; whether there is an account is looked up when
    /// its turn comes. So the answer to the request is the same for every address, and takes as long.
    /// </summary>
    internal void Ask(HttpContext http, string normalizedEmail, string? language) =>
        queue.TryAdd(
            JobFor(http, AuditEventTypes.PasswordResetAsked, users => users.Where(u => u.NormalizedEmail == normalizedEmail), language, byAdministrator: false),
            fromStranger: true);

    /// <summary>
    /// The administrator has a link sent to someone. Without the limits, which are there for strangers: whoever uses them up on
    /// purpose does not keep the administrator from helping. False when the queue is full.
    /// </summary>
    internal bool SendTo(HttpContext http, Guid userId, string? language) =>
        queue.TryAdd(JobFor(http, AuditEventTypes.PasswordResetSent, users => users.Where(u => u.Id == userId), language, byAdministrator: true));

    /// <summary>Tells someone that their password was changed, so that they notice when it was not them.</summary>
    internal void TellChanged(string name, string email, string? language)
    {
        if (mail.Enabled)
        {
            var text = texts.PasswordChanged(ServerTexts.LanguageOf(language), name, email);
            queue.TryAdd(new MailJob(MailKinds.ChangeNotice, (_, _) => Task.FromResult<OutgoingMail?>(text)));
        }
    }

    /// <summary>
    /// Ends every link that was mailed for this account and still works, also one to a new address: whoever asked for that may be the
    /// one the password is changed against. Belongs in the transaction that changes the password or the address, after the change itself:
    /// that locks the account's row, so of two changes the second sees what the first ended.
    /// </summary>
    internal static async Task EndAllAsync(InkpactDbContext db, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await db.PasswordResets
            .Where(r => r.UserId == userId && r.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ExpiresAt, now), cancellationToken);
        await EmailChangeEndpoints.EndAllAsync(db, userId, now, cancellationToken);
    }

    private MailJob JobFor(HttpContext http, string auditType, Func<IQueryable<User>, IQueryable<User>> which, string? language, bool byAdministrator)
    {
        // Who asked is read now: the request is over when the mail is made.
        var asked = AuditLog.Create(http, time, auditType, userId: null, email: null);
        // Not kept as it was sent: that can be anything, of any length.
        var mailLanguage = ServerTexts.LanguageOf(language);
        byte[]? hash = null;
        Guid? account = null;
        return new MailJob(
            MailKinds.ResetLink,
            async (services, cancellationToken) =>
            {
                var db = services.GetRequiredService<InkpactDbContext>();
                var user = await which(db.Users.AsNoTracking().Where(u => u.BlockedAt == null))
                    .Select(u => new { u.Id, u.DisplayName, u.Email, u.Locale })
                    .SingleOrDefaultAsync(cancellationToken);
                if (user is null)
                {
                    // No mail to an address without an account, or anyone could have the server write to strangers.
                    return null;
                }

                var now = time.GetUtcNow();
                var dayAgo = now - TimeSpan.FromDays(1);
                await db.PasswordResets.Where(r => r.CreatedAt <= dayAgo).ExecuteDeleteAsync(cancellationToken);
                if (!byAdministrator)
                {
                    // One that still waits is on its way. Unless its link was ended meanwhile: then it does not go any more.
                    if (_waiting.TryGetValue(user.Id, out var waiting)
                        && await db.PasswordResets.AnyAsync(r => r.TokenHash == waiting && r.ExpiresAt > now, cancellationToken))
                    {
                        return null;
                    }

                    var earlier = await db.PasswordResets
                        .Where(r => r.UserId == user.Id && r.CountedAt > dayAgo).Select(r => r.CountedAt).ToListAsync(cancellationToken);
                    if (earlier.Count >= MaxPerDay || earlier.Exists(at => at > now - Between))
                    {
                        return null;
                    }
                }

                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                // Locks the account. An address that was changed since it was read gets no link: that mailbox is not the account's any
                // more. One that changes after this ends the link.
                if (await db.Users
                    .Where(u => u.Id == user.Id && u.Email == user.Email && u.BlockedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, u => u.PasswordHash), cancellationToken) == 0)
                {
                    return null;
                }

                var token = InviteEndpoints.NewToken(out hash);
                db.PasswordResets.Add(new PasswordReset { TokenHash = hash, UserId = user.Id, CreatedAt = now, ExpiresAt = now + Lifetime });
                db.AuditEvents.Add(new AuditEvent
                {
                    OccurredAt = asked.OccurredAt,
                    Type = auditType,
                    UserId = user.Id,
                    Ip = asked.Ip,
                    UserAgent = asked.UserAgent,
                });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                account = user.Id;
                if (!byAdministrator)
                {
                    _waiting[user.Id] = hash;
                }

                // Their own language where it is known: whoever asks may be somebody else.
                return texts.PasswordReset(user.Locale is { } own ? ServerTexts.LanguageOf(own) : mailLanguage, user.DisplayName, user.Email, token, byAdministrator);
            },
            // Not a second time when the link does not work any more: another one was used meanwhile, or the account is blocked or gone.
            (services, cancellationToken) =>
            {
                var now = time.GetUtcNow();
                return services.GetRequiredService<InkpactDbContext>().PasswordResets
                    .AnyAsync(r => r.TokenHash == hash && r.ExpiresAt > now && r.User!.BlockedAt == null, cancellationToken);
            },
            // Only a mail the mail server took counts for the limits, or someone would have none left by the time mail works again.
            async (services, sent) =>
            {
                if (byAdministrator)
                {
                    return;
                }

                _waiting.TryRemove(new KeyValuePair<Guid, byte[]>(account!.Value, hash!));
                if (sent)
                {
                    var now = time.GetUtcNow();
                    await services.GetRequiredService<InkpactDbContext>().PasswordResets
                        .Where(r => r.TokenHash == hash).ExecuteUpdateAsync(set => set.SetProperty(r => r.CountedAt, now));
                }
            });
    }
}
