using System;
using System.Collections.Generic;
using System.Reflection;
using Stellar.Abstractions.Services;
using UnityEngine;

namespace Stellar.TargetLens;

/// <summary>
/// Reads the current target's live buffs / debuffs for the "Target / Monster Info" window.
///
/// Unlike the local-player path (which Harmony-patches BuffComp to capture the player's component instance), the
/// target's <c>BuffComp</c> / <c>ClientBuffComp</c> are read straight off the resolved target ZEntity that
/// <see cref="TargetInfoTracker"/> already produces each frame — no patch needed. All reflection is cached once and
/// guarded; <see cref="Ensure"/> never throws. Polling only happens while the window's getters drive it, so there is
/// no always-on cost.
///
/// Reuses <c>BuffTrackPatch.LookupBuff</c> for name/type resolution (same cached BuffTableBase reflection).
/// </summary>
public sealed class TargetBuffRow
{
    public int    BaseId;
    public string Name = "";
    public int    Layer;
    public long   FireUuid;          // caster uuid (BuffItem.FireUuid); 0 = unknown (client-buff path never has it)
    public long   Duration;          // ms; 0 = permanent
    public int    SkillId;           // source skill table id; 0 = unknown
    public string SkillName = "";    // resolved source skill name; "" = unknown
    internal int  BuffType = -1;     // 0=Debuff 1=Gain 2=GainRecovery 3=Item; -1 unknown
    internal long ArrivalSeq;        // first-seen order; stable render position (CooldownBar-style)
    internal bool Hidden;            // in the game's full list but NOT its display-filtered "showed" list (set per refresh)
    internal long CreateTime;        // ms; re-snap trigger (see Buff-Tracking.md §7)
    internal long  SnapTick;
    internal float SnapRemain;

    public float RemainSec => Duration == 0 ? -1f
        : MathF.Max(0f, SnapRemain - (Environment.TickCount64 - SnapTick) / 1000f);
}

internal sealed class TargetBuffTracker
{
    private const int Cap = 12;   // per-list render cap

    private readonly IPluginServices  _services;
    private readonly TargetInfoTracker _info;

    private readonly Dictionary<int, TargetBuffRow> _persist = new(); // keyed by BuffUuid
    private readonly List<TargetBuffRow> _buffs   = new();
    private readonly List<TargetBuffRow> _debuffs = new();
    private readonly List<TargetBuffRow> _all     = new();
    private readonly HashSet<int> _live  = new();
    private readonly List<int>    _stale = new();

    public IReadOnlyList<TargetBuffRow> Buffs   => _buffs;
    public IReadOnlyList<TargetBuffRow> Debuffs => _debuffs;
    // Combined buffs + debuffs (the compact Target HUD renders this single merged list).
    public IReadOnlyList<TargetBuffRow> All     => _all;

    // The Target Effects visibility model (Show all / Show hidden per type, the global FROM filter + Hide permanent for
    // the automatic part, and the per-effect Always / Never picks). RebuildLists asks it about every row (O(1) each).
    // It also decides which game list is read: the FULL unfiltered list (pBuffList_/buffList_) when hidden effects may
    // show (a type's Show hidden, or any Always pick — picks show hidden or not), else the display-filtered "showed"
    // list (pShowedBuffList_/showedBuffList_). When a full read must still tell hidden effects apart, the showed list's
    // uuids are collected too (row.Hidden = not in it). Replaced by the Plugin right after construction.
    public TargetEffectSelection Selection { get; set; } = new();
    private readonly HashSet<int> _showedUuids = new();

    public TargetBuffTracker(IPluginServices services, TargetInfoTracker info)
    {
        _services = services;
        _info     = info;
    }

    // ── Frame gate ───────────────────────────────────────────────────────────
    private int  _frame = -1;
    private long _lastUuid;
    private long _arrivalSeq;   // monotonically increasing first-seen counter (stable ordering)

    public void Ensure()
    {
        int f = Time.frameCount;
        if (f == _frame) return;
        _frame = f;
        try { Refresh(); }
        catch (Exception ex) { LogError(ex); }
    }

