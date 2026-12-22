using System.Text;
using Inkpact.Api.Sync;
using Inkpact.Api.Tests.Testing;

namespace Inkpact.Api.Tests.Sync;

public class AwarenessCacheTests
{
    private const string There = "{}";

    private static readonly PresenceIdentity Alice = PresenceIdentity.Person(Guid.NewGuid(), "Alice");
    private static readonly PresenceIdentity Bob = PresenceIdentity.Person(Guid.NewGuid(), "Bob");
    private static readonly PresenceIdentity Guest = PresenceIdentity.Guest("session-handle");

    // Connections.
    private readonly object _alice = new();
    private readonly object _bob = new();
    private readonly object _guest = new();

    private readonly AwarenessCache _cache = new();

    private static AwarenessEntry Gone(ulong clientId, ulong clock) => new(clientId, clock, AwarenessEntry.Removed);

    private IReadOnlyList<SeenPresence> Everyone(bool forGuest = false) =>
        _cache.EncodeAll(forGuest) is { } all ? [.. SeenPresence.Read(all).OrderBy(e => e.ClientId)] : [];

    [Fact]
    public void An_entry_round_trips_through_the_y_protocols_format()
    {
        AwarenessEntry[] entries = [new(1, 2, """{"a":1}"""), new(3, 4, AwarenessEntry.Removed)];

        AwarenessEntry.Parse(AwarenessEntry.Encode(entries)).ShouldBe(entries);
    }

    [Fact]
    public void Trailing_bytes_after_the_entries_are_refused()
    {
        Should.Throw<ProtocolException>(() => AwarenessEntry.Parse((byte[])[.. AwarenessEntry.Encode([new(1, 1, "{}")]), 0]));
    }

    [Fact]
    public void The_server_says_who_it_is_whatever_the_client_claims()
    {
        var change = _cache.Apply(
            [new(1, 1, $$$"""{"who":{"key":"x","kind":"guest","name":"Bob"},"user":{"name":"Bob"},"cursor":{{{SeenPresence.Cursor}}}}""")], _alice, Alice);

        var expected = new SeenPresence(1, 1, Alice.UserId!.Value.ToString(), "person", "Alice", HasCursor: true);
        SeenPresence.Read(change!.ForMembers).ShouldBe([expected]);
        Everyone().ShouldBe([expected]);
    }

    [Fact]
    public void A_guest_is_told_that_someone_is_there_and_not_who()
    {
        var person = _cache.Apply([new(1, 1, There)], _alice, Alice)!;
        var guest = _cache.Apply([new(2, 1, There)], _guest, Guest)!;

        foreach (var sent in new[] { person.ForGuests, guest.ForGuests, _cache.EncodeAll(forGuest: true)! })
        {
            var text = Encoding.UTF8.GetString(sent);
            text.ShouldNotContain("Alice");
            text.ShouldNotContain(Alice.UserId!.Value.ToString());
            text.ShouldNotContain("session-handle");
        }

        Everyone(forGuest: true).Select(e => (e.Kind, e.Name)).ShouldBe([("person", null), ("guest", null)]);

        // Nor do members get the handle of a guest's session, which is made from its cookie.
        Encoding.UTF8.GetString(_cache.EncodeAll(forGuest: false)!).ShouldNotContain("session-handle");
        Everyone().Select(e => (e.Kind, e.Name)).ShouldBe([("person", "Alice"), ("guest", null)]);
    }

    [Fact]
    public void The_devices_of_one_person_have_one_key_and_others_have_another()
    {
        var tablet = new object();
        _cache.Apply([new(1, 1, There)], _alice, Alice);
        _cache.Apply([new(2, 1, There)], tablet, Alice);
        _cache.Apply([new(3, 1, There)], _bob, Bob);

        foreach (var keys in new[] { Everyone().Select(e => e.Key).ToList(), Everyone(forGuest: true).Select(e => e.Key).ToList() })
        {
            keys[1].ShouldBe(keys[0]);
            keys[2].ShouldNotBe(keys[0]);
        }

        // Someone who left and came back is the same one to a guest.
        var before = Everyone(forGuest: true)[2].Key;
        _cache.RemoveOwner(_bob);
        _cache.Apply([new(4, 1, There)], _bob, Bob);
        Everyone(forGuest: true)[2].Key.ShouldBe(before);
    }

