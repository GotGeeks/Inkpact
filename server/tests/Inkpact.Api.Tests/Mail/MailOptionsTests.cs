using Inkpact.Api.Mail;
using Microsoft.Extensions.Configuration;

namespace Inkpact.Api.Tests.Mail;

/// <summary>The settings for mail (run 2.10): none of them, or enough of them, and never a password in the clear.</summary>
public class MailOptionsTests
{
    private static readonly Dictionary<string, string?> Good = new()
    {
        ["Mail:Host"] = "smtp.example.org",
        ["Mail:From"] = "inkpact@example.org",
        ["App:PublicUrl"] = "https://notes.example.org",
    };

    private static MailOptions Read(params (string Key, string? Value)[] changes)
    {
        var settings = new Dictionary<string, string?>(Good);
        foreach (var (key, value) in changes)
        {
            settings[key] = value;
        }

        return MailOptions.From(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }

    private static string Refused(params (string Key, string? Value)[] changes) =>
        Should.Throw<InvalidOperationException>(() => Read(changes)).Message;

    [Fact]
    public void Without_settings_there_is_no_mail()
    {
        MailOptions.From(new ConfigurationBuilder().Build()).Enabled.ShouldBeFalse();
    }

    [Fact]
    public void A_template_with_its_fields_left_empty_is_no_mail_either()
    {
        // The port and the kind of security have a default in the template, and say nothing on their own.
        Read(
            ("Mail:Host", ""), ("Mail:From", " "), ("App:PublicUrl", ""), ("Mail:Username", ""), ("Mail:Password", ""),
            ("Mail:Port", "587"), ("Mail:Security", "starttls")).Enabled.ShouldBeFalse();
    }

    [Fact]
    public void Three_settings_are_enough()
    {
        var options = Read();

        options.Enabled.ShouldBeTrue();
        (options.Host, options.Port, options.Security).ShouldBe(("smtp.example.org", 587, MailSecurity.StartTls));
        (options.Username, options.Password).ShouldBe((null, null));
        options.Sender!.Address.ShouldBe("inkpact@example.org");
        options.PublicUrl.ShouldBe("https://notes.example.org");
        options.DeliveryEnabled.ShouldBeTrue();
    }

    [Fact]
    public void All_of_them_are_read()
    {
        var options = Read(
            ("Mail:Port", "465"), ("Mail:Security", " TLS "), ("Mail:Username", "me"), ("Mail:Password", " a secret "),
            ("Mail:From", "Inkpact at home <inkpact@example.org>"), ("App:PublicUrl", "http://nas.local:8080/"));

        (options.Port, options.Security, options.Username, options.Password).ShouldBe((465, MailSecurity.Tls, "me", " a secret "));
        (options.Sender!.Name, options.Sender.Address).ShouldBe(("Inkpact at home", "inkpact@example.org"));
        (options.PublicUrl, options.PublicHost).ShouldBe(("http://nas.local:8080", "nas.local"));
    }

    [Theory]
    [InlineData("Mail:Host")]
    [InlineData("Mail:From")]
    [InlineData("App:PublicUrl")]
    public void Only_some_of_what_belongs_together_stops_the_app(string missing)
    {
        Refused((missing, " ")).ShouldStartWith($"{missing} is not set");
    }

    [Theory]
    [InlineData("Mail:Username", "me")]
    [InlineData("Mail:Password", "a secret")]
    [InlineData("App:PublicUrl", "https://notes.example.org")]
    public void One_setting_on_its_own_stops_the_app(string key, string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

        var message = Should.Throw<InvalidOperationException>(() => MailOptions.From(config)).Message;

        message.ShouldStartWith("Mail:Host is not set");
        message.ShouldNotContain("a secret");
    }

    [Theory]
    [InlineData("Mail:Username", "me")]
    [InlineData("Mail:Password", "a secret")]
    public void A_user_name_and_a_password_belong_together(string key, string value)
    {
        var message = Refused((key, value));

        message.ShouldContain("belong together");
        message.ShouldNotContain("a secret");
    }

    [Fact]
    public void A_password_never_goes_out_unencrypted()
    {
        var message = Refused(("Mail:Security", "none"), ("Mail:Username", "me"), ("Mail:Password", "a secret"));

        message.ShouldContain("Mail:Security is none");
        message.ShouldNotContain("a secret");
        Read(("Mail:Security", "none")).Security.ShouldBe(MailSecurity.None);
    }

    [Theory]
    [InlineData("Mail:Host", "https://smtp.example.org")]
    [InlineData("Mail:Host", "smtp.example.org:587")]
    [InlineData("Mail:Port", "0")]
    [InlineData("Mail:Port", "65536")]
    [InlineData("Mail:Port", "smtp")]
    [InlineData("Mail:Security", "ssl")]
    [InlineData("Mail:Security", "auto")]
    [InlineData("Mail:From", "inkpact")]
    [InlineData("Mail:From", "Inkpact")]
    [InlineData("Mail:From", "a@example.org, b@example.org")]
    [InlineData("Mail:From", "a@example.org\r\nBcc: b@example.org")]
    [InlineData("App:PublicUrl", "notes.example.org")]
    [InlineData("App:PublicUrl", "ftp://notes.example.org")]
    [InlineData("App:PublicUrl", "https://notes.example.org/inkpact")]
    [InlineData("App:PublicUrl", "https://notes.example.org/?a=b")]
    [InlineData("App:PublicUrl", "https://notes.example.org/#a")]
    [InlineData("App:PublicUrl", "https://me:secret@notes.example.org")]
    public void What_is_wrong_stops_the_app_and_is_named(string key, string value)
    {
        Refused((key, value)).ShouldStartWith(key);
    }
}
