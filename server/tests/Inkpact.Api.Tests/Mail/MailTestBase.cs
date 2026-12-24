using System.Text.RegularExpressions;
using Inkpact.Api.Mail;
using Inkpact.Api.Tests.Admin;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Mail;

/// <summary>An app that sends through a mail server in the test process. What waits goes out when a test says so.</summary>
public abstract partial class MailTestBase(PostgresFixture postgres) : AdminTestBase(postgres)
{
    protected const string PublicUrl = "https://notes.example.org";

    protected FakeMailServer Server { get; } = new();

    protected override IReadOnlyDictionary<string, string>? Settings => Server.Settings(publicUrl: PublicUrl);

    protected MailQueue Queue => Factory.Services.GetRequiredService<MailQueue>();

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Server.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Sends what is waiting; answers what the mail server got since the last time.</summary>
    protected async Task<List<ReceivedMail>> DeliverAsync()
    {
        await Queue.SendDueAsync();
        var mails = Server.Mails.ToList();
        Server.Mails.Clear();
        return mails;
    }

    [GeneratedRegex(@"^https://notes\.example\.org/reset-password#([A-Za-z0-9_-]{43})$", RegexOptions.Multiline)]
    private static partial Regex Link();

    protected static string TokenIn(ReceivedMail mail) => Link().Matches(mail.Text).ShouldHaveSingleItem().Groups[1].Value;

    protected Task<int> OpenResetsAsync(Guid userId) =>
        UseDbAsync(db => db.PasswordResets.CountAsync(r => r.UserId == userId && r.ExpiresAt > Time.GetUtcNow()));

    protected Task<string?> HashOfAsync(Guid userId) =>
        UseDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.PasswordHash).SingleAsync());

    protected Task BlockAsync(Guid userId, bool blocked = true)
    {
        DateTimeOffset? at = blocked ? Time.GetUtcNow() : null;
        return UseDbAsync(db => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(set => set.SetProperty(u => u.BlockedAt, at)));
    }

    protected Task<List<AuditEvent>> EventsAsync(string type) => UseDbAsync(db => db.AuditEvents.AsNoTracking().Where(e => e.Type == type).ToListAsync());
}
