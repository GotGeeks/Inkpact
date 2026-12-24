using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using Inkpact.Api.Metrics;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using MimeKit.Utils;

namespace Inkpact.Api.Mail;

/// <summary>
/// What kind of mail it is, for the log: fixed words. No constant here has "password" in its name, as CodeQL takes a value of such a
/// name for a password, and the log line for a leak.
/// </summary>
public static class MailKinds
{
    public const string ResetLink = "password_reset";
    public const string ChangeNotice = "password_changed";
    public const string ConfirmLink = "email_confirm";
    public const string MovedNotice = "email_changed";
    public const string Reminder = "reminder";
    public const string Test = "test";
}

/// <summary>Why a mail was not taken: fixed words, which the administrator's page has a text for.</summary>
public static class MailFailureReasons
{
    /// <summary>No connection, or it broke.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>The server took longer than <see cref="MailSender.Timeout"/>.</summary>
    public const string Timeout = "timeout";

    /// <summary>The server does not encrypt the connection in the way that is set.</summary>
    public const string NoEncryption = "no_encryption";

    /// <summary>The server's certificate is not right.</summary>
    public const string Certificate = "certificate";

    /// <summary>The user name or password is refused, or one is asked for that is not set.</summary>
    public const string Credentials = "credentials";

    /// <summary>The server does not send for <c>Mail:From</c>.</summary>
    public const string SenderRefused = "sender_refused";

    /// <summary>The server does not take mail for the receiver. Often about that address only, but some servers also say it here when they do not send for <c>Mail:From</c>.</summary>
    public const string RecipientRefused = "recipient_refused";

    /// <summary>The server refused something else.</summary>
    public const string Refused = "refused";

    public const string Failed = "failed";

    public static readonly IReadOnlyList<string> All =
        [Unreachable, Timeout, NoEncryption, Certificate, Credentials, SenderRefused, RecipientRefused, Refused, Failed];
}

/// <summary>A mail as it goes out: plain text, to one address.</summary>
public sealed record OutgoingMail(string Kind, string To, string Subject, string Body);

/// <param name="Reason">One of <see cref="MailFailureReasons"/>; null when the mail was taken.</param>
/// <param name="Code">The number the mail server answered with, where it did.</param>
/// <param name="Later">Whether it may work later on: no answer, or one that says so.</param>
public sealed record MailResult(string? Reason, int? Code = null, bool Later = false)
{
    public static readonly MailResult Taken = new((string?)null);

    public bool Sent => Reason is null;
}

/// <summary>
/// Hands one mail to the mail server (run 2.10), with MailKit. What the server says in words goes nowhere, as it can repeat the
/// address: only its number does. Nothing goes out unencrypted unless that is what is set.
/// </summary>
public sealed class MailSender(MailOptions options, TimeProvider time, ServerMetrics metrics, ILogger<MailSender> logger)
{
    /// <summary>For the whole of it: a server that hangs holds up the mails behind this one.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private enum Step
    {
        Connect,
        LogIn,
        Send,
    }

    /// <summary>For the tests, whose server has a certificate that nobody knows. Null: the system decides.</summary>
    internal RemoteCertificateValidationCallback? CertificateCheck { get; set; }

    internal TimeSpan TimeLimit { get; set; } = Timeout;

    public async Task<MailResult> SendAsync(OutgoingMail mail, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await TrySendAsync(mail, cancellationToken);
        metrics.Mail(result);
        var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (result.Sent)
        {
            logger.LogInformation("Mail {Kind} sent in {Elapsed} ms", mail.Kind, elapsed);
        }
        else
        {
            logger.LogWarning("Mail {Kind} not sent: {Reason} (the mail server's code: {Code}), after {Elapsed} ms", mail.Kind, result.Reason, result.Code, elapsed);
        }

        return result;
    }

