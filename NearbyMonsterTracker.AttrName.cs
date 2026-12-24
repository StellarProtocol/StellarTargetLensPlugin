using System;
using System.Collections.Generic;

namespace Stellar.TargetLens;

/// <summary>
/// Nearby-row name fallback: the live entity's <c>AttrName</c> (see <see cref="EntityAttrName"/>), tried only when the
/// config-row / MonsterTable name is empty — e.g. the S4 "Illusion-Shroud" Denvel / Void Denvel boss variants
/// (MonsterTable 1708 / 1709, empty Name), which were otherwise dropped from the list as "nameless".
/// </summary>
internal sealed partial class NearbyMonsterTracker
{
    // Per-uuid cache of the native AttrName read, misses ("") included: boss rooms carry many nameless helper/trigger
    // monsters that are dropped on purpose, and without a cached miss each one would cost a native read every 150 ms
    // poll. Cleared on a local-entity change (scene/login, in Poll), when it grows past AttrNameCacheCap (uuids are
    // never reused within a scene, so a long session just accumulates), and every AttrNameCacheTtlMs so a name the
    // server sets after the entity streams in is still picked up.
    private const int  AttrNameCacheCap   = 512;
    private const long AttrNameCacheTtlMs = 10_000;
    private readonly Dictionary<long, string> _attrNames = new();
    private long _attrNamesClearedMs;

    private string ResolveAttrNameCached(long uuid, object ent)
    {
        long now = Environment.TickCount64;
        if (now - _attrNamesClearedMs >= AttrNameCacheTtlMs || _attrNames.Count >= AttrNameCacheCap)
        {
            _attrNames.Clear();
            _attrNamesClearedMs = now;
        }
        if (_attrNames.TryGetValue(uuid, out var cached)) return cached;

        string name = EntityAttrName.Read(ent);
        _attrNames[uuid] = name;
        return name;
    }
}
