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

    private static IEnumerable<OutgoingMail> All(string language, string name = "Robin")
    {
        foreach (var texts in new[] { Texts(), Texts(passwords: false) })
        {
            yield return texts.PasswordReset(language, name, "robin@example.com", "TOKEN", byAdministrator: false);
            yield return texts.PasswordReset(language, name, "robin@example.com", "TOKEN", byAdministrator: true);
            yield return texts.PasswordChanged(language, name, "robin@example.com");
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
                text.ShouldNotContain("mail.reset");
                text.ShouldNotContain("mail.changed");
                text.ShouldNotContain("mail.test");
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
