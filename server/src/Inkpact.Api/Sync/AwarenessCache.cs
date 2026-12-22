namespace Inkpact.Api.Sync;

/// <summary>One entry of a y-protocols awareness update. <see cref="State"/> is JSON; "null" means removed.</summary>
public sealed record AwarenessEntry(ulong ClientId, ulong Clock, string State)
{
    public const string Removed = "null";

    /// <summary>Format: varuint count, then per entry varuint clientID, varuint clock, varstring JSON state.</summary>
    public static IReadOnlyList<AwarenessEntry> Parse(ReadOnlyMemory<byte> update)
    {
        var reader = new Lib0Reader(update);
        var count = reader.ReadVarUint();
        var entries = new List<AwarenessEntry>();
        for (ulong i = 0; i < count; i++)
        {
            entries.Add(new AwarenessEntry(reader.ReadVarUint(), reader.ReadVarUint(), reader.ReadVarString()));
        }

        if (reader.HasMore)
        {
            throw new ProtocolException("Trailing bytes after awareness update");
        }

        return entries;
    }

    public static byte[] Encode(IReadOnlyCollection<AwarenessEntry> entries)
    {
        var writer = new Lib0Writer();
        writer.WriteVarUint((ulong)entries.Count);
        foreach (var entry in entries)
        {
            writer.WriteVarUint(entry.ClientId);
            writer.WriteVarUint(entry.Clock);
            writer.WriteVarString(entry.State);
        }

        return writer.ToArray();
    }
}

/// <summary>
/// Who is on one page, in memory only, never stored. A new subscriber sees at once who is there, and when a connection drops
/// the server announces the removal instead of peers waiting 30 s for the awareness timeout. Not thread-safe: the hub uses it
/// under the page lock.
/// <para>
/// Each connection has one entry, its own (run 2.7). What it says about another's is ignored: y-protocols sends the removal of
/// a peer it has not heard from on to everyone, so one slow browser would otherwise take a person away for all. The one
/// exception is a newer state from the same person or guest: a reconnect can come before the old socket is given up.
/// </para>
/// <para>
/// A client id stays with the person or guest who announced it, also after they left. It is free for a moment at every
/// reconnect, and whoever took it then would keep them hidden: their own states would be the ones of someone else.
/// </para>
/// </summary>
public sealed class AwarenessCache
{
    /// <summary>
    /// The highest clock that is taken. A clock goes up by one with a move of the caret, so nobody comes near it, and a client
    /// that is sent one has room to count on: past 2^53 JavaScript cannot, and what it then sends closes its own socket.
    /// </summary>
    public const ulong MaxClock = 1UL << 52;

    /// <summary>
    /// How many client ids are remembered for one person or guest, the newest. A client makes one each time it opens the page.
    /// </summary>
    public const int MaxIdsPerPrincipal = 50;

    private readonly Dictionary<ulong, Entry> _entries = [];
    private readonly Dictionary<object, ulong> _clientOf = [];

    /// <summary>
    /// What stands for a person or a guest where their id may not be shown. Kept as long as the page is open somewhere, so
    /// that someone who leaves and comes back is the same one to the others.
    /// </summary>
    private readonly Dictionary<string, string> _anonymousKeys = [];

    /// <summary>Who announced each client id, and each one's ids, oldest first.</summary>
    private readonly Dictionary<ulong, string> _principalOf = [];
    private readonly Dictionary<string, Queue<ulong>> _idsOf = [];

    public int Count => _entries.Count;

