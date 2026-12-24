using System.Collections.Generic;

namespace Stellar.TargetLens;

/// <summary>
/// TEMPORARY diagnostic for the S4 Illusion-Shroud boss (MonsterTable 1708 / 1709, empty Name) missing from the Nearby
/// list: for <c>IsBoss</c> entities, logs ONCE per uuid why the row was dropped (<c>[NearbyDrop]</c>) and once when it is
/// kept (<c>[NearbyKeep]</c>). Guards are cleared on scene/login change (<see cref="ResetNearbyDiag"/> from Poll).
/// Remove once the boss row is confirmed in-game.
/// </summary>
internal sealed partial class NearbyMonsterTracker
{
    // Every dropped uuid is recorded on its FIRST drop (boss or not), so the IsBoss reflection read runs at most once per
    // uuid per scene — not every 150 ms poll for every filtered helper/ally. Capped so a long session can't grow it.
    private const int NearbyDiagCap = 4096;
    private readonly HashSet<long> _nearbyDropSeen   = new();
    private readonly HashSet<long> _nearbyKeepLogged = new();

    private void ResetNearbyDiag() { _nearbyDropSeen.Clear(); _nearbyKeepLogged.Clear(); }

    // Guard (set lookup) runs before any reflection or string building; reason is a literal (no alloc).
    private void DiagNearbyDrop(object ent, long uuid, string reason, long hp = 0, long maxHp = 0, float dist = -1f)
    {
        if (_nearbyDropSeen.Count >= NearbyDiagCap) _nearbyDropSeen.Clear();
        if (!_nearbyDropSeen.Add(uuid)) return;
        if (!ReadBool(ent, _piIsBoss)) return;

        long baseId = 0;
        try { baseId = _piBaseId?.GetValue(ent) is int bi ? bi : 0; } catch { baseId = 0; }
        string extra = "";
        if (reason == "noname")
        {
            // Every name source for the nameless boss: table Name, ModelID sibling, live AttrName (with failure step).
            MonsterModelName.Describe(baseId, out string tbl, out int model, out string modelName);
            extra = $" tbl='{tbl}' model={model} modelName='{modelName}' attrName={EntityAttrName.ReadDiag(ent)}";
        }
        _services.Log.Info($"[NearbyDrop] uuid={uuid} baseId={baseId} reason={reason} hp={hp}/{maxHp} " +
                           $"dist={dist:F1} cap={_activeDistanceCap:F1}{extra}");
    }

    // Called only for rank == "Boss" rows that survived every filter.
    private void DiagNearbyKeep(long uuid, string name)
    {
        if (!_nearbyKeepLogged.Add(uuid)) return;
        _services.Log.Info($"[NearbyKeep] uuid={uuid} name='{name}'");
    }
}