    private void Refresh()
    {
        _ = _info.Current;                       // force the info tracker's poll this frame → populates LastTarget*
        var  ent  = _info.LastTargetEntity;
        long uuid = _info.LastTargetUuid;

        if (ent == null || uuid == 0)
        {
            _buffs.Clear(); _debuffs.Clear(); _all.Clear(); _persist.Clear(); _lastUuid = 0;
            BuffTrackPatch.SourceCaptureTargetUuid = 0;
            return;
        }
        if (uuid != _lastUuid) { _persist.Clear(); _lastUuid = uuid; }

        // Tell the OnAddBuff postfix to capture fight-source for this target too, and keep it active (the postfix
        // is demand-gated) so target buff sources get cached while this window drives the poll.
        BuffTrackPatch.SourceCaptureTargetUuid = uuid;
        BuffTrackPatch.MarkDemand();

        if (!_compReflResolved) ResolveCompRefl();
        _live.Clear();

        var buffComp   = _piBuffComp?.GetValue(ent);
        var clientComp = _piClientBuffComp?.GetValue(ent);

        // ── Server list ──
        if (buffComp != null)
        {
            if (!_showedResolved) ResolveShowedList(buffComp);
            var sel = Selection;
            bool full = sel.NeedsFullList;
            // Hidden = in the full list but not the showed one. Only worth a second walk when a full read is needed AND
            // some type still filters its hidden effects out of the automatic part.
            bool flagHidden = full && sel.NeedsHiddenFlag && !ReferenceEquals(_piFullList, _piShowedList);
            if (flagHidden) CollectShowedUuids(buffComp);
            var list = (full ? _piFullList : _piShowedList)?.GetValue(buffComp);
            if (list != null)
            {
                foreach (var item in IterList(list))
                {
                    if (item == null) continue;
                    if (!_itemResolved) ResolveBuffItemFields(item);
                    if (_piItemUuid == null) break;
                    int u = (int)(_piItemUuid.GetValue(item) ?? 0);
                    if (u == 0) continue;
                    _live.Add(u);
                    int  baseId   = (int)(_piItemBaseId?.GetValue(item)   ?? 0);
                    int  layer    = (int)(_piItemLayer?.GetValue(item)    ?? 1);
                    long durMs    = (long)(_piItemDuration?.GetValue(item) ?? 0L);
                    long createMs = (long)(_piItemCreate?.GetValue(item)   ?? 0L);
                    long fire     = (long)(_piItemFire?.GetValue(item)     ?? 0L);
                    Upsert(u, baseId, layer, durMs, createMs, fire, flagHidden && !_showedUuids.Contains(u));
                }
            }
        }

        // ── Client list (optional) ──
        if (clientComp != null)
        {
            if (!_clientListResolved) ResolveClientList(clientComp);
            var list = _piClientList?.GetValue(clientComp);
            if (list != null)
            {
                foreach (var item in IterList(list))
                {
                    if (item == null) continue;
                    if (!_clientFieldsResolved) ResolveClientFields(item);
                    if (_piClientUuid == null) break;
                    if (_fiClientInvalid != null && (bool)(_fiClientInvalid.GetValue(item) ?? false)) continue;
                    int u = (int)(_piClientUuid.GetValue(item) ?? 0);
                    if (u == 0) continue;
                    _live.Add(u);
                    int   buffId = (int)(_piClientId?.GetValue(item)      ?? 0);
                    int   layer  = (int)(_piClientLayer?.GetValue(item)   ?? 1);
                    float maxL   = (float)(_piClientMaxLife?.GetValue(item) ?? 0f);
                    long  durMs  = maxL > 0f ? (long)(maxL * 1000f) : 0L;
                    Upsert(u, buffId, layer, durMs, 0L, 0L, false);   // no FireUuid → caster unknown (0); no hidden variant
                }
            }
        }

        // Stale sweep — drop entries no longer present in either list.
        _stale.Clear();
        foreach (var kv in _persist)
            if (!_live.Contains(kv.Key)) _stale.Add(kv.Key);
        foreach (var k in _stale) _persist.Remove(k);

        RebuildLists();
    }

