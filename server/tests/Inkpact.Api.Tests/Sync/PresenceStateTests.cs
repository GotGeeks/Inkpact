using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Sync;

/// <summary>What the hub keeps of a state a client sends (run 2.7): the caret, when it is one, and nothing else.</summary>
public class PresenceStateTests
{
    [Fact]
    public void A_caret_is_kept_and_written_again_from_its_numbers()
    {
        PresenceState.TryRead($$$"""{"cursor":{{{SeenPresence.Cursor}}},"user":{"name":"Maria"},"lastSelection":{"x":1}}""", out var cursor).ShouldBeTrue();

        cursor.ShouldBe("""{"anchor":{"item":{"client":7,"clock":3},"assoc":0},"head":{"item":{"client":7,"clock":9},"assoc":-1}}""");
    }

    [Theory]
    [InlineData("""{"tname":"content"}""", """{"tname":"content","assoc":0}""")]
    [InlineData("""{"type":{"client":1,"clock":2,"extra":"x"},"assoc":0,"extra":"x"}""", """{"type":{"client":1,"clock":2},"assoc":0}""")]
    [InlineData("""{"item":{"client":9007199254740991,"clock":0}}""", """{"item":{"client":9007199254740991,"clock":0},"assoc":0}""")]
    public void Every_kind_of_position_is_understood(string sent, string kept)
    {
        PresenceState.TryRead(SeenPresence.StateWithCaret(sent, sent), out var cursor).ShouldBeTrue();

        cursor.ShouldBe(SeenPresence.Caret(kept, kept));
    }

    /// <summary>Yjs throws on some of these, in the editor of everyone who is sent them.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("7")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("""{"item":null,"type":null,"tname":null}""")]
    [InlineData("""{"item":7}""")]
    [InlineData("""{"item":{"client":1}}""")]
    [InlineData("""{"item":{"client":-1,"clock":0}}""")]
    [InlineData("""{"item":{"client":1.5,"clock":0}}""")]
    [InlineData("""{"item":{"client":"1","clock":0}}""")]
    [InlineData("""{"item":{"client":9007199254740992,"clock":0}}""")]
    [InlineData("""{"item":{"client":1,"clock":0},"assoc":"left"}""")]
    [InlineData("""{"item":{"client":1,"clock":0},"assoc":1e30}""")]
    [InlineData("""{"tname":""}""")]
    [InlineData("""{"tname":7}""")]
    [InlineData("""{"tname":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    public void A_position_that_is_not_one_leaves_the_client_there_without_a_caret(string position)
    {
        const string Good = """{"tname":"content"}""";

        PresenceState.TryRead(SeenPresence.StateWithCaret(position, Good), out var cursor).ShouldBeTrue();
        cursor.ShouldBeNull();
        PresenceState.TryRead(SeenPresence.StateWithCaret(Good, position), out cursor).ShouldBeTrue();
        cursor.ShouldBeNull();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"cursor":null}""")]
    [InlineData("""{"cursor":7}""")]
    [InlineData("""{"cursor":{}}""")]
    public void A_client_can_be_there_without_a_caret(string state)
    {
        PresenceState.TryRead(state, out var cursor).ShouldBeTrue();

        cursor.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("7")]
    [InlineData("[]")]
    [InlineData("\"new\"")]
    [InlineData("{")]
    [InlineData("{} {}")]
    [InlineData("""{"cursor":{"anchor":{"tname":"\ud800"},"head":{"tname":"\ud800"}}}""")]
    public void A_state_that_is_not_an_object_is_no_state(string state) => PresenceState.TryRead(state, out _).ShouldBeFalse();

    [Fact]
    public void A_state_longer_than_the_limit_is_not_read()
    {
        static string State(int length) => $$"""{"x":"{{new string('a', length - 8)}}"}""";

        PresenceState.TryRead(State(PresenceState.MaxStateLength), out _).ShouldBeTrue();
        PresenceState.TryRead(State(PresenceState.MaxStateLength + 1), out _).ShouldBeFalse();
    }

    [Fact]
    public void A_name_is_text_whatever_is_in_it()
    {
        const string Name = "\"},\"who\":{\"key\":\"x\" </script> Zoë 🙂";

        var seen = SeenPresence.Of(new AwarenessEntry(1, 1, PresenceState.Encode("key", guest: false, Name, cursor: null)));

        seen.ShouldBe(new SeenPresence(1, 1, "key", "person", Name, HasCursor: false));
    }
}