    [Fact]
    public void A_newer_clock_replaces_an_older_one_and_an_older_or_equal_one_is_ignored()
    {
        _cache.Apply([new(1, 5, There)], _alice, Alice);

        _cache.Apply([new(1, 4, $$"""{"cursor":{{SeenPresence.Cursor}}}""")], _alice, Alice).ShouldBeNull();
        _cache.Apply([new(1, 5, $$"""{"cursor":{{SeenPresence.Cursor}}}""")], _alice, Alice).ShouldBeNull();
        Everyone().Single().HasCursor.ShouldBeFalse();

        _cache.Apply([new(1, 6, $$"""{"cursor":{{SeenPresence.Cursor}}}""")], _alice, Alice).ShouldNotBeNull();
        Everyone().Single().ShouldSatisfyAllConditions(e => e.Clock.ShouldBe(6ul), e => e.HasCursor.ShouldBeTrue());
    }

    [Theory]
    [InlineData(1)] // a caller that leaves
    [InlineData(2)] // y-protocols applies a null state at an equal clock too
    public void A_null_state_removes_the_client_at_its_own_or_a_newer_clock(ulong clock)
    {
        _cache.Apply([new(1, 1, There)], _alice, Alice);

        var change = _cache.Apply([Gone(1, clock)], _alice, Alice)!;

        AwarenessEntry.Parse(change.ForMembers).ShouldBe([Gone(1, clock)]);
        AwarenessEntry.Parse(change.ForGuests).ShouldBe([Gone(1, clock)]);
        _cache.EncodeAll(forGuest: false).ShouldBeNull();
        _cache.RemoveOwner(_alice).ShouldBeNull();
    }

    [Fact]
    public void Nobody_changes_or_removes_the_entry_of_someone_else()
    {
        _cache.Apply([new(1, 1, There)], _alice, Alice);
        _cache.Apply([new(2, 1, There)], _bob, Bob);
        var before = Everyone();

        // y-protocols sends the removal of a peer it has not heard from: at the same clock.
        _cache.Apply([Gone(1, 1)], _bob, Bob).ShouldBeNull();
        _cache.Apply([Gone(1, 99)], _bob, Bob).ShouldBeNull();
        _cache.Apply([new(1, 99, There)], _bob, Bob).ShouldBeNull();
        _cache.Apply([Gone(3, 1)], _bob, Bob).ShouldBeNull();

        Everyone().ShouldBe(before);
    }

    [Fact]
    public void A_reconnect_takes_over_its_entry_and_the_old_connection_takes_nothing_away_when_it_goes()
    {
        var reconnected = new object();
        _cache.Apply([new(1, 5, There)], _alice, Alice);

        // Not at the clock it had: that is no news. Nor may another tab of the same person say that this one left.
        _cache.Apply([new(1, 5, There)], reconnected, Alice).ShouldBeNull();
        _cache.Apply([Gone(1, 6)], reconnected, Alice).ShouldBeNull();
        _cache.Apply([new(1, 6, There)], reconnected, Alice).ShouldNotBeNull();

        _cache.RemoveOwner(_alice).ShouldBeNull();
        Everyone().Single().Clock.ShouldBe(6ul);
        AwarenessEntry.Parse(_cache.RemoveOwner(reconnected)!).ShouldBe([Gone(1, 6)]);
    }

    [Fact]
    public void A_guest_takes_over_only_the_entry_of_their_own_session()
    {
        _cache.Apply([new(1, 1, There)], _guest, Guest);

        _cache.Apply([new(1, 2, There)], new object(), PresenceIdentity.Guest("another session")).ShouldBeNull();
        _cache.Apply([new(1, 2, There)], new object(), Guest).ShouldNotBeNull();
    }

    /// <summary>Found in review: the id is free for a moment at every reconnect, and is in every state the others are sent.</summary>
    [Fact]
    public void The_client_id_of_someone_who_left_is_not_given_to_another()
    {
        _cache.Apply([new(7, 5, There)], _alice, Alice);
        _cache.RemoveOwner(_alice);

        _cache.Apply([new(7, 1000, There)], _guest, Guest).ShouldBeNull();
        _cache.Count.ShouldBe(0);

        _cache.Apply([new(7, 6, There)], _alice, Alice).ShouldNotBeNull();
        Everyone().Single().Name.ShouldBe("Alice");
    }