    private void Upsert(int uuid, int baseId, int layer, long durMs, long createMs, long fireUuid, bool hidden)
    {
        bool isNew = !_persist.TryGetValue(uuid, out var row);
        BuffTrackPatch.LookupBuff(baseId, out var nm, out var bt, out var tableSkill);
        // The game frees and REUSES buff uuids: a long-lived target (e.g. a boss churning buffs across phases while
        // it stays your selected target) can hand the same uuid to a DIFFERENT buff. Re-populate identity when the
        // incoming baseId differs from what's cached — not only on first sight — or the row keeps the freed buff's
        // name/icon. _persist is already cleared on target change (uuid != _lastUuid) and target loss, so this only
        // covers the same-target reuse case those clears can't catch. GetSourceSkill is read-through (no removal
        // API) so re-running the source resolution is the correct refresh here.
        bool reinit = isNew || row!.BaseId != baseId;
        if (reinit)
        {
            row ??= new TargetBuffRow();
            row.BaseId     = baseId;
            row.Name       = nm;         // raw live name; "" for a hidden buff — the label chain (ResolveEffectLabel) fills it
            row.BuffType   = bt;
            row.FireUuid   = fireUuid;   // caster; constant for a given buff instance
            row.ArrivalSeq = _arrivalSeq++;   // a reinit is effectively a new effect → take a fresh render position
            // Prefer the add-time captured FightSourceInfo skill; fall back to the buff table's static SkillId.
            int src     = BuffTrackPatch.GetSourceSkill(uuid);
            int skillId = src > 0 ? src : tableSkill;
            row.SkillId   = skillId;
            row.SkillName = skillId > 0 ? BuffTrackPatch.LookupSkillName(skillId) : "";
            _persist[uuid] = row;
        }
        else if (row!.SkillId == 0)
        {
            // Late capture: FightSourceInfo can arrive after the buff first appears (already on the mob when the
            // window opened, then re-synced). Retry cheaply while still unknown.
            int s2 = BuffTrackPatch.GetSourceSkill(uuid);
            if (s2 == 0) s2 = tableSkill;
            if (s2 > 0) { row.SkillId = s2; row.SkillName = BuffTrackPatch.LookupSkillName(s2); }
        }
        row!.Layer = layer;
        row.Hidden = hidden;
        bool createChanged = row.CreateTime != createMs;
        if (reinit || row.Duration != durMs || createChanged)
        {
            row.Duration   = durMs;
            row.CreateTime = createMs;
            row.SnapTick   = Environment.TickCount64;
            row.SnapRemain = ComputeSnapRemain(durMs, createMs);
        }
    }

    // True remaining seconds from the server clock: CreateTime + Duration − serverNow (all ms, same epoch).
    // Falls back to full-duration (old behavior) when we lack a real CreateTime (client buffs pass createMs==0)
    // or the server clock isn't available/synced yet — so nothing regresses in those cases.
    private float ComputeSnapRemain(long durMs, long createMs)
    {
        if (durMs <= 0) return -1f;                         // permanent → no timer
        if (createMs > 0)
        {
            long now = _services.CombatSnapshot.ServerNowMs;   // framework clock; 0 until first server-time observation
            // Sanity-gate the clock: a real synced server time is a large Unix-epoch ms value. A tiny/zero value
            // means pre-sync or unavailable → don't trust it, fall back to full duration.
            if (now >= 1_600_000_000_000L)                  // ≈ 2020-09; below this = not a valid server clock
            {
                float remain = (createMs + durMs - now) / 1000f;
                float full   = durMs / 1000f;
                return remain < 0f ? 0f : (remain > full ? full : remain);   // clamp to [0, full]
            }
        }
        return durMs / 1000f;                               // client buff / pre-sync → assume full (unchanged)
    }

    // Source category for a row, classified by caster (FireUuid). Order matters: Mine → MonsterOrUnknown → Other,
    // each row is exactly one. localUuid/targetUuid may be 0 (unresolved) — a 0 id simply never matches, and an
    // otherwise-unclassifiable row falls to Other, so classification never throws and never hides on its own.
    // (EffectSource lives in TargetEffectSelection.cs — the visibility model keys on it.)
    private static EffectSource Category(long fire, long localUuid, long targetUuid)
    {
        // Mine: strict uuid match OR roleId (>>16) fallback — a self-source uuid can differ from the entity uuid in
        // the low (client/summon/entType) bits, same encoding nuance as the threat local-player match.
        if (localUuid != 0 && (fire == localUuid || (fire >> 16) == (localUuid >> 16)))
            return EffectSource.Mine;
        // Monster/unknown: no/unresolved source (0), or the target's OWN self-applied effect (strict + roleId).
        if (fire == 0 || (targetUuid != 0 && (fire == targetUuid || (fire >> 16) == (targetUuid >> 16))))
            return EffectSource.MonsterOrUnknown;
        return EffectSource.Other;   // a valid FireUuid that is neither mine nor the target
    }

