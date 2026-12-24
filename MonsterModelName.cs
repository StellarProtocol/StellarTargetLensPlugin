using System;
using System.Collections.Generic;
using System.Reflection;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// Name fallback for MonsterTable rows whose own <c>Name</c> is EMPTY: use the Name of the row its <c>ModelID</c>
/// points at. The S4 "Illusion-Shroud - Dark Mist Fortress" boss spawns as MonsterTable 1708 (Name "", ModelID 1701)
/// and 1701 is "Denvel"; likewise 1709 (Name "", ModelID 1702) ↔ 1702 "Void Denvel". The live AttrName read
/// (<see cref="EntityAttrName"/>) did not name it in-game, so this static-table sibling is tried first.
///
/// Shared by <see cref="TargetInfoTracker"/> (HUD name) and <see cref="NearbyMonsterTracker"/> (row name). Keyed by
/// the MonsterTable config id (the entity's <c>BaseId</c> on this build — <c>entRow_</c> doesn't resolve). The table is
/// static, so the per-config-id cache (misses "" included) never needs clearing; a cache hit is one dictionary lookup.
/// Main-thread only (both trackers poll on the render thread). Fully guarded: any miss returns "".
/// </summary>
internal static class MonsterModelName
{
    private static bool          _resolved;
    private static MethodInfo?   _miGetTable;      // static MonsterTableBase.GetTable(bool)
    private static PropertyInfo? _piName;          // MonsterTableBase.Name
    private static PropertyInfo? _piModelId;       // MonsterTableBase.ModelID
    private static object?       _table;           // ZTable<int,MonsterTableBase> singleton
    private static MethodInfo?   _miTryGetValue;   // ZTable.TryGetValue(int, out row, bool errorWhenNotFound)

    private static readonly Dictionary<int, string> _cache = new();

    /// <summary>Name of MonsterTable[row(configId).ModelID] when that sibling exists and is named; else "".</summary>
    public static string SiblingName(long configId)
    {
        if (configId <= 0 || configId > int.MaxValue) return "";
        int id = (int)configId;
        if (_cache.TryGetValue(id, out var cached)) return cached;

        string name = "";
        try
        {
            Describe(id, out _, out int modelId, out string modelName);
            if (modelId > 0 && modelId != id) name = modelName;
        }
        catch { name = ""; }
        _cache[id] = name;
        return name;
    }

    /// <summary>
    /// Uncached raw read for diagnostics: the row's own Name, its ModelID, and the ModelID row's Name ("" when the
    /// ModelID is 0 / self / missing). Callers gate this behind once-per-uuid guards.
    /// </summary>
    public static void Describe(long configId, out string ownName, out int modelId, out string modelName)
    {
        ownName = ""; modelId = 0; modelName = "";
        if (configId <= 0 || configId > int.MaxValue) return;
        var row = GetRow((int)configId);
        if (row == null) return;
        try { ownName = _piName?.GetValue(row) as string ?? ""; } catch { ownName = ""; }
        try { modelId = _piModelId?.GetValue(row) is int m ? m : 0; } catch { modelId = 0; }
        if (modelId <= 0 || modelId == (int)configId) return;
        var sib = GetRow(modelId);
        if (sib == null) return;
        try { modelName = _piName?.GetValue(sib) as string ?? ""; } catch { modelName = ""; }
    }

    private static object? GetRow(int id)
    {
        if (!Resolve()) return null;
        try
        {
            _table ??= _miGetTable!.Invoke(null, new object[] { false });
            if (_table == null) return null;
            if (_miTryGetValue == null)
                foreach (var m in _table.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                    if (m.Name == "TryGetValue" && m.GetParameters().Length == 3) { _miTryGetValue = m; break; }
            if (_miTryGetValue == null) return null;
            var args = new object?[] { id, null, false };   // errorWhenNotFound = false — a miss must not log a game error
            return _miTryGetValue.Invoke(_table, args) is bool ok && ok ? args[1] : null;
        }
        catch { return null; }
    }

    private static bool Resolve()
    {
        if (_resolved) return _miGetTable != null && _piName != null && _piModelId != null;
        _resolved = true;
        try
        {
            var t = StellarInterop.FindType("Bokura.MonsterTableBase");
            if (t == null) return false;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                if (m.Name == "GetTable" && m.GetParameters() is { Length: 1 } ps && ps[0].ParameterType == typeof(bool))
                { _miGetTable = m; break; }
            _piName    = t.GetProperty("Name",    BindingFlags.Public | BindingFlags.Instance);
            _piModelId = t.GetProperty("ModelID", BindingFlags.Public | BindingFlags.Instance);
        }
        catch { _miGetTable = null; }
        return _miGetTable != null && _piName != null && _piModelId != null;
    }
}
