using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Inkpact.Api.Mail;
using Inkpact.Api.Metrics;
using Inkpact.Api.Tests.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Inkpact.Api.Tests.Mail;

/// <summary>
/// One mail to a real mail server over a real connection (run 2.10): that it is encrypted or does not go, what the server can
/// refuse and how that is told, and that nothing in a mail can add a header or a receiver.
/// </summary>
public sealed class MailSenderTests : IAsyncDisposable
{
    private const string To = "robin@example.com";

    private readonly FakeMailServer _server = new();
    private readonly CapturingLogger<MailSender> _log = new();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    /// <param name="security">The setting.</param>
    /// <param name="trusted">Whether the server's certificate counts as one of a known authority.</param>
    /// <param name="login">The user name and password that are set.</param>
    /// <param name="from">The setting for the sender; null: the usual one.</param>
    /// <param name="publicUrl">The setting for the app's own address.</param>
    private MailSender Sender(
        string security = "starttls", bool trusted = true, (string Username, string Password)? login = null, string? from = null, string publicUrl = "https://notes.example.org")
    {
        var settings = _server.Settings(security, publicUrl);
        settings["Mail:From"] = from ?? settings["Mail:From"];
        if (login is var (username, password))
        {
            settings["Mail:Username"] = username;
            settings["Mail:Password"] = password;
        }

        var options = MailOptions.From(new ConfigurationBuilder().AddInMemoryCollection(settings!).Build());
        return new MailSender(options, TimeProvider.System, new ServerMetrics(new MetricsOptions()), _log)
        {
            CertificateCheck = trusted ? (_, certificate, _, _) => certificate!.GetCertHashString() == _server.Certificate.GetCertHashString() : null,
            TimeLimit = TimeSpan.FromSeconds(20),
        };
    }

    private static OutgoingMail Mail(string to = To, string subject = "Hello", string body = "A line.\n\nAnother.\n") => new(MailKinds.Test, to, subject, body);

    private static Task<MailResult> SendAsync(MailSender sender, OutgoingMail? mail = null) => sender.SendAsync(mail ?? Mail(), CancellationToken.None);

    // ---- encryption --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("starttls", true)]
    [InlineData("tls", true)]
    [InlineData("none", false)]
    public async Task A_mail_arrives_with_each_kind_of_security(string security, bool encrypted)
    {
        _server.Tls = security == "tls";

        (await SendAsync(Sender(security))).ShouldBe(MailResult.Taken);

        var mail = _server.Mails.ShouldHaveSingleItem();
        (mail.From, mail.Encrypted).ShouldBe(("inkpact@example.org", encrypted));
        mail.To.ShouldBe([To]);
        mail.Text.ShouldBe("A line.\n\nAnother.\n");
    }

    [Fact]
    public async Task Without_the_encryption_that_is_set_nothing_is_sent()
    {
        _server.OffersStartTls = false;

        (await SendAsync(Sender(login: ("me", "secret")))).ShouldBe(new MailResult(MailFailureReasons.NoEncryption));

        _server.Commands.ShouldAllBe(c => c.StartsWith("EHLO") || c == "QUIT");
    }

    [Fact]
    public async Task Speaking_tls_to_a_server_that_does_not_is_the_wrong_kind_of_security()
    {
        (await SendAsync(Sender("tls"))).Reason.ShouldBe(MailFailureReasons.NoEncryption);

        _server.Mails.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("starttls")]
    [InlineData("tls")]
    public async Task A_certificate_of_nobody_known_is_refused_before_the_login(string security)
    {
        _server.Tls = security == "tls";
        _server.Login = ("me", "secret");

        (await SendAsync(Sender(security, trusted: false, login: ("me", "secret")))).ShouldBe(new MailResult(MailFailureReasons.Certificate));

        _server.Mails.ShouldBeEmpty();
        _server.Commands.ShouldNotContain(c => c.StartsWith("AUTH"));
    }

    // ---- what the server refuses -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_right_login_is_taken_and_a_wrong_one_is_told()
    {
        _server.Login = ("me", "secret");

        (await SendAsync(Sender(login: ("me", "secret")))).ShouldBe(MailResult.Taken);
        _server.Mails.ShouldHaveSingleItem().LoggedIn.ShouldBeTrue();

        var refused = await SendAsync(Sender(login: ("me", "wrong")));
        refused.ShouldBe(new MailResult(MailFailureReasons.Credentials, 535));
        _log.Entries.ShouldContain(e => e.Message.StartsWith("Mail test not sent: credentials (the mail server's code: 535)"));
        (await SendAsync(Sender())).Reason.ShouldBe(MailFailureReasons.Credentials, "a server that wants a login, and none is set");
        _server.Mails.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("454 4.7.0 me: not now", 454)]
    [InlineData("421 4.3.0 closing", 421)]
    public async Task A_login_that_is_refused_for_now_is_tried_again_and_not_blamed_on_the_password(string answer, int code)
    {
        _server.Login = ("me", "secret");
        _server.LoginAnswer = answer;

        (await SendAsync(Sender(login: ("me", "secret")))).ShouldBe(new MailResult(MailFailureReasons.Refused, code, Later: true));
    }

