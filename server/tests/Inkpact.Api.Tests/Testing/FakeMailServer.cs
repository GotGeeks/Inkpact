using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace Inkpact.Api.Tests.Testing;

/// <summary>A mail as the server got it: the envelope, the bytes of the mail, and how it came.</summary>
public sealed record ReceivedMail(string From, IReadOnlyList<string> To, string Raw, string Helo, bool Encrypted, bool LoggedIn)
{
    public MimeMessage Message { get; } = MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(Raw)));

    public string Text => Message.TextBody!.ReplaceLineEndings("\n");
}

/// <summary>A mail server in the test process (run 2.10): it speaks as much SMTP as MailKit needs, and does wrong what a test asks.</summary>
public sealed partial class FakeMailServer : IAsyncDisposable
{
    private static readonly Lazy<X509Certificate2> OwnCertificate = new(() => MakeCertificate("localhost"));

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;

    public FakeMailServer()
    {
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>What it has taken, the oldest first.</summary>
    public ConcurrentQueue<ReceivedMail> Mails { get; } = new();

    /// <summary>Every command it was given, as it came.</summary>
    public ConcurrentQueue<string> Commands { get; } = new();

    public int Connections;

    public X509Certificate2 Certificate { get; set; } = OwnCertificate.Value;

    /// <summary>Encrypts from the first byte, as on port 465.</summary>
    public bool Tls { get; set; }

    public bool OffersStartTls { get; set; } = true;

    /// <summary>The only login it takes; null: it asks for none.</summary>
    public (string Username, string Password)? Login { get; set; }

    /// <summary>What it says to every login instead of looking at it.</summary>
    public string? LoginAnswer { get; set; }

    /// <summary>What it says instead of "220" when someone connects.</summary>
    public string? Greeting { get; set; }

    public string? SenderAnswer { get; set; }

    public string? RecipientAnswer { get; set; }

    /// <summary>What it says when it has the whole mail; it keeps the mail only without one.</summary>
    public string? DataAnswer { get; set; }

    /// <summary>The command it never answers; "CONNECT" before it says anything, "TLS" when encryption is to be set up.</summary>
    public string? HangsAt { get; set; }

    /// <summary>The command at which it hangs up; "TLS" when encryption is to be set up.</summary>
    public string? DropsAt { get; set; }

    /// <summary>The settings for an app that sends through this server, without encryption unless said otherwise.</summary>
    public Dictionary<string, string> Settings(string security = "none", string publicUrl = "https://notes.example.org") => new()
    {
        // Not "localhost": Windows tries its IPv6 address first, for two seconds.
        ["Mail:Host"] = "127.0.0.1",
        ["Mail:Port"] = Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Mail:Security"] = security,
        ["Mail:From"] = "Inkpact <inkpact@example.org>",
        ["App:PublicUrl"] = publicUrl,
    };

    public static X509Certificate2 MakeCertificate(string name, bool expired = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        var now = DateTimeOffset.UtcNow;
        using var made = request.CreateSelfSigned(now.AddDays(-30), expired ? now.AddDays(-1) : now.AddDays(30));
        // Windows' TLS takes no key that exists in memory only.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref Connections);
                _ = Task.Run(() => TalkAsync(client));
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Stopped.
        }
    }

    [GeneratedRegex("<(.*)>")]
    private static partial Regex Address();

    private async Task TalkAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            Stream stream = client.GetStream();
            var encrypted = false;
            async Task EncryptAsync()
            {
                if (HangsAt == "TLS")
                {
                    await Task.Delay(System.Threading.Timeout.Infinite, _stop.Token);
                }

                if (DropsAt == "TLS")
                {
                    // What the app says first is read, so that it sees the end of the connection and not a reset.
                    await stream.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, _stop.Token);
                    throw new IOException("hung up");
                }

                var tls = new SslStream(stream);
                await tls.AuthenticateAsServerAsync(Certificate);
                stream = tls;
                encrypted = true;
            }

            async Task SayAsync(string line) => await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), _stop.Token);

            async Task<string?> HearAsync()
            {
                var line = new MemoryStream();
                var one = new byte[1];
                while (await stream.ReadAsync(one, _stop.Token) == 1)
                {
                    line.WriteByte(one[0]);
                    if (one[0] == '\n' && line.Length >= 2 && line.GetBuffer()[line.Length - 2] == '\r')
                    {
                        return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length - 2);
                    }
                }

                return null;
            }

            if (Tls)
            {
                await EncryptAsync();
            }

            if (HangsAt == "CONNECT")
            {
                await Task.Delay(System.Threading.Timeout.Infinite, _stop.Token);
            }

            await SayAsync(Greeting ?? "220 mail.example.org ready");
            var (helo, from, loggedIn) = ("", "", false);
            var to = new List<string>();
            while (await HearAsync() is { } line)
            {
                Commands.Enqueue(line);
                var command = line.Split(' ', ':')[0].ToUpperInvariant();
                if (command == HangsAt)
                {
                    await Task.Delay(System.Threading.Timeout.Infinite, _stop.Token);
                }

                if (command == DropsAt)
                {
                    return;
                }

                switch (command)
                {
                    case "EHLO":
                        helo = line[5..];
                        await SayAsync("250-mail.example.org");
                        if (OffersStartTls && !encrypted)
                        {
                            await SayAsync("250-STARTTLS");
                        }

                        if (Login is not null)
                        {
                            await SayAsync("250-AUTH PLAIN");
                        }

                        await SayAsync("250 8BITMIME");
                        break;
                    case "STARTTLS":
                        await SayAsync("220 go ahead");
                        await EncryptAsync();
                        break;
                    case "AUTH":
                        var given = Encoding.UTF8.GetString(Convert.FromBase64String(line.Split(' ')[2])).Split('\0');
                        loggedIn = Login == (given[1], given[2]);
                        await SayAsync(LoginAnswer ?? (loggedIn ? "235 welcome" : $"535 5.7.8 {given[1]} is not known here"));
                        break;
                    case "MAIL":
                        from = Address().Match(line).Groups[1].Value;
                        to.Clear();
                        await SayAsync(Login is not null && !loggedIn ? "530 5.7.0 log in first" : SenderAnswer ?? "250 ok");
                        break;
                    case "RCPT":
                        to.Add(Address().Match(line).Groups[1].Value);
                        await SayAsync(RecipientAnswer ?? "250 ok");
                        break;
                    case "DATA":
                        await SayAsync("354 go on");
                        var mail = new StringBuilder();
                        while (await HearAsync() is { } text && text != ".")
                        {
                            mail.Append(text.StartsWith('.') ? text[1..] : text).Append("\r\n");
                        }

                        if (DataAnswer is null)
                        {
                            Mails.Enqueue(new ReceivedMail(from, [.. to], mail.ToString(), helo, encrypted, loggedIn));
                        }

                        await SayAsync(DataAnswer ?? "250 taken");
                        break;
                    case "RSET" or "NOOP":
                        await SayAsync("250 ok");
                        break;
                    case "QUIT":
                        await SayAsync("221 bye");
                        return;
                    default:
                        await SayAsync("502 not here");
                        break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
        {
            // The app hung up, does not trust the certificate, or the test is over.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
    }
}