    /// <summary>
    /// Takes over what <paramref name="update"/> says about <paramref name="owner"/>'s own entry, with
    /// <paramref name="identity"/> in place of who the client says it is. Returns what to tell the others, or null when nothing
    /// changed for them. At most one state of an update counts, the last: a client has one per page, and each of thousands
    /// would grow by a name before it is relayed.
    /// </summary>
    public PresenceChange? Apply(IReadOnlyList<AwarenessEntry> update, object owner, PresenceIdentity identity)
    {
        AwarenessEntry? removal = null;
        AwarenessEntry? next = null;
        var held = _clientOf.TryGetValue(owner, out var clientId) ? _entries[clientId] : null;
        foreach (var entry in update)
        {
            if (entry.Clock > MaxClock || entry.ClientId > PresenceState.MaxInteger)
            {
                continue;
            }

            if (entry.State == AwarenessEntry.Removed)
            {
                // At an equal clock too, as y-protocols has it.
                if (held is not null && entry.ClientId == held.ClientId && entry.Clock >= held.Clock)
                {
                    removal = entry;
                }
            }
            else if ((!_principalOf.TryGetValue(entry.ClientId, out var principal) || principal == identity.Principal)
                && (!_entries.TryGetValue(entry.ClientId, out var current) || entry.Clock > current.Clock))
            {
                next = entry;
            }
        }

        string? cursor = null;
        if (next is not null && ((removal is not null && next.ClientId == removal.ClientId && next.Clock <= removal.Clock)
            || !PresenceState.TryRead(next.State, out cursor)))
        {
            next = null;
        }

        if (next is null)
        {
            if (removal is null)
            {
                return null;
            }

            Forget(removal.ClientId);
            var gone = AwarenessEntry.Encode([removal]);
            return new PresenceChange(gone, gone);
        }

        List<AwarenessEntry> members = [];
        List<AwarenessEntry> guests = [];
        if (held is not null && held.ClientId != next.ClientId)
        {
            Forget(held.ClientId);
            var replaced = removal ?? new AwarenessEntry(held.ClientId, held.Clock, AwarenessEntry.Removed);
            members.Add(replaced);
            guests.Add(replaced);
        }

        // The old connection of the same person has nothing left to take away when it is given up.
        Forget(next.ClientId);
        Remember(next.ClientId, identity.Principal);
        var stored = Identify(next, cursor, owner, identity);
        _entries[next.ClientId] = stored;
        _clientOf[owner] = next.ClientId;
        members.Add(stored.ForMembers);
        guests.Add(stored.ForGuests);
        return new PresenceChange(AwarenessEntry.Encode(members), AwarenessEntry.Encode(guests));
    }

    /// <summary>Everyone who is there, or null when nobody is. A guest gets no name and no id of anyone.</summary>
    public byte[]? EncodeAll(bool forGuest) =>
        _entries.Count == 0 ? null : AwarenessEntry.Encode([.. _entries.Values.Select(e => forGuest ? e.ForGuests : e.ForMembers)]);

    /// <summary>
    /// Forgets the entry of <paramref name="owner"/> and returns the update that removes it for peers, or null when it had
    /// none. The removal keeps the same clock: y-protocols applies a null state at an equal clock, and a later reconnect of
    /// that client (clock + 1) is then accepted again.
    /// </summary>
    public byte[]? RemoveOwner(object owner)
    {
        if (!_clientOf.TryGetValue(owner, out var clientId))
        {
            return null;
        }

        var clock = _entries[clientId].Clock;
        Forget(clientId);
        return AwarenessEntry.Encode([new AwarenessEntry(clientId, clock, AwarenessEntry.Removed)]);
    }

    private void Forget(ulong clientId)
    {
        if (_entries.Remove(clientId, out var entry))
        {
            _clientOf.Remove(entry.Owner);
        }
    }

    /// <summary>Only who announces more than <see cref="MaxIdsPerPrincipal"/> ids loses their oldest, never someone else's.</summary>
    private void Remember(ulong clientId, string principal)
    {
        if (!_principalOf.TryAdd(clientId, principal))
        {
            return;
        }

        if (!_idsOf.TryGetValue(principal, out var ids))
        {
            ids = _idsOf[principal] = new Queue<ulong>();
        }

        ids.Enqueue(clientId);
        if (ids.Count <= MaxIdsPerPrincipal)
        {
            return;
        }

        // One that is still there keeps its place: a tab that has been open for long is not given away.
        var oldest = ids.Dequeue();
        if (_entries.ContainsKey(oldest))
        {
            ids.Enqueue(oldest);
        }
        else
        {
            _principalOf.Remove(oldest);
        }
    }

    private Entry Identify(AwarenessEntry entry, string? cursor, object owner, PresenceIdentity identity)
    {
        if (!_anonymousKeys.TryGetValue(identity.Principal, out var anonymous))
        {
            anonymous = Guid.NewGuid().ToString("N");
            _anonymousKeys[identity.Principal] = anonymous;
        }

        var guest = identity.UserId is null;
        return new Entry(
            entry.ClientId, entry.Clock, owner,
            entry with { State = PresenceState.Encode(identity.UserId?.ToString("D") ?? anonymous, guest, identity.Name, cursor) },
            entry with { State = PresenceState.Encode(anonymous, guest, name: null, cursor) });
    }

    private sealed record Entry(
        ulong ClientId, ulong Clock, object Owner, AwarenessEntry ForMembers, AwarenessEntry ForGuests);
}
