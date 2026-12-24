using System.Text.RegularExpressions;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Security;

/// <summary>
/// The server talks to four kinds of other hosts and no more (architecture, "Requests to other hosts"). A fifth has to be added here
/// too, where someone looks at who decides its address and what goes along.
/// </summary>
public partial class OutgoingRequestsTests
{
    [Fact]
    public void Only_the_four_places_that_were_looked_at_connect_to_another_host()
    {
        string[] reviewed =
        [
            "server/src/Inkpact.Api/Auth/Oidc/OidcSetup.cs", // the identity provider: HTTPS only, no redirect followed
            "server/src/Inkpact.Api/Mail/MailSender.cs", // the mail server from the settings
            "server/src/Inkpact.Api/Push/PushSetup.cs", // push services: only hosts on Push:AllowedHosts, no redirect followed
            "server/src/Inkpact.Api/Versions/UpdateCheck.cs", // GitHub's list of releases: a fixed address
        ];

        var connecting = RepositoryFiles.Below("server/src", "*.cs").Where(file => Connects().IsMatch(RepositoryFiles.Read(file)));

        connecting.ShouldBe(reviewed);
    }

    /// <summary>What makes a connection, or the client for one; not the type of a client that someone else made.</summary>
    [GeneratedRegex(@"new (HttpClient|HttpClientHandler|SocketsHttpHandler|SmtpClient|TcpClient|UdpClient|Socket|ClientWebSocket)\b|\bAddHttpClient\b|\bWebRequest\b|\bDns\.")]
    private static partial Regex Connects();
}
