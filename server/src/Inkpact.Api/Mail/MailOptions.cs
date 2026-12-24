using System.Globalization;
using MimeKit;

namespace Inkpact.Api.Mail;

/// <summary>How the connection to the mail server is kept private.</summary>
public enum MailSecurity
{
    /// <summary>Starts in the clear and turns encryption on before anything is said (port 587). Fails when the server does not offer it.</summary>
    StartTls,

    /// <summary>Encrypted from the first byte (port 465).</summary>
    Tls,

    /// <summary>Not at all: for a relay on the own network, which takes no password.</summary>
    None,
}

/// <summary>
/// The mail server Inkpact sends through (run 2.10), and the address people use Inkpact at, which the links in a mail lead to. That
/// one is a setting, as the address in a request is whatever its sender made it. Read and checked at start-up, so half a
/// configuration stops the app with a line that says what is missing. Without any of it no mail is sent.
/// </summary>
public sealed class MailOptions
{
    public const string SectionName = "Mail";
    public const string PublicUrlKey = "App:PublicUrl";

    /// <summary>The mail server; null when there is none, and then nothing sends mail.</summary>
    public string? Host { get; private init; }

    public int Port { get; private init; } = 587;

    public MailSecurity Security { get; private init; }

    public string? Username { get; private init; }

    public string? Password { get; private init; }

    /// <summary>Who the mails are from.</summary>
    public MailboxAddress? Sender { get; private init; }

    /// <summary>The address people use, such as <c>https://notes.example.org</c>: without a slash at the end.</summary>
    public string PublicUrl { get; private init; } = "";

    /// <summary>The host in <see cref="PublicUrl"/>: what the app calls itself to the mail server.</summary>
    public string PublicHost { get; private init; } = "";

    /// <summary>Off only in tests, which send what is waiting themselves.</summary>
    public bool DeliveryEnabled { get; private init; } = true;

    public bool Enabled => Host is not null;

    public static MailOptions From(IConfiguration config)
    {
        var section = config.GetSection(SectionName);
        // Unraid passes a template's field even when it is left empty: a blank value is not set.
        string? Read(string key) => section[key]?.Trim() is { Length: > 0 } value ? value : null;

        var host = Read("Host");
        var from = Read("From");
        var username = Read("Username");
        // As it is: a password may begin or end with a space.
        var password = string.IsNullOrWhiteSpace(section["Password"]) ? null : section["Password"];
        var publicUrl = config[PublicUrlKey]?.Trim() is { Length: > 0 } url ? url : null;
        if (host is null && from is null && username is null && password is null && publicUrl is null)
        {
            return new MailOptions();
        }

        foreach (var (key, value) in new[] { ($"{SectionName}:Host", host), ($"{SectionName}:From", from), (PublicUrlKey, publicUrl) })
        {
            if (value is null)
            {
                throw new InvalidOperationException($"{key} is not set, while other settings for mail are. Set {SectionName}:Host, {SectionName}:From and {PublicUrlKey}, or none of the settings for mail.");
            }
        }

        if (username is null != password is null)
        {
            throw new InvalidOperationException($"{SectionName}:Username and {SectionName}:Password belong together: set both, or neither.");
        }

        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            throw new InvalidOperationException($"{SectionName}:Host must be the name of the mail server only, such as smtp.example.org.");
        }

        var port = 587;
        if (Read("Port") is { } typedPort
            && (!int.TryParse(typedPort, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            throw new InvalidOperationException($"{SectionName}:Port must be a number from 1 to 65535.");
        }

        var security = Read("Security")?.ToLowerInvariant() switch
        {
            null or "starttls" => MailSecurity.StartTls,
            "tls" => MailSecurity.Tls,
            "none" => MailSecurity.None,
            _ => throw new InvalidOperationException($"{SectionName}:Security must be starttls, tls or none."),
        };
        if (security == MailSecurity.None && password is not null)
        {
            throw new InvalidOperationException($"{SectionName}:Security is none, which would send {SectionName}:Password over the network for anyone to read. Use starttls or tls, or a mail server that takes no password.");
        }

        if (!MailboxAddress.TryParse(from, out var sender) || !IsPlain(sender.Address) || from!.Any(char.IsControl))
        {
            throw new InvalidOperationException($"{SectionName}:From must be an email address, such as inkpact@example.org or \"Inkpact <inkpact@example.org>\".");
        }

        if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
            || address.UserInfo.Length > 0 || address.AbsolutePath != "/" || address.Query.Length > 0 || address.Fragment.Length > 0)
        {
            throw new InvalidOperationException($"{PublicUrlKey} must be the address people open Inkpact at, such as https://notes.example.org, with nothing after it.");
        }

        return new MailOptions
        {
            Host = host,
            Port = port,
            Security = security,
            Username = username,
            Password = password,
            Sender = sender,
            PublicUrl = address.GetLeftPart(UriPartial.Authority),
            PublicHost = address.IdnHost,
            DeliveryEnabled = section.GetValue("DeliveryEnabled", true),
        };
    }

    /// <summary>
    /// One address as a mail server takes it, without anything that could end the line it stands on or begin another address.
    /// Everything a mail is sent to or from goes through here.
    /// </summary>
    internal static bool IsPlain(string address)
    {
        var at = address.LastIndexOf('@');
        return at > 0 && at < address.Length - 1
            && !address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '<' or '>' or ',' or ';' or '"' or '\\');
    }
}
