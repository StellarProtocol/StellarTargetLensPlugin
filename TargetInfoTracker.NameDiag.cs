using System.Collections.Generic;

namespace Stellar.TargetLens;

/// <summary>
/// TEMPORARY diagnostic for empty-Name targets (the S4 Illusion-Shroud Denvel variants, MonsterTable 1708 / 1709):
/// logs every name source ONCE per target uuid so the next run proves which one works — the table Name, the ModelID
/// sibling Name (<see cref="MonsterModelName"/>) and the live AttrName read with its failure step
/// (<see cref="EntityAttrName.ReadDiag"/>). Remove once the boss name is confirmed in-game.
/// </summary>
internal sealed partial class TargetInfoTracker
{
    private readonly HashSet<long> _nameDiagLogged = new();
    private long _nameDiagLocalUuid;   // local entity uuid at the last log — a change = scene/login → re-arm the guard

    // Called only when the table ladder came back empty. The HashSet guard runs BEFORE any read or string building, so
    // the per-frame cost after the first call for a uuid is one LocalEntityId read + one set lookup.
    private void LogTargetNameDiag(long uuid, long baseId, long configId, object? ent)
    {
        long local = _services.CombatSnapshot.LocalEntityId.Value;
        if (local != _nameDiagLocalUuid) { _nameDiagLocalUuid = local; _nameDiagLogged.Clear(); }
        if (!_nameDiagLogged.Add(uuid)) return;

        MonsterModelName.Describe(configId, out string tbl, out int model, out string modelName);
        string attr = ent != null ? EntityAttrName.ReadDiag(ent) : "no-entity";
        _services.Log.Info($"[TargetName] uuid={uuid} baseId={baseId} cfgId={configId} tbl='{tbl}' model={model} " +
                           $"modelName='{modelName}' attrName={attr}");
    }
}
