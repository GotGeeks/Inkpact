using Inkpact.Api.Import;

namespace Inkpact.Api.Tests.Import;

/// <summary>What the <c>icon</c> field of a Joplin notebook gives (issue 54).</summary>
public sealed class JexIconTests
{
    [Theory]
    [InlineData("""{"type":1,"emoji":"📁","name":"file_folder","dataUrl":""}""", "📁")]
    [InlineData("""{"emoji":"📁","name":"file_folder","dataUrl":""}""", "📁")]
    [InlineData("""{"emoji":"📁"}""", "📁")]
    [InlineData("", "")]
    [InlineData("{}", "")]
    [InlineData("""{"type":1,"emoji":"","name":"","dataUrl":""}""", "")]
    [InlineData("""{"type":2,"emoji":"","name":"","dataUrl":"data:image/png;base64,iVBORw0KGgo="}""", "other")]
    [InlineData("""{"type":2,"emoji":"📁","name":"","dataUrl":"data:image/png;base64,iVBORw0KGgo="}""", "other")]
    [InlineData("""{"type":3,"emoji":"","name":"fas fa-folder","dataUrl":""}""", "other")]
    [InlineData("""{"type":1,"emoji":"folder"}""", "other")]
    [InlineData("""{"type":1,"emoji":"\ud83d"}""", "other")]
    [InlineData("""{"type":"1","emoji":5}""", "")]
    [InlineData("""{"type":1.5,"emoji":"📁"}""", "📁")]
    [InlineData("[]", "other")]
    [InlineData("📁", "other")]
    [InlineData("""{"emoji":"📁""", "other")]
    public void The_field_gives_an_emoji_none_or_something_a_page_cannot_have(string json, string expected) =>
        JexIcon.Read(json).ShouldBe(expected);
}
