using System.Reflection;

namespace Stellar.TargetLens;

/// <summary>
/// Monster display-name ladder for the Nearby list: <c>entRow_</c> bound row Name → MonsterTable[config id].Name →
/// MonsterTable[ModelID].Name (<see cref="MonsterModelName"/>) → "". Split out of NearbyMonsterTracker.cs (500-line cap).
/// The poll caches the final result per uuid (<see cref="MonsterNameCache"/>), so this runs once per entity.
/// </summary>
internal sealed partial class NearbyMonsterTracker
{
    // ── Name resolution (monsters only — CombatLookup carries player names, so it is skipped here) ──
    // entRow_ bound row → _base.Name is the reliable source; falls back to the MonsterTableBase lookup keyed by the
    // config id (entRow_.Id → BaseId). Every miss degrades to "".
    // ⚠️ No AttrId(10) fallback: it is not an Int64 attr, so GetAttr<long> on it made the game ZDebug.LogError
    // "arr type err, type=Int64, enum=AttrId" with a full stack trace for EVERY nameless mob on EVERY poll (14.5k
    // lines in one 3-minute mob phase → 1–2 FPS), and it read 0 on monsters anyway. BaseId is the validated config id.
    // `definitive` = safe to cache: a name was found, or a real config id was looked up and has none. With no config
    // id at all the entity may not be fully bound yet, so the caller retries next poll (cheap, logs nothing).
    private string ResolveMonsterName(object ent, out bool definitive)
    {
        definitive = false;
        try
        {
            long baseId = 0;
            try { baseId = _piBaseId?.GetValue(ent) is int bi ? bi : 0; } catch { baseId = 0; }
            var (rowId, rowName) = ReadEntConfig(ent);
            if (!string.IsNullOrEmpty(rowName)) { definitive = true; return rowName; }

            long configId = rowId > 0 ? rowId : baseId;
            if (configId <= 0) return "";
            string tblName = ResolveTableName(configId);
            // Empty table Name → the ModelID sibling row's Name (S4 Denvel variants 1708/1709 → 1701/1702;
            // MonsterModelName.cs). The caller caches this FINAL ladder result per uuid, so the sibling lookup runs once.
            if (string.IsNullOrEmpty(tblName)) tblName = MonsterModelName.SiblingName(configId);
            definitive = true;
            return tblName ?? "";
        }
        catch { return ""; }
    }

    private (long id, string name) ReadEntConfig(object ent)
    {
        if (_fiEntRow == null) return (0, "");
        try
        {
            var cfg = _fiEntRow.GetValue(ent);
            if (cfg == null) return (0, "");
            var t = cfg.GetType();
            if (t != _entRowType)
            {
                _entRowType   = t;
                _piEntRowId   = t.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
                _fiEntRowBase = t.GetField("_base", BindingFlags.NonPublic | BindingFlags.Instance);
            }
            long id = _piEntRowId?.GetValue(cfg) is int i ? i : 0;
            var baseRow = _fiEntRowBase?.GetValue(cfg);
            string nm = (baseRow != null && _piMonName?.GetValue(baseRow) is string s) ? (s ?? "") : "";
            return (id, nm);
        }
        catch { return (0, ""); }
    }

    private string ResolveTableName(long configId)
    {
        if (configId <= 0 || _miMonGetTable == null || _piMonName == null) return "";
        try
        {
            _monTblObj ??= _miMonGetTable.Invoke(null, new object[] { false });
            var tableObj = _monTblObj;
            if (tableObj == null) return "";
            if (!_monTryGetResolved)
            {
                foreach (var m in tableObj.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                    if (m.Name == "TryGetValue" && m.GetParameters().Length == 3) { _miMonTryGetValue = m; break; }
                _monTryGetResolved = true;
            }
            if (_miMonTryGetValue == null) return "";
            var args = new object?[] { (int)configId, null, false };   // errorWhenNotFound = false — a miss must not log
            bool ok = _miMonTryGetValue.Invoke(tableObj, args) is bool b && b;
            var row = ok ? args[1] : null;
            if (row != null && _piMonName.GetValue(row) is string s) return s ?? "";
            return "";
        }
        catch { return ""; }
    }
}
