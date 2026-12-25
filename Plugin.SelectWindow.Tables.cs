using System;
using System.Collections.Generic;
using System.Reflection;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

// Effect-picker table loader + search filter. Splits BuffTableBase rows into debuffs (BuffType==0) vs buffs
// (else) with Id/Name/Icon/Desc, loaded lazily on first tab visit. Ported from CooldownBar's
// Plugin.Settings.Tables.cs (Skills tab removed).
//
// Rows are GROUPED by resolved display Name (same-name variants collapse into one row, mirroring CooldownBar):
// _dtIds/_dtNames/_dtDescs hold one representative per group (first-seen member), _dtMembers holds every id
// sharing that Name, _dtHidden its game-hidden tag. Picks stay per-id — a group toggle writes all member ids — so the HUD
// display path (TargetEffectSelection.ShouldShow, per baseId) is unchanged. Hidden rows are tagged and listed only with
// the "Hidden" chip On or when picked (Plugin.SelectWindow.cs).
public sealed partial class Plugin
{
    private const int SettingsPoolSize = 14;

    // ── Debuffs tab raw + filtered data ──────────────────────────────────────
    private int[]    _dtIds       = Array.Empty<int>();     // representative id per group (icon + tooltip)
    private string[] _dtNames     = Array.Empty<string>();
    private string[] _dtDescs     = Array.Empty<string>();
    private int[][]  _dtMembers   = Array.Empty<int[]>();   // all ids sharing each group's Name
    private bool[]   _dtHidden    = Array.Empty<bool>();    // group is game-hidden (every member: no raw name or icon)
    private int      _dtCount     = 0;
    private int[]    _dtFiltIds   = Array.Empty<int>();
    private string[] _dtFiltNames = Array.Empty<string>();
    private string[] _dtFiltDescs = Array.Empty<string>();
    private int[][]  _dtFiltMembers = Array.Empty<int[]>();
    private bool[]   _dtFiltHidden  = Array.Empty<bool>();
    private int      _dtFiltCount = 0;
    private string   _dtFilter    = "";

    // ── Buffs tab raw + filtered data ─────────────────────────────────────────
    // Grouped by display Name — see the Debuffs block above.
    private int[]    _btIds       = Array.Empty<int>();     // representative id per group
    private string[] _btNames     = Array.Empty<string>();
    private string[] _btDescs     = Array.Empty<string>();
    private int[][]  _btMembers   = Array.Empty<int[]>();   // all ids sharing each group's Name
    private bool[]   _btHidden    = Array.Empty<bool>();
    private int      _btCount     = 0;
    private int[]    _btFiltIds   = Array.Empty<int>();
    private string[] _btFiltNames = Array.Empty<string>();
    private string[] _btFiltDescs = Array.Empty<string>();
    private int[][]  _btFiltMembers = Array.Empty<int[]>();
    private bool[]   _btFiltHidden  = Array.Empty<bool>();
    private int      _btFiltCount = 0;
    private string   _btFilter    = "";
    private bool     _buffTabLoaded = false;

    // ── The ONE list both tabs share (Plugin.SelectWindow.Rows.cs reads the active tab's arrays) ──
    private int  _selOffset;        // first visible logical row (VirtualListElement OnWindow)
    private bool _selScrollReset;   // tab switch / new filter → the list jumps back to the top on its next refresh
    private readonly UvRect[] _selUv = new UvRect[SettingsPoolSize];
    // Bumped on every change that can flip a group's ticked state or remap rows (toggle, Untick all, a table (re)load, a
    // re-filter). The per-slot and per-tab ticked caches recompute only when it moved — never per refresh.
    private int  _selVersion;

    // ── Lazy loader (idempotent: called from the list's Count func while the window is shown) ──

    private void EnsureBuffTabLoaded()
    {
        if (_buffTabLoaded) return;
        LoadSelectBuffTable();
        _buffTabLoaded = _dtCount > 0 || _btCount > 0;
        if (_dtCount > 0) ApplyDebuffTabFilter(_dtFilter);
        if (_btCount > 0) ApplyBuffTabFilter(_btFilter);
        _selVersion++;
    }

    // ── Table loader ────────────────────────────────────────────────────────