    [Fact]
    public async Task A_server_that_takes_no_login_is_told_as_one()
    {
        (await SendAsync(Sender(login: ("me", "secret")))).Reason.ShouldBe(MailFailureReasons.Credentials);
    }

    [Theory]
    [InlineData("550 5.1.1 robin@example.com is not here", 550, false)]
    [InlineData("450 4.2.1 robin@example.com is busy", 450, true)]
    public async Task A_refused_address_is_told_with_the_code_only(string answer, int code, bool later)
    {
        _server.RecipientAnswer = answer;

        (await SendAsync(Sender())).ShouldBe(new MailResult(MailFailureReasons.RecipientRefused, code, later));

        _log.Entries.ShouldAllBe(e => !e.Message.Contains("robin"));
        _log.Entries.Select(e => e.Message).ShouldContain(m => m.StartsWith($"Mail test not sent: recipient_refused (the mail server's code: {code})"));
    }

    [Fact]
    public async Task A_refused_sender_a_refused_mail_and_a_server_that_wants_nobody_have_their_own_reasons()
    {
        _server.SenderAnswer = "553 not for you";
        (await SendAsync(Sender())).ShouldBe(new MailResult(MailFailureReasons.SenderRefused, 553));

        _server.SenderAnswer = null;
        _server.DataAnswer = "554 this is spam";
        (await SendAsync(Sender())).ShouldBe(new MailResult(MailFailureReasons.Refused, 554));

        _server.DataAnswer = "452 no room now";
        (await SendAsync(Sender())).ShouldBe(new MailResult(MailFailureReasons.Refused, 452, Later: true));

        _server.Greeting = "421 come back later";
        (await SendAsync(Sender())).ShouldBe(new MailResult(MailFailureReasons.Refused, 421, Later: true));
    }

    [Theory]
    [InlineData("CONNECT", "starttls")]
    [InlineData("TLS", "starttls")]
    [InlineData("TLS", "tls")]
    [InlineData("EHLO", "starttls")]
    [InlineData("RCPT", "starttls")]
    public async Task A_server_that_hangs_is_given_up(string at, string security)
    {
        _server.HangsAt = at;
        _server.Tls = security == "tls";
        var sender = Sender(security);
        sender.TimeLimit = TimeSpan.FromSeconds(1);

        (await SendAsync(sender).WaitAsync(TimeSpan.FromSeconds(20))).ShouldBe(new MailResult(MailFailureReasons.Timeout, Later: true));
    }

    [Fact]
    public async Task No_server_and_one_that_hangs_up_are_unreachable()
    {
        _server.DropsAt = "RCPT";
        (await SendAsync(Sender())).ShouldBe(new MailResult(MailFailureReasons.Unreachable, Later: true));

        var sender = Sender();
        await _server.DisposeAsync();
        (await SendAsync(sender)).ShouldBe(new MailResult(MailFailureReasons.Unreachable, Later: true));
    }

    [Theory]
    [InlineData("starttls")]
    [InlineData("tls")]
    public async Task One_that_hangs_up_while_encryption_is_set_up_is_unreachable_too(string security)
    {
        _server.DropsAt = "TLS";
        _server.Tls = security == "tls";

        (await SendAsync(Sender(security))).ShouldBe(new MailResult(MailFailureReasons.Unreachable, Later: true));
    }

    [Theory]
    [InlineData("TLS")]
    [InlineData("RCPT")]
    public async Task When_the_app_stops_it_does_not_count_as_a_failure(string at)
    {
        _server.HangsAt = at;
        using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Should.ThrowAsync<OperationCanceledException>(() => Sender().SendAsync(Mail(), stopping.Token));

        _log.Entries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("QUIT", null)]
    [InlineData(null, "QUIT")]
    public async Task A_mail_that_is_taken_is_sent_however_the_conversation_ends(string? hangs, string? drops)
    {
        (_server.HangsAt, _server.DropsAt) = (hangs, drops);
        var sender = Sender();
        sender.TimeLimit = TimeSpan.FromSeconds(3);

        (await SendAsync(sender).WaitAsync(TimeSpan.FromSeconds(20))).ShouldBe(MailResult.Taken);
    }

