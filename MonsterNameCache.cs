using System.Collections.Generic;

namespace Stellar.TargetLens;

/// <summary>
/// Per-entity-uuid cache of a monster's resolved display name for the Nearby list. A monster's name never changes for
/// the life of its uuid, so resolving it (entRow_ reflection → MonsterTableBase lookup) on every 150 ms poll for
/// every nearby mob was pure main-thread waste. The EMPTY result is cached too: nameless boss-room helper / trigger
/// monsters are exactly the ones that used to fall all the way through the resolve chain every poll.
///
/// Bounded and allocation-free in steady state: the dictionary is pre-sized and simply cleared (keeps its buckets)
/// on a scene change or when it outgrows <see cref="MaxEntries"/> — the next polls refill it, one resolve per entity.
/// </summary>
internal sealed class MonsterNameCache
{
    // A dense dungeon AOI is well under this; a long session wandering open world eventually passes it → one clear.
    internal const int MaxEntries = 512;

    private readonly Dictionary<long, string> _names = new(MaxEntries);
    private long _scopeKey;

    public int Count => _names.Count;

    /// <summary>Drops every entry when <paramref name="scopeKey"/> (the local entity uuid — it changes on login,
    /// char swap, world enter and scene change) differs from the last one seen. Uuids are only unique per scene.</summary>
    public void SetScope(long scopeKey)
    {
        if (scopeKey == _scopeKey) return;
        _scopeKey = scopeKey;
        _names.Clear();
    }

    public bool TryGet(long uuid, out string name)
    {
        if (_names.TryGetValue(uuid, out var n)) { name = n; return true; }
        name = "";
        return false;
    }

    public void Set(long uuid, string name)
    {
        if (_names.Count >= MaxEntries && !_names.ContainsKey(uuid)) _names.Clear();   // bound: rare full reset
        _names[uuid] = name ?? "";
    }

    public void Clear() => _names.Clear();
}