    [Fact]
    public void Announcing_many_client_ids_forgets_only_ones_own_oldest_and_none_that_is_still_there()
    {
        var openForLong = new object();
        _cache.Apply([new(1, 1, There)], openForLong, Alice);
        _cache.Apply([new(2, 1, There)], _guest, Guest);
        _cache.RemoveOwner(_guest);

        for (var i = 0; i < 3 * AwarenessCache.MaxIdsPerPrincipal; i++)
        {
            _cache.Apply([new((ulong)(100 + i), 1, There)], _alice, Alice).ShouldNotBeNull();
        }

        // Alice's open tab, and the guest who left, are still themselves; Alice's first id of the many is anyone's.
        _cache.Apply([new(1, 9, There)], _bob, Bob).ShouldBeNull();
        _cache.Apply([new(2, 9, There)], _bob, Bob).ShouldBeNull();
        _cache.Apply([new(100, 9, There)], _bob, Bob).ShouldNotBeNull();
    }

    /// <summary>
    /// Found in review: a client takes over the clock it is sent for its own id, and past 2^53 JavaScript cannot count on. What it
    /// sent then was a protocol error, at every reconnect again.
    /// </summary>
    [Fact]
    public void A_clock_or_an_id_that_a_browser_cannot_count_with_is_ignored()
    {
        _cache.Apply([new(1, AwarenessCache.MaxClock + 1, There)], _alice, Alice).ShouldBeNull();
        _cache.Apply([new(PresenceState.MaxInteger + 1, 1, There)], _alice, Alice).ShouldBeNull();

        _cache.Apply([new(PresenceState.MaxInteger, AwarenessCache.MaxClock, There)], _alice, Alice).ShouldNotBeNull();
        _cache.Apply([Gone(PresenceState.MaxInteger, AwarenessCache.MaxClock + 1)], _alice, Alice).ShouldBeNull();
        _cache.Count.ShouldBe(1);
    }

    [Fact]
    public void A_connection_has_one_entry_and_a_second_replaces_the_first()
    {
        _cache.Apply([new(1, 3, There)], _alice, Alice);

        var change = _cache.Apply([new(2, 1, There)], _alice, Alice)!;

        foreach (var sent in new[] { change.ForMembers, change.ForGuests })
        {
            var entries = AwarenessEntry.Parse(sent);
            entries[0].ShouldBe(Gone(1, 3));
            (entries.Count, entries[1].ClientId, entries[1].Clock).ShouldBe((2, 2ul, 1ul));
        }

        Everyone().Select(e => e.ClientId).ShouldBe([2ul]);
        AwarenessEntry.Parse(_cache.RemoveOwner(_alice)!).ShouldBe([Gone(2, 1)]);
        _cache.Count.ShouldBe(0);
    }

    [Fact]
    public void An_update_with_many_states_is_one_state()
    {
        var change = _cache.Apply([.. Enumerable.Range(1, 1000).Select(i => new AwarenessEntry((ulong)i, 1, There))], _alice, Alice)!;

        SeenPresence.Read(change.ForMembers).Select(e => e.ClientId).ShouldBe([1000ul]);
        _cache.Count.ShouldBe(1);
    }

    [Fact]
    public void A_state_that_is_none_changes_nothing_but_a_removal_beside_it_counts()
    {
        _cache.Apply([new(1, 1, There)], _alice, Alice);

        _cache.Apply([new(1, 2, "7")], _alice, Alice).ShouldBeNull();
        Everyone().Single().Clock.ShouldBe(1ul);

        var change = _cache.Apply([Gone(1, 2), new(2, 1, "7")], _alice, Alice)!;
        AwarenessEntry.Parse(change.ForMembers).ShouldBe([Gone(1, 2)]);
        _cache.Count.ShouldBe(0);
    }

    [Fact]
    public void Removing_an_owner_removes_only_its_client_at_its_own_clock()
    {
        _cache.Apply([new(2, 7, There)], _alice, Alice);
        _cache.Apply([new(9, 1, There)], _bob, Bob);

        AwarenessEntry.Parse(_cache.RemoveOwner(_alice)!).ShouldBe([Gone(2, 7)]);

        _cache.Count.ShouldBe(1);
        _cache.RemoveOwner(_alice).ShouldBeNull();
    }
}
