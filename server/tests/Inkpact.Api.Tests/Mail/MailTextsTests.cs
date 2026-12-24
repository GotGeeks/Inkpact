using System.Globalization;
using System.Text.RegularExpressions;
using Inkpact.Api.Auth;
using Inkpact.Api.Mail;
using Inkpact.Api.Tests.Testing;
using Inkpact.Api.Texts;
using Microsoft.Extensions.Configuration;

namespace Inkpact.Api.Tests.Mail;

/// <summary>What the mails say, in both languages: every key is there, and every place is filled in once.</summary>
public class MailTextsTests
{
    private const string Url = "https://notes.example.org";

    private static MailTexts Texts(bool passwords = true) =>
        new(MailOptions.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mail:Host"] = "localhost",
            ["Mail:From"] = "inkpact@example.org",
            ["App:PublicUrl"] = Url,
        }).Build()), new PasswordLogin(passwords));

    private static readonly TimeZoneInfo Amsterdam = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
    private static readonly DateTimeOffset Summer = new(2026, 7, 1, 12, 5, 0, TimeSpan.Zero);

    private static IEnumerable<OutgoingMail> All(string language, string name = "Robin")
    {
        foreach (var texts in new[] { Texts(), Texts(passwords: false) })
        {
            yield return texts.PasswordReset(language, name, "robin@example.com", "TOKEN", byAdministrator: false);
            yield return texts.PasswordReset(language, name, "robin@example.com", "TOKEN", byAdministrator: true);
            yield return texts.PasswordChanged(language, name, "robin@example.com");
            yield return texts.ConfirmEmail(language, "robin@example.com", "TOKEN");
            yield return texts.EmailChanged(language, name, "robin@example.com");
            yield return texts.Reminder(language, name, "robin@example.com", "Pay the rent", Guid.Empty, Summer, Amsterdam);
            yield return texts.Test(language, "robin@example.com");
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("nl")]
    public void Every_text_is_there_and_every_place_filled_in(string language)
    {
        foreach (var mail in All(language))
        {
            foreach (var text in new[] { mail.Subject, mail.Body })
            {
                Regex.IsMatch(text, @"\bmail\.[a-z]+\.").ShouldBeFalse(text);
                Regex.IsMatch(text, @"[{}|@](?!example)").ShouldBeFalse(text);
            }

            mail.Body.ShouldContain(Url);
            mail.Body.ShouldEndWith(".\n");
        }
    }

    [Fact]
    public void The_two_languages_say_it_in_their_own_words()
    {
        All("en").Zip(All("nl")).ShouldAllBe(pair => pair.First.Subject != pair.Second.Subject && pair.First.Body != pair.Second.Body);
        ServerTexts.Languages.ShouldBe(["en", "nl"]);
    }

    [Fact]
    public void The_link_stands_on_a_line_of_its_own()
    {
        Texts().PasswordReset("en", "Robin", "robin@example.com", "TOKEN", byAdministrator: false).Body.Split('\n').ShouldContain($"{Url}/reset-password#TOKEN");
    }

    [Theory]
    [InlineData("en", "2026-07-01T12:05:00Z", "Europe/Amsterdam", "Due: Wednesday, July 1, 2026, 2:05 PM (Europe/Amsterdam).")]
    [InlineData("nl", "2026-07-01T12:05:00Z", "Europe/Amsterdam", "Moet klaar zijn op woensdag 1 juli 2026, 14:05 (Europe/Amsterdam).")]
    [InlineData("nl", "2026-12-24T23:30:00Z", "Europe/Amsterdam", "Moet klaar zijn op vrijdag 25 december 2026, 00:30 (Europe/Amsterdam).")]
    [InlineData("en", "2026-12-24T23:30:00Z", "America/New_York", "Due: Thursday, December 24, 2026, 6:30 PM (America/New_York).")]
    // The hour that does not exist and the one that comes twice, when the clock changes.
    [InlineData("nl", "2027-03-28T01:00:00Z", "Europe/Amsterdam", "Moet klaar zijn op zondag 28 maart 2027, 03:00 (Europe/Amsterdam).")]
    [InlineData("nl", "2026-10-25T01:30:00Z", "Europe/Amsterdam", "Moet klaar zijn op zondag 25 oktober 2026, 02:30 (Europe/Amsterdam).")]
    [InlineData("en", "2026-07-01T12:05:00Z", "UTC", "Due: Wednesday, July 1, 2026, 12:05 PM (UTC).")]
    public void A_reminder_has_the_time_in_the_persons_zone_and_language(string language, string due, string zone, string line)
    {
        var mail = Texts().Reminder(
            language, "Robin", "robin@example.com", "Pay the rent", Guid.Empty,
            DateTimeOffset.Parse(due, CultureInfo.InvariantCulture), TimeZoneInfo.FindSystemTimeZoneById(zone));

        mail.Body.Split('\n').ShouldContain(line);
    }

    [Theory]
    [InlineData("Rent\r\nBcc: eve@example.net", "Rent Bcc: eve@example.net")]
    [InlineData("mail.hello {zone}", "mail.hello {zone}")]
    [InlineData(" \n ", "Untitled")]
    [InlineData("", "Untitled")]
    public void A_title_is_one_line_and_never_more_than_a_title(string title, string shown)
    {
        var mail = Texts().Reminder("en", "Robin", "robin@example.com", title, Guid.Empty, Summer, Amsterdam);

        mail.Subject.ShouldBe($"Reminder: {shown}");
        mail.Body.ShouldContain($"reminded of “{shown}”.\n");
    }

    [Fact]
    public void A_name_that_looks_like_a_place_to_fill_in_stays_a_name()
    {
        var mail = Texts().PasswordChanged("en", "{email} mail.hello", "robin@example.com");

        mail.Body.ShouldStartWith("Hello {email} mail.hello,\n");
        mail.Subject.ShouldNotContain("{email}");
    }

    [Fact]
    public void Whoever_did_not_change_their_password_is_sent_to_the_login_page_only_where_that_helps()
    {
        Texts().PasswordChanged("en", "Robin", "robin@example.com").Body.ShouldContain("ask for a new password on the login page");
        Texts(passwords: false).PasswordChanged("en", "Robin", "robin@example.com").Body.ShouldNotContain("login page");
    }
}