    private void RebuildLists()
    {
        _buffs.Clear(); _debuffs.Clear(); _all.Clear();
        // Every row is classified (a few compares) because a picked effect's own From needs its source even when the
        // global FROM filter is all on. Fully guarded: unresolved ids (localUuid/targetUuid == 0) just fail their
        // equality checks; rows fall to "Other" rather than vanish. The decision itself is the model's ShouldShow:
        // one dictionary lookup per row, no allocation.
        var  sel        = Selection;
        long localUuid  = _services.CombatSnapshot.LocalEntityId.Value;
        long targetUuid = _info.LastTargetUuid;
        foreach (var row in _persist.Values)
        {
            if (row.Duration > 0 && row.RemainSec < 0.05f) continue;  // render-time expiry guard
            var cat = Category(row.FireUuid, localUuid, targetUuid);
            // Permanent = no timer (Duration <= 0 ms): Hide permanent drops those from the automatic part only.
            if (!sel.ShouldShow(row.BaseId, row.BuffType == 0, cat, row.Hidden, row.Duration <= 0)) continue;
            if (row.BuffType == 0) _debuffs.Add(row);
            else                   _buffs.Add(row);                    // type 1/2 and unknown → Buffs
            _all.Add(row);                                             // combined list for the compact HUD
        }
        Sort(_buffs); Sort(_debuffs); Sort(_all);
        Cap0(_buffs); Cap0(_debuffs); Cap0(_all);
    }

    // First-seen (arrival) order — effects keep their position, new ones append, expired ones drop out
    // (CooldownBar-style stable ordering rather than re-sorting by remaining time each frame).
    private static void Sort(List<TargetBuffRow> list) =>
        list.Sort((a, b) => a.ArrivalSeq.CompareTo(b.ArrivalSeq));

    private void Cap0(List<TargetBuffRow> list)
    {
        if (list.Count <= Cap) return;
        list.RemoveRange(Cap, list.Count - Cap);
    }

    // ── Reflection ───────────────────────────────────────────────────────────
    private bool          _compReflResolved;
    private PropertyInfo? _piBuffComp;
    private PropertyInfo? _piClientBuffComp;

    private void ResolveCompRefl()
    {
        _compReflResolved = true;
        var t = StellarInterop.FindType("Panda.ZGame.ZEntity");
        if (t == null) return;
        _piBuffComp       = t.GetProperty("BuffComp",       BindingFlags.Public | BindingFlags.Instance);
        _piClientBuffComp = t.GetProperty("ClientBuffComp", BindingFlags.Public | BindingFlags.Instance);
        _services.Log.Info($"[TargetBuff] comp refl: buffComp={_piBuffComp != null} clientComp={_piClientBuffComp != null}");
    }

    // ── Server clock ──
    // True buff remaining = CreateTime + Duration − serverNow. The clock is the framework's own server-time source
    // (_services.CombatSnapshot.ServerNowMs — Unix-epoch ms, same domain as BuffItem.CreateTime/Duration), read
    // directly at the call site in ComputeSnapRemain. We do NOT reach into the game's Panda.Utility.ZServerTime
    // singleton: that instance backs the game's own ping/latency HUD, and touching it per-frame via reflection
    // stalls the HUD's delay readout (it reads a constant 0ms). The framework clock returns 0 until the first
    // server-time observation — the same "0 = unavailable" contract the caller already sanity-gates for.

    private bool          _showedResolved;
    private PropertyInfo? _piFullList;     // pBuffList_ / buffList_        — unfiltered  (Selection.NeedsFullList)
    private PropertyInfo? _piShowedList;   // pShowedBuffList_ / showedBuffList_ — display-filtered (otherwise)

