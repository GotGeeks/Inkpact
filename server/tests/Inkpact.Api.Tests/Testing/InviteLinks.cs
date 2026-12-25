using System.Net.Http.Json;
using Inkpact.Api.Permissions;

namespace Inkpact.Api.Tests.Testing;

/// <summary>The link of an invite as its page uses it: the key after the <c>#</c>, and only ever in the body of a request (run 2.10a).</summary>
internal static class InviteLinks
{
    /// <summary>The key in a link; fails for a link that has it anywhere else.</summary>
    public static string TokenOf(string url)
    {
        var link = new Uri(url);
        link.PathAndQuery.ShouldBe("/invite");
        link.Fragment.Length.ShouldBe(1 + 43);
        return link.Fragment[1..];
    }

    public static async Task<string> TokenOfAsync(HttpResponseMessage created) =>
        TokenOf((await created.Content.ReadFromJsonAsync<InviteCreated>())!.Link);

    public static Task<HttpResponseMessage> OpenInviteAsync(this HttpClient client, string token) =>
        client.PostJsonAsync("/api/invites/open", new { token });

    public static async Task<InviteDetails> ReadInviteAsync(this HttpClient client, string token)
    {
        var response = await client.OpenInviteAsync(token);
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<InviteDetails>())!;
    }

    public static Task<HttpResponseMessage> AcceptInviteAsync(this HttpClient client, string token) =>
        client.PostJsonAsync("/api/invites/accept", new { token });
}
