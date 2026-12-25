using Inkpact.Api.Pages;

namespace Inkpact.Api.Tests.Pages;

public sealed class PageIconTests
{
    [Theory]
    [InlineData("📁")]
    [InlineData("👍🏽")] // a skin tone
    [InlineData("👩🏽‍🚀")] // joined
    [InlineData("👩🏻‍❤️‍💋‍👨🏼")] // the longest there is
    [InlineData("👨‍👩‍👧‍👦")]
    [InlineData("🏳️‍🌈")]
    [InlineData("🇳🇱")]
    [InlineData("🏴󠁧󠁢󠁥󠁮󠁧󠁿")] // England, with tags
    [InlineData("1️⃣")]
    [InlineData("#️⃣")]
    [InlineData("❤️")]
    public void One_emoji_is_an_icon_and_stays_as_it_is(string value) => PageIcon.Clean(value).ShouldBe(value);

    [Theory]
    [InlineData(" 📁\n", "📁")]
    [InlineData("❤", "❤️")]
    [InlineData("✈", "✈️")]
    public void White_space_goes_and_a_sign_of_text_is_shown_in_colour(string value, string expected) => PageIcon.Clean(value).ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a")]
    [InlineData("1")]
    [InlineData("#")]
    [InlineData("é")]
    [InlineData("日")]
    [InlineData(":)")]
    [InlineData("📁📁")]
    [InlineData("📁a")]
    [InlineData("a📁")]
    [InlineData("🇳")] // half a flag
    [InlineData("🇳🇱🇧🇪")]
    [InlineData("👩‍")] // joined to nothing
    [InlineData("‍👩")]
    [InlineData("👩‍a")]
    [InlineData("🏽")] // a skin tone alone
    [InlineData("️")]
    [InlineData("👍🏽🏽")]
    [InlineData("🏴󠁧󠁢")] // tags without their end
    [InlineData("<img src=x>")]
    [InlineData("👩‍👩‍👩‍👩‍👩‍👩‍👩‍👩‍👩‍👩‍👩‍👩")] // too long
    public void Anything_else_is_not(string? value) => PageIcon.Clean(value).ShouldBeNull();

    [Fact]
    public void Half_a_character_is_not()
    {
        PageIcon.Clean("\ud83d").ShouldBeNull();
        PageIcon.Clean("📁\ud83d").ShouldBeNull();
    }
}