    private async Task<MailResult> TrySendAsync(OutgoingMail mail, CancellationToken cancellationToken)
    {
        if (!MailOptions.IsPlain(mail.To))
        {
            return new MailResult(MailFailureReasons.RecipientRefused);
        }

        var step = Step.Connect;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeLimit);
        using var client = new SmtpClient
        {
            // What the app calls itself; MailKit's own choice is the address inside the container.
            LocalDomain = options.PublicHost,
            // Asking the certificate's authority about it is another request to another host for each mail, and one that does not
            // answer would stop the mail. No browser or HTTP client of .NET does it by default either.
            CheckCertificateRevocation = false,
            ServerCertificateValidationCallback = CertificateCheck,
        };
        try
        {
            using var message = Compose(mail);
            await client.ConnectAsync(
                options.Host!,
                options.Port,
                options.Security switch
                {
                    MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                    MailSecurity.None => SecureSocketOptions.None,
                    _ => SecureSocketOptions.StartTls,
                },
                limit.Token);
            if (options.Password is not null)
            {
                step = Step.LogIn;
                await client.AuthenticateAsync(options.Username!, options.Password, limit.Token);
            }

            step = Step.Send;
            await client.SendAsync(message, limit.Token);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception exception)
        {
            // By the limit and not by the exception: MailKit packs what stops it while encryption is set up into one of its own.
            return limit.IsCancellationRequested ? new MailResult(MailFailureReasons.Timeout, Later: true) : Failed(step, exception);
        }

        try
        {
            await client.DisconnectAsync(quit: true, limit.Token);
        }
        catch (Exception)
        {
            // The mail is taken: how the conversation ends does not matter, and trying again would send it twice.
        }

        return MailResult.Taken;
    }

    internal MimeMessage Compose(OutgoingMail mail)
    {
        var message = new MimeMessage
        {
            Subject = mail.Subject,
            Date = time.GetUtcNow(),
            // With the sender's domain, which is always one that may stand here: the app's own address can be a bare IPv6 one.
            MessageId = MimeUtils.GenerateMessageId(options.Sender!.Domain),
            // Text only: no picture or page that tells who opened it.
            Body = new TextPart("plain") { Text = mail.Body },
        };
        message.From.Add(options.Sender);
        message.To.Add(new MailboxAddress(null, mail.To));
        // Asks "I am on holiday" programs not to answer (RFC 3834).
        message.Headers.Add(HeaderId.AutoSubmitted, "auto-generated");
        return message;
    }

    /// <summary>The exception in fixed words. It is never logged itself: its text can be the mail server's, with the address in it.</summary>
    private MailResult Failed(Step step, Exception exception)
    {
        switch (exception)
        {
            case SslHandshakeException { InnerException: IOException or SocketException }:
                // It broke while encryption was set up, which says nothing about whether the server can.
                return new MailResult(MailFailureReasons.Unreachable, Later: true);
            case SslHandshakeException handshake:
                return new MailResult(handshake.ServerCertificate is null ? MailFailureReasons.NoEncryption : MailFailureReasons.Certificate);
            case SmtpCommandException refused:
                return Refused(step, refused);
            case AuthenticationException { InnerException: SmtpCommandException refused }:
                return Refused(Step.LogIn, refused);
            case AuthenticationException or SaslException or ServiceNotAuthenticatedException:
                return new MailResult(MailFailureReasons.Credentials);
            case NotSupportedException:
                // Encryption that is not offered, a login that is not, or an address with letters the server does not take.
                return new MailResult(step switch
                {
                    Step.Connect => MailFailureReasons.NoEncryption,
                    Step.LogIn => MailFailureReasons.Credentials,
                    _ => MailFailureReasons.RecipientRefused,
                });
            case SocketException or IOException or ProtocolException:
                return new MailResult(MailFailureReasons.Unreachable, Later: true);
            default:
                logger.LogError("Sending a mail failed with {Exception}", exception.GetType().Name);
                return new MailResult(MailFailureReasons.Failed, Later: true);
        }
    }

    private static MailResult Refused(Step step, SmtpCommandException refused)
    {
        var code = (int)refused.StatusCode;
        var later = code is >= 400 and < 500;
        return new MailResult(
            (step, refused.ErrorCode) switch
            {
                // A login that is refused for now says nothing about the user name and the password.
                (Step.LogIn, _) => later ? MailFailureReasons.Refused : MailFailureReasons.Credentials,
                (_, SmtpErrorCode.SenderNotAccepted) => MailFailureReasons.SenderRefused,
                (_, SmtpErrorCode.RecipientNotAccepted) => MailFailureReasons.RecipientRefused,
                _ => MailFailureReasons.Refused,
            },
            code,
            later);
    }
}
