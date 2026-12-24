using Inkpact.Api.Metrics;
using Microsoft.Extensions.Configuration;

namespace Inkpact.Api.Tests.Metrics;

/// <summary>The token of the metrics (run 2.10): none, or one that nobody guesses.</summary>
public class MetricsOptionsTests
{
    private static MetricsOptions Read(string? token) =>
        MetricsOptions.From(new ConfigurationBuilder().AddInMemoryCollection([new("Metrics:Token", token)]).Build());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Without_a_token_there_are_none_and_nothing_matches(string? token)
    {
        var options = Read(token);

        options.Enabled.ShouldBeFalse();
        foreach (var attempt in new[] { null, "", "  ", "0123456789abcdef" })
        {
            options.Matches(attempt).ShouldBeFalse();
        }
    }

    [Fact]
    public void Only_the_whole_token_matches()
    {
        var options = Read(" 0123456789abcdeF ");

        options.Enabled.ShouldBeTrue();
        options.Matches("0123456789abcdeF").ShouldBeTrue();
        foreach (var attempt in new[] { null, "", "0123456789abcde", "0123456789abcdef", "0123456789abcdeF0", " 0123456789abcdeF " })
        {
            options.Matches(attempt).ShouldBeFalse(attempt);
        }
    }

    [Theory]
    [InlineData("0123456789abcde")]
    [InlineData("0123456789 abcdef")]
    [InlineData("0123456789abcdéf")]
    [InlineData("0123456789\"abcdef")]
    [InlineData("0123456789\nabcdef")]
    public void A_short_one_or_one_that_no_header_carries_stops_the_app_without_repeating_it(string token)
    {
        var message = Should.Throw<InvalidOperationException>(() => Read(token)).Message;

        message.ShouldContain("Metrics:Token");
        message.ShouldNotContain(token);
    }
}