    // ---- what is in it -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task It_is_plain_text_and_says_nothing_of_the_machine_it_comes_from()
    {
        await SendAsync(Sender(), Mail(subject: "Eén mail", body: "Grüße.\n"));

        var mail = _server.Mails.ShouldHaveSingleItem();
        var message = mail.Message;
        message.Body.ShouldBeOfType<TextPart>().ContentType.MimeType.ShouldBe("text/plain");
        (message.Subject, mail.Text).ShouldBe(("Eén mail", "Grüße.\n"));
        message.From.ToString().ShouldBe("\"Inkpact\" <inkpact@example.org>");
        message.MessageId.ShouldEndWith("@example.org");
        message.Headers[HeaderId.AutoSubmitted].ShouldBe("auto-generated");
        HeadersOf(mail).ShouldBe(Headers);
        mail.Helo.ShouldBe("notes.example.org");
        mail.Raw.Replace("\r\n", "").ShouldNotContain('\n');
        mail.Raw.ShouldNotContain(Environment.MachineName, Case.Insensitive);
    }

    [Theory]
    [InlineData("http://[fd00::5]:8080", "inkpact@example.org", "[IPv6:fd00::5]", "@example.org")]
    [InlineData("http://192.168.1.5:8080", "inkpact@example.org", "[192.168.1.5]", "@example.org")]
    [InlineData("http://nas:8080", "inkpact@nas", "nas", "@nas")]
    [InlineData("https://bücher.example", "Inkpact <inkpact@bücher.example>", "xn--bcher-kva.example", "@xn--bcher-kva.example")]
    [InlineData("https://notes.example.org", "inkpact@[192.168.1.5]", "notes.example.org", "@[192.168.1.5]")]
    public async Task Every_address_that_may_be_set_makes_a_mail(string publicUrl, string from, string helo, string messageId)
    {
        (await SendAsync(Sender(publicUrl: publicUrl, from: from))).ShouldBe(MailResult.Taken);

        var mail = _server.Mails.ShouldHaveSingleItem();
        mail.Helo.ShouldBe(helo);
        mail.Message.MessageId.ShouldEndWith(messageId);
    }

    /// <summary>
    /// Every header a mail has, in the order of the alphabet, without the one that says how the text is encoded: a text that needs
    /// nothing has none.
    /// </summary>
    private static readonly string[] Headers =
        ["Auto-Submitted", "Content-Type", "Date", "From", "MIME-Version", "Message-Id", "Subject", "To"];

    /// <summary>The names as they are in the bytes, before the first empty line; a line that begins with a space belongs to the one before.</summary>
    private static IEnumerable<string> HeadersOf(ReceivedMail mail) =>
        mail.Raw.Split("\r\n").TakeWhile(line => line.Length > 0).Where(line => line[0] is not (' ' or '\t'))
            .Select(line => line.Split(':')[0]).Where(name => name != "Content-Transfer-Encoding").Order(StringComparer.Ordinal);

    /// <summary>Text with everything in it that means something in a mail or to a mail server.</summary>
    private static Gen<string> Nasty => Gen.Elements(
            "\r\n", "\n", "\r", "\0", "\u2028", "\u0085", ".", "\r\n.\r\n", "Bcc: eve@example.net", "To: eve@example.net", "RCPT TO:<eve@example.net>",
            "<", ">", ",", ";", "\"", "\\", "@", " ", "\t", "eve@example.net", "robin", "é", "=?utf-8?q?=0d=0aBcc:_eve@example.net?=", "a")
        .ArrayOf(8).Select(string.Concat);

    [Property(MaxTest = 500)]
    public Property Nothing_in_a_mail_adds_a_header_or_a_receiver() =>
        Prop.ForAll(
            (from to in Gen.OneOf(Gen.Constant(To), Nasty, Nasty.Select(n => $"robin{n}@example.com"), Nasty.Select(n => $"robin@example.com{n}"))
             from subject in Nasty
             from body in Nasty
             select (to, subject, body)).ToArbitrary(),
            mail =>
            {
                _server.Mails.Clear();
                _server.Commands.Clear();

                var result = SendAsync(Sender("none"), Mail(mail.to, mail.subject, mail.body)).GetAwaiter().GetResult();

                _server.Commands.Count(c => c.StartsWith("RCPT", StringComparison.OrdinalIgnoreCase)).ShouldBeLessThanOrEqualTo(1);
                if (!result.Sent)
                {
                    result.Reason.ShouldBe(MailFailureReasons.RecipientRefused);
                    _server.Mails.ShouldBeEmpty();
                    return;
                }

                var received = _server.Mails.ShouldHaveSingleItem();
                received.To.ShouldBe([mail.to]);
                HeadersOf(received).ShouldBe(Headers);
                received.Message.To.Mailboxes.Select(m => m.Address).ShouldBe([mail.to]);
            });
}