    private void LoadSelectBuffTable()
    {
        try
        {
            var t = StellarInterop.FindType("Bokura.BuffTableBase") ?? StellarInterop.FindType("BuffTableBase");
            if (t == null) { _services.Log.Warning("[Select] BuffTableBase not found"); return; }

            MethodInfo? miGet = null;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name != "GetTable") continue;
                var ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(bool)) { miGet = m; break; }
            }
            if (miGet == null) { _services.Log.Warning("[Select] BuffTableBase.GetTable not found"); return; }

            var tbl    = miGet.Invoke(null, new object[] { false });
            if (tbl == null) return;
            var values = tbl.GetType().GetProperty("Values", BindingFlags.Public | BindingFlags.Instance)
                             ?.GetValue(tbl) ?? tbl;

            // Names come from the shared label chain (Plugin.GameText.cs — same as the List rows / tooltip). Rows the
            // game leaves unnamed use the framework's English game text; its Ready event reloads this table once.
            // Group by resolved display Name (exact match, first-seen order); variants collapse, distinct names stay.
            var dGroups = new BuffGroupAccumulator();
            var bGroups = new BuffGroupAccumulator();
            PropertyInfo? piKvp = null, piId = null, piName = null, piType = null, piDesc = null, piIcon = null;

            foreach (var item in SettingsReflectEnumerate(values))
            {
                if (item == null) continue;
                object? row = item;
                if (piKvp == null && piId == null)
                {
                    var kv = item.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
                    if (kv != null) piKvp = kv;
                }
                if (piKvp != null) row = piKvp.GetValue(item);
                if (row == null) continue;
                if (piId == null)
                {
                    var rt = row.GetType();
                    piId   = rt.GetProperty("Id",       BindingFlags.Public | BindingFlags.Instance);
                    piName = rt.GetProperty("Name",     BindingFlags.Public | BindingFlags.Instance);
                    piType = rt.GetProperty("BuffType", BindingFlags.Public | BindingFlags.Instance);
                    piDesc = rt.GetProperty("Desc",     BindingFlags.Public | BindingFlags.Instance);
                    piIcon = rt.GetProperty("Icon",     BindingFlags.Public | BindingFlags.Instance);
                }
                int id = (int)(piId?.GetValue(row) ?? 0);
                if (id <= 0) continue;
                string gameName = (string?)(piName?.GetValue(row)) ?? "";
                // The picker ALWAYS lists the ~8000 internal/no-icon ("hidden") rows — a pick shows hidden or not — and
                // tags them: hidden = an empty RAW game Name or Icon (same gate as CooldownBar). The DISPLAY label below
                // still runs through the shared ResolveEffectLabel chain regardless.
                string icon = (string?)(piIcon?.GetValue(row)) ?? "";
                bool hidden = string.IsNullOrEmpty(gameName) || string.IsNullOrEmpty(icon);
                string desc = ResolveEffectDescription(id, (string?)(piDesc?.GetValue(row)));
                // Display name: the shared chain (Plugin.GameText.cs — override → live client-language name → English
                // game text → "Buff <id>"), the same as the List rows and tooltip. This resolved label is BOTH the row
                // label and the grouping key, so same-name variants collapse into one row. Selections are saved by
                // member ID, not by this label, so a name change regroups rows without losing anything ticked.
                string name = ResolveEffectLabel(id, gameName);
                int buffType = (int)(piType?.GetValue(row) ?? -1);
                (buffType == 0 ? dGroups : bGroups).Add(name, id, desc, hidden);
            }
            dGroups.Export(out _dtIds, out _dtNames, out _dtDescs, out _dtMembers, out _dtHidden, out _dtCount);
            bGroups.Export(out _btIds, out _btNames, out _btDescs, out _btMembers, out _btHidden, out _btCount);
            _services.Log.Info($"[Select] loaded {_dtCount} debuff groups, {_btCount} buff groups");
        }
        catch (Exception ex)
        {
            _services.Log.Warning($"[Select] LoadBuffTable: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    // ── Filters ───────────────────────────────────────────────────────────────

    private void ApplyDebuffTabFilter(string text)
    {
        _dtFilter = text ?? ""; _selScrollReset = true; _selVersion++;
        SettingsFilterGroups(_dtFilter, _dtIds, _dtNames, _dtDescs, _dtMembers, _dtHidden, _dtCount, _isDebuffTrackedFn ??= id => _selection.IsPicked(id, true),
            _listShowHidden,
            out _dtFiltIds, out _dtFiltNames, out _dtFiltDescs, out _dtFiltMembers, out _dtFiltHidden, out _dtFiltCount);
    }

    private void ApplyBuffTabFilter(string text)
    {
        _btFilter = text ?? ""; _selScrollReset = true; _selVersion++;
        SettingsFilterGroups(_btFilter, _btIds, _btNames, _btDescs, _btMembers, _btHidden, _btCount, _isBuffTrackedFn ??= id => _selection.IsPicked(id, false),
            _listShowHidden,
            out _btFiltIds, out _btFiltNames, out _btFiltDescs, out _btFiltMembers, out _btFiltHidden, out _btFiltCount);
    }

    // Grouped filter (Buffs / Debuffs): search + picked-floats-to-top behaviour, but each row is a Name-group.
    // A group counts as "picked" only when EVERY member id is picked, and that predicate — not a single id — drives the
    // sort. The member arrays (+ the hidden tag) are carried through so the toggle / chip / tooltip reach every id.
    // `showHidden` = the "Hidden" chip (owner 2026-12-25): off drops hidden groups EXCEPT picked ones (a pick must stay
    // reachable to untick it); on lists everything. List-only: counts, the HUD and picks never read it.
    // Runs on a search edit / tab switch / load / open / Hidden toggle only (never per refresh). Internal for the tests.
    internal static void SettingsFilterGroups(string text, int[] srcIds, string[] srcNames, string[] srcDescs,
        int[][] srcMembers, bool[] srcHidden, int srcCount, Func<int, bool> isTracked, bool showHidden,
        out int[] ids, out string[] names, out string[] descs, out int[][] members, out bool[] hidden, out int count)
    {
        var q = text?.Trim() ?? "";
        // Stable three-tier sort, top to bottom: (1) fully-picked groups, (2) curated "recommended" groups that are not
        // fully picked, (3) everything else. Within each tier the source (first-seen) order holds.
        var picked = new List<int>(); var rec = new List<int>(); var rest = new List<int>();
        for (int i = 0; i < srcCount; i++)
        {
            if (q.Length > 0 && srcNames[i].IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
            bool isPicked = GroupAllTracked(srcMembers[i], isTracked);
            if (!showHidden && !isPicked && srcHidden[i]) continue;
            if (isPicked) picked.Add(i);
            else if (IsRecommendedGroup(srcMembers[i]))   rec.Add(i);
            else                                          rest.Add(i);
        }
        picked.AddRange(rec); picked.AddRange(rest);
        count = picked.Count;
        ids = new int[count]; names = new string[count]; descs = new string[count]; members = new int[count][];
        hidden = new bool[count];
        for (int k = 0; k < count; k++)
        {
            int i = picked[k];
            ids[k] = srcIds[i]; names[k] = srcNames[i]; descs[k] = srcDescs[i]; members[k] = srcMembers[i];
            hidden[k] = srcHidden[i];
        }
    }

    // A group is "tracked" (toggle ON) only when every member id is tracked. A partially-tracked group — only
    // reachable from a pre-existing per-id config — reads OFF, so one tap then selects the whole group.
    private static bool GroupAllTracked(int[] members, Func<int, bool> isTracked)
    {
        if (members.Length == 0) return false;
        for (int i = 0; i < members.Length; i++) if (!isTracked(members[i])) return false;
        return true;
    }

    // Curated "recommended" buff/debuff base-ids (float to top of the picker + ★). By name:
    // Rolora - Active Timer (2110135), Rolora - Spell (2110111),
    // Power Seal (501706,501710,501714,995191), Power Sealed (501712), Power Release (501715),
    // Wound (32201,44501,510571,873631,883113,2110026), Bleed (510573,829124), Weakened (829121),
    // Arcane! Poison Explosion (2110099), Luminary Bolt vulnerability (55228).
    private static readonly HashSet<int> RecommendedEffects = new()
    { 2110135, 2110111, 501706, 501710, 501714, 995191, 501712, 501715,
      32201, 44501, 510571, 873631, 883113, 2110026, 510573, 829124, 829121, 2110099, 55228 };

    // A group is "recommended" when ANY of its member ids is in the curated set (mirrors the group toggle's
    // any/all split — recommendation is a hint, so a single curated variant lights the whole group).
    private static bool IsRecommendedGroup(int[] members)
    {
        foreach (var m in members) if (RecommendedEffects.Contains(m)) return true;
        return false;
    }

    // ── IL2CPP duck-typed enumerator ─────────────────────────────────────────

    private static IEnumerable<object?> SettingsReflectEnumerate(object collection)
    {
        var t  = collection.GetType();
        var mi = t.GetMethod("GetEnumerator", BindingFlags.Public | BindingFlags.Instance);
        if (mi == null) yield break;
        var enumerator = mi.Invoke(collection, null);
        if (enumerator == null) yield break;
        var et     = enumerator.GetType();
        var miNext = et.GetMethod("MoveNext",  BindingFlags.Public | BindingFlags.Instance);
        var piCur  = et.GetProperty("Current", BindingFlags.Public | BindingFlags.Instance);
        if (miNext == null || piCur == null) yield break;
        while ((bool)(miNext.Invoke(enumerator, null) ?? false))
            yield return piCur.GetValue(enumerator);
    }

    // Collapses per-id buff/debuff rows into Name-groups in first-seen order. The first row of a Name becomes the
    // group's representative (id + desc, used for the icon and click-tooltip); later rows just add their id.
    private sealed class BuffGroupAccumulator
    {
        private readonly Dictionary<string, int> _index = new();   // Name → group slot
        private readonly List<int>       _ids   = new();           // representative id per group
        private readonly List<string>    _names = new();
        private readonly List<string>    _descs = new();           // representative desc per group
        private readonly List<List<int>> _members = new();         // all ids sharing the Name
        private readonly List<bool>      _hidden = new();          // every member game-hidden (an AND over the group)

        public void Add(string name, int id, string desc, bool hidden)
        {
            if (_index.TryGetValue(name, out int gi)) { _members[gi].Add(id); _hidden[gi] &= hidden; return; }
            _index[name] = _ids.Count;
            _ids.Add(id); _names.Add(name); _descs.Add(desc); _members.Add(new List<int> { id }); _hidden.Add(hidden);
        }

        public void Export(out int[] ids, out string[] names, out string[] descs, out int[][] members, out bool[] hidden,
            out int count)
        {
            ids = _ids.ToArray(); names = _names.ToArray(); descs = _descs.ToArray(); hidden = _hidden.ToArray();
            var m = new int[_members.Count][];
            for (int i = 0; i < _members.Count; i++) m[i] = _members[i].ToArray();
            members = m; count = _ids.Count;
        }
    }
}
