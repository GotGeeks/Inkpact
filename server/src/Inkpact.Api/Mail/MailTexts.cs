using Inkpact.Api.Auth;
using Inkpact.Api.Texts;

namespace Inkpact.Api.Mail;

/// <summary>
/// What the mails say (run 2.10), in the words of the client's files (<c>mail.*</c>). Nothing a person typed goes into the subject.
/// The language is one that <see cref="ServerTexts.LanguageOf"/> gives.
/// </summary>
public sealed class MailTexts(MailOptions options, PasswordLogin passwordLogin)
{
    /// <summary>
    /// The page that takes the token of a reset. The token comes after a <c>#</c>, which a browser keeps to itself, so that no log
    /// on the way holds it.
    /// </summary>
    public const string ResetPath = "/reset-password";

    /// <param name="language">The language.</param>
    /// <param name="name">The display name of the account.</param>
    /// <param name="email">Its address.</param>
    /// <param name="token">The key in the link.</param>
    /// <param name="byAdministrator">Whether the administrator sends it, or someone on the login page asked for it.</param>
    public OutgoingMail PasswordReset(string language, string name, string email, string token, bool byAdministrator) =>
        Write(MailKinds.PasswordReset, language, email, "mail.reset.subject", [("name", name), ("email", email), ("address", options.PublicUrl)],
        [
            "mail.hello",
            byAdministrator ? "mail.reset.sent" : "mail.reset.asked",
            "mail.reset.link",
            $"{options.PublicUrl}{ResetPath}#{token}",
            "mail.reset.after",
            "mail.reset.ignore",
        ]);

    public OutgoingMail PasswordChanged(string language, string name, string email) =>
        Write(MailKinds.PasswordChanged, language, email, "mail.changed.subject", [("name", name), ("email", email), ("address", options.PublicUrl)],
        [
            "mail.hello",
            "mail.changed.what",
            "mail.changed.you",
            passwordLogin.Enabled ? "mail.changed.reset" : "mail.changed.tell",
        ]);

    public OutgoingMail Test(string language, string email) =>
        Write(MailKinds.Test, language, email, "mail.test.subject", [("address", options.PublicUrl)], ["mail.test.works"]);

    /// <summary>The paragraphs: a key each, or the link as it is.</summary>
    private static OutgoingMail Write(
        string kind, string language, string to, string subject, (string Name, string Value)[] values, string[] paragraphs) =>
        new(kind, to, ServerTexts.Get(language, subject), string.Join("\n\n", paragraphs.Select(p => p.StartsWith("mail.", StringComparison.Ordinal) ? ServerTexts.Get(language, p, values) : p)) + "\n");
}
