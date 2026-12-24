using System.Globalization;
using Inkpact.Api.Auth;
using Inkpact.Api.Import;
using Inkpact.Api.Texts;

namespace Inkpact.Api.Mail;

/// <summary>
/// What the mails say (run 2.10), in the words of the client's files (<c>mail.*</c>).
/// The language is one that <see cref="ServerTexts.LanguageOf"/> gives.
/// </summary>
public sealed class MailTexts(MailOptions options, PasswordLogin passwordLogin)
{
    /// <summary>
    /// The page that takes the token of a reset. The token comes after a <c>#</c>, which a browser keeps to itself, so that no log
    /// on the way holds it.
    /// </summary>
    public const string ResetPath = "/reset-password";

    /// <summary>The page that takes the token of a new address, in the same way.</summary>
    public const string ConfirmEmailPath = "/confirm-email";

    /// <param name="language">The language.</param>
    /// <param name="name">The display name of the account.</param>
    /// <param name="email">Its address.</param>
    /// <param name="token">The key in the link.</param>
    /// <param name="byAdministrator">Whether the administrator sends it, or someone on the login page asked for it.</param>
    public OutgoingMail PasswordReset(string language, string name, string email, string token, bool byAdministrator) =>
        Write(MailKinds.ResetLink, language, email, "mail.reset.subject", [("name", name), ("email", email), ("address", options.PublicUrl)],
        [
            "mail.hello",
            byAdministrator ? "mail.reset.sent" : "mail.reset.asked",
            "mail.reset.link",
            $"{options.PublicUrl}{ResetPath}#{token}",
            "mail.reset.after",
            "mail.reset.ignore",
        ]);

    public OutgoingMail PasswordChanged(string language, string name, string email) =>
        Write(MailKinds.ChangeNotice, language, email, "mail.changed.subject", [("name", name), ("email", email), ("address", options.PublicUrl)],
        [
            "mail.hello",
            "mail.changed.what",
            "mail.changed.you",
            passwordLogin.Enabled ? "mail.changed.reset" : "mail.changed.tell",
        ]);

    /// <summary>
    /// To the new address, before it is one (run 2.10). It may have a typo and be somebody else's, so it does not say whose account it is.
    /// </summary>
    public OutgoingMail ConfirmEmail(string language, string newEmail, string token) =>
        Write(MailKinds.ConfirmLink, language, newEmail, "mail.confirm.subject", [("address", options.PublicUrl)],
        [
            "mail.confirm.what",
            "mail.confirm.link",
            $"{options.PublicUrl}{ConfirmEmailPath}#{token}",
            "mail.confirm.ignore",
        ]);

    /// <summary>To the old address: that it is not the account's any more, without the new one.</summary>
    public OutgoingMail EmailChanged(string language, string name, string oldEmail) =>
        Write(MailKinds.MovedNotice, language, oldEmail, "mail.moved.subject", [("name", name), ("address", options.PublicUrl)],
            ["mail.hello", "mail.moved.what", "mail.changed.you", "mail.changed.tell"]);

    /// <summary>
    /// The one mail with a title in its subject, so that the list of mails says what it is about. The time is in the zone of the person,
    /// which it names.
    /// </summary>
    public OutgoingMail Reminder(string language, string name, string email, string title, Guid pageId, DateTimeOffset due, TimeZoneInfo zone)
    {
        // One line, whatever the title was made of.
        var line = ContentRules.CleanLine(title) is { Length: > 0 } clean ? clean : ServerTexts.Get(language, "push.untitled");
        var local = TimeZoneInfo.ConvertTime(due, zone);
        var culture = CultureInfo.GetCultureInfo(language);
        // ICU puts a narrow space before AM and PM, which some mail programs show as a box.
        string Format(string pattern) => local.ToString(pattern, culture).Replace('\u202f', ' ').Replace('\u00a0', ' ');
        return Write(MailKinds.Reminder, language, email, "mail.reminder.subject",
            [("name", name), ("title", line), ("date", Format("D")), ("time", Format("t")), ("zone", zone.Id), ("address", options.PublicUrl)],
            ["mail.hello", "mail.reminder.what", "mail.reminder.due", $"{options.PublicUrl}/p/{pageId}", "mail.reminder.off"]);
    }

    public OutgoingMail Test(string language, string email) =>
        Write(MailKinds.Test, language, email, "mail.test.subject", [("address", options.PublicUrl)], ["mail.test.works"]);

    /// <summary>The paragraphs: a key each, or the link as it is.</summary>
    private static OutgoingMail Write(
        string kind, string language, string to, string subject, (string Name, string Value)[] values, string[] paragraphs) =>
        new(kind, to, ServerTexts.Get(language, subject, values), string.Join("\n\n", paragraphs.Select(p => p.StartsWith("mail.", StringComparison.Ordinal) ? ServerTexts.Get(language, p, values) : p)) + "\n");
}