    // Resolve BOTH list sources once; Refresh picks between them at read-time (Selection.NeedsFullList).
    private void ResolveShowedList(object comp)
    {
        _showedResolved = true;
        PropertyInfo? full = null;   int fullPrio   = 99;
        PropertyInfo? showed = null; int showedPrio = 99;
        foreach (var p in comp.GetType().GetProperties(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance))
        {
            int fp = p.Name switch { "pBuffList_" => 0, "buffList_" => 1, _ => 99 };
            if (fp < fullPrio)   { full   = p; fullPrio   = fp; }
            int sp = p.Name switch { "pShowedBuffList_" => 0, "showedBuffList_" => 1, _ => 99 };
            if (sp < showedPrio) { showed = p; showedPrio = sp; }
        }
        // Cross-fall-back so neither is null on a build that lacks one set.
        _piFullList   = full   ?? showed;
        _piShowedList = showed ?? full;
        _services.Log.Info($"[TargetBuff] lists: full={_piFullList?.Name ?? "not found"} showed={_piShowedList?.Name ?? "not found"}");
    }

    // The uuids in the game's display-filtered list, so a full-list read can flag the rest as hidden (row.Hidden). Only
    // runs while Selection.NeedsFullList && NeedsHiddenFlag; reads one property per item (same BuffItem type as the
    // full list, so the cached uuid PropertyInfo serves both).
    private void CollectShowedUuids(object buffComp)
    {
        _showedUuids.Clear();
        var list = _piShowedList?.GetValue(buffComp);
        if (list == null) return;
        foreach (var item in IterList(list))
        {
            if (item == null) continue;
            if (!_itemResolved) ResolveBuffItemFields(item);
            if (_piItemUuid == null) return;
            int u = (int)(_piItemUuid.GetValue(item) ?? 0);
            if (u != 0) _showedUuids.Add(u);
        }
    }

    private bool          _itemResolved;
    private PropertyInfo? _piItemUuid;
    private PropertyInfo? _piItemBaseId;
    private PropertyInfo? _piItemLayer;
    private PropertyInfo? _piItemDuration;
    private PropertyInfo? _piItemCreate;
    private PropertyInfo? _piItemFire;

    private void ResolveBuffItemFields(object item)
    {
        _itemResolved = true;
        foreach (var p in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if      (p.Name == "BuffUuid")   _piItemUuid     = p;
            else if (p.Name == "BuffBaseId") _piItemBaseId   = p;
            else if (p.Name == "Layer")      _piItemLayer    = p;
            else if (p.Name == "Duration")   _piItemDuration = p;
            else if (p.Name == "CreateTime") _piItemCreate   = p;
            else if (p.Name == "FireUuid")   _piItemFire     = p;
        }
        _services.Log.Info($"[TargetBuff] item props: uuid={_piItemUuid != null} dur={_piItemDuration != null} create={_piItemCreate != null}");
    }

    private bool          _clientListResolved;
    private PropertyInfo? _piClientList;

    private void ResolveClientList(object comp)
    {
        _clientListResolved = true;
        _piClientList = comp.GetType().GetProperty("BuffList", BindingFlags.Public | BindingFlags.Instance);
        _services.Log.Info($"[TargetBuff] client BuffList: {_piClientList != null}");
    }

    private bool          _clientFieldsResolved;
    private PropertyInfo? _piClientUuid;
    private PropertyInfo? _piClientId;
    private PropertyInfo? _piClientMaxLife;
    private PropertyInfo? _piClientLayer;
    private FieldInfo?    _fiClientInvalid;

    private void ResolveClientFields(object item)
    {
        _clientFieldsResolved = true;
        var t = item.GetType();
        _piClientUuid    = t.GetProperty("BuffUuid",     BindingFlags.Public | BindingFlags.Instance);
        _piClientId      = t.GetProperty("BuffId",       BindingFlags.Public | BindingFlags.Instance);
        _piClientMaxLife = t.GetProperty("BuffMaxLife",  BindingFlags.Public | BindingFlags.Instance);
        _piClientLayer   = t.GetProperty("CurrentLayer", BindingFlags.Public | BindingFlags.Instance);
        _fiClientInvalid = t.GetField("IsInValid",       BindingFlags.Public | BindingFlags.Instance);
    }

    private static IEnumerable<object?> IterList(object list)
    {
        var t   = list.GetType();
        var cnt = (int)(t.GetProperty("Count")?.GetValue(list) ?? 0);
        var idx = t.GetProperty("Item");
        for (int i = 0; i < cnt; i++)
            yield return idx?.GetValue(list, new object[] { i });
    }

    private bool _loggedError;

    private void LogError(Exception ex)
    {
        if (_loggedError) return;
        _loggedError = true;
        _services.Log.Warning($"[TargetBuff] {ex.InnerException?.Message ?? ex.Message}");
    }
}
