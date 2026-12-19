using Inkpact.Api.Push;
using Microsoft.Extensions.Configuration;

namespace Inkpact.Api.Tests.Push;

/// <summary>Which push services the server may send to, and the subject it names itself by (run 2.6, decision 5).</summary>
public class PushOptionsTests
{
    private static PushOptions From(params (string Key, string? Value)[] settings) =>
        PushOptions.From(new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build());

    [Fact]
    public void Without_settings_the_browsers_push_services_are_allowed_and_there_is_no_subject()
    {
        var options = From();

        options.Subject.ShouldBeNull();
        options.AllowedHosts.ShouldBe(PushOptions.DefaultAllowedHosts);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc")]
    [InlineData("https://web.push.apple.com/QGuQ")]
    [InlineData("https://db5p.notify.windows.com/w/?token=abc")]
    [InlineData("https://FCM.googleapis.com/fcm/send/abc")]
    [InlineData("https://fcm.googleapis.com:443/fcm/send/abc")]
    public void An_endpoint_at_a_listed_push_service_is_allowed(string endpoint) =>
        From().IsAllowed(new Uri(endpoint)).ShouldBeTrue();

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc")] // not HTTPS
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc")] // another port
    [InlineData("https://user:secret@fcm.googleapis.com/fcm/send/abc")] // credentials in it
    [InlineData("https://evil.example/fcm/send/abc")] // not on the list
    [InlineData("https://fcm.googleapis.com.evil.example/abc")] // a listed name inside another host
    [InlineData("https://notify.windows.com/abc")] // a wildcard is a host below, not the name itself
    [InlineData("https://evilnotify.windows.com/abc")] // the wildcard's name without its dot
    [InlineData("https://127.0.0.1/abc")]
    [InlineData("https://[::1]/abc")]
    [InlineData("https://localhost/abc")]
    public void Any_other_endpoint_is_not_allowed(string endpoint) =>
        From().IsAllowed(new Uri(endpoint)).ShouldBeFalse();

    [Fact]
    public void A_configured_list_replaces_the_defaults_and_blank_entries_are_left_out()
    {
        var options = From(("Push:AllowedHosts:0", " Push.Example.org "), ("Push:AllowedHosts:1", ""), ("Push:AllowedHosts:2", "*.push.example.net"));

        options.AllowedHosts.ShouldBe(["push.example.org", "*.push.example.net"]);
        options.IsAllowed(new Uri("https://push.example.org/a")).ShouldBeTrue();
        options.IsAllowed(new Uri("https://eu.push.example.net/a")).ShouldBeTrue();
        options.IsAllowed(new Uri("https://fcm.googleapis.com/a")).ShouldBeFalse();
    }

    [Fact]
    public void Only_blank_entries_keep_the_defaults()
    {
        From(("Push:AllowedHosts:0", "")).AllowedHosts.ShouldBe(PushOptions.DefaultAllowedHosts);
    }

    [Theory]
    [InlineData("https://push.example.org/a")]
    [InlineData("*")]
    [InlineData("*.org")]
    [InlineData("localhost")]
    [InlineData("10.0.0.1")]
    [InlineData("push example.org")]
    public void An_entry_that_is_not_a_host_name_stops_the_app(string host)
    {
        Should.Throw<InvalidOperationException>(() => From(("Push:AllowedHosts:0", host))).Message.ShouldContain("Push:AllowedHosts");
    }

    [Theory]
    [InlineData("mailto:admin@example.org")]
    [InlineData("https://notes.example.org")]
    public void A_subject_is_a_mailto_or_https_address(string subject) =>
        From(("Push:Subject", subject)).Subject.ShouldBe(subject);

    [Theory]
    [InlineData("admin@example.org")]
    [InlineData("http://notes.example.org")]
    [InlineData("mailto:")]
    public void Another_subject_stops_the_app(string subject)
    {
        Should.Throw<InvalidOperationException>(() => From(("Push:Subject", subject))).Message.ShouldContain("Push:Subject");
    }

    [Fact]
    public void A_blank_subject_is_none() => From(("Push:Subject", "  ")).Subject.ShouldBeNull();
}
