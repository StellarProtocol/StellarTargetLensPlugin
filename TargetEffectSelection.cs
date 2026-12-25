using System;
using System.Collections.Generic;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>Who applied an effect, relative to the local player and the current target (one class per effect).</summary>
internal enum EffectSource
{
    /// <summary>The local player applied it.</summary>
    Mine,
    /// <summary>A third party (not me, not the target) applied it.</summary>
    Other,
    /// <summary>The target applied it to itself, or the source is unknown (no caster).</summary>
    MonsterOrUnknown,
}

/// <summary>A picked effect's own "From" sources (bit set; at least one stays on through the UI).</summary>
[Flags]
internal enum EffectFrom
{
    None    = 0,
    Me      = 1,
    Others  = 2,
    Monster = 4,
    All     = Me | Others | Monster,
}

/// <summary>
/// Target Effects visibility model ("Show all" model, owner-approved 2026-12-25, _scratch\prototypes\
/// targetlens-showall-APPROVED.md). Unity-free — unit-tested in tests\Stellar.TargetLens.Tests.
///   • Per type (debuffs / buffs): <see cref="ShowAllDebuffs"/> + <see cref="ShowHiddenDebuffs"/> drive the AUTOMATIC part.
///   • The global FROM filter (<see cref="AutoMine"/> / <see cref="AutoOthers"/> / <see cref="AutoMonster"/>) and
///     <see cref="HidePermanent"/> filter ONLY the automatic part.
///   • Picked effects (per base id) override everything: Always (shown when its source is on in its OWN From, hidden or
///     not, permanent or not) or Never (never shown, even with Show all on).
/// <see cref="ShouldShow"/> is one dictionary lookup + a few compares — O(1) per effect per refresh, no allocation.
/// Persistence: the picks + per-type switches live in the "select" config section (new keys, see
/// TargetEffectSelection.Migration.cs); the FROM filter + Hide permanent keep their old "settings" keys.
/// </summary>
internal sealed partial class TargetEffectSelection
{
    private const int FromMask = (int)EffectFrom.All;
    private const int NeverBit = 8;   // packed per-id flags: bits 0-2 = From, bit 3 = Never

    private readonly Dictionary<int, int> _debuffs = new();
    private readonly Dictionary<int, int> _buffs   = new();
    private int _alwaysPicks;   // picks (both types) set to Always — the tracker reads the full list only when needed

    // ── per-type automatic part ──────────────────────────────────────────────────────────────────────────────────
    public bool ShowAllDebuffs    { get; set; } = true;
    public bool ShowAllBuffs      { get; set; } = true;
    public bool ShowHiddenDebuffs { get; set; }
    public bool ShowHiddenBuffs   { get; set; }

    // ── global FROM filter + Hide permanent (automatic part only) ────────────────────────────────────────────────
    public bool AutoMine      { get; set; } = true;
    public bool AutoOthers    { get; set; } = true;
    public bool AutoMonster   { get; set; } = true;
    public bool HidePermanent { get; set; }

    public bool ShowAll(bool debuff)    => debuff ? ShowAllDebuffs : ShowAllBuffs;
    public bool ShowHidden(bool debuff) => debuff ? ShowHiddenDebuffs : ShowHiddenBuffs;

    public void SetShowAll(bool debuff, bool on)
    {
        if (debuff) ShowAllDebuffs = on; else ShowAllBuffs = on;
    }

    public void SetShowHidden(bool debuff, bool on)
    {
        if (debuff) ShowHiddenDebuffs = on; else ShowHiddenBuffs = on;
    }

    private Dictionary<int, int> Map(bool debuff) => debuff ? _debuffs : _buffs;

    // ── picks ────────────────────────────────────────────────────────────────────────────────────────────────────
    public bool IsPicked(int baseId, bool debuff) => Map(debuff).ContainsKey(baseId);

    /// <summary>The pick's settings; false when <paramref name="baseId"/> is not picked.</summary>
    public bool TryGetPick(int baseId, bool debuff, out bool never, out EffectFrom from)
    {
        if (Map(debuff).TryGetValue(baseId, out int f))
        {
            never = (f & NeverBit) != 0;
            from  = (EffectFrom)(f & FromMask);
            return true;
        }
        never = false; from = EffectFrom.None;
        return false;
    }

    /// <summary>Tick = pick with Show = Always, From = Me + Others + Monster (replaces any earlier settings).</summary>
    public void Pick(int baseId, bool debuff) => Put(Map(debuff), baseId, FromMask);

    /// <summary>Untick = remove the pick; its settings are forgotten.</summary>
    public void Unpick(int baseId, bool debuff)
    {
        var map = Map(debuff);
        if (map.TryGetValue(baseId, out int f)) { map.Remove(baseId); if ((f & NeverBit) == 0) _alwaysPicks--; }
    }

    /// <summary>Show = Never (true) or Always (false). Keeps the From sources. No-op when not picked.</summary>
    public void SetNever(int baseId, bool debuff, bool never)
    {
        var map = Map(debuff);
        if (!map.TryGetValue(baseId, out int f)) return;
        Put(map, baseId, never ? f | NeverBit : f & ~NeverBit);
    }

    /// <summary>
    /// Turns one From source on or off. Refused (returns false, nothing changes) when it would leave no source on, or
    /// when the effect isn't picked.
    /// </summary>
    public bool SetFrom(int baseId, bool debuff, EffectFrom source, bool on)
    {
        var map = Map(debuff);
        if (!map.TryGetValue(baseId, out int f)) return false;
        int next = on ? f | ((int)source & FromMask) : f & ~((int)source & FromMask);
        if ((next & FromMask) == 0) return false;
        Put(map, baseId, next);
        return true;
    }

    /// <summary>"Untick all" for one type.</summary>
    public void ClearPicks(bool debuff)
    {
        Map(debuff).Clear();
        RecountAlways();
    }

    /// <summary>Number of picked ids of a type (per id, not per name group).</summary>
    public int PickCount(bool debuff) => Map(debuff).Count;

    /// <summary>Always / Never counts of a type, per id. Walks the picks — call on a change, never per refresh.</summary>
    public void CountPicks(bool debuff, out int always, out int never)
    {
        always = never = 0;
        foreach (var f in Map(debuff).Values) { if ((f & NeverBit) != 0) never++; else always++; }
    }

    /// <summary>
    /// Always / Never counts of a type per NAME GROUP — the unit the Select Effects picker lists and counts — without
    /// the picker's full table: only the picked ids are keyed. <paramref name="groupKey"/>(id, debuff) returns the id's
    /// group key (its display label), or null when the picker would not list it under this type (no table row / other
    /// type) — such an id is not counted. A group is Never only when every picked member is Never (the UI always writes
    /// a group's members together, so a mixed group is unreachable). <paramref name="scratch"/> is reused (cleared here)
    /// so a recount allocates nothing. Walks the picks — call on a change, never per refresh.
    /// </summary>
    public void CountPickGroups(bool debuff, Func<int, bool, string?> groupKey, Dictionary<string, bool> scratch,
        out int always, out int never)
    {
        scratch.Clear();
        foreach (var kv in Map(debuff))
        {
            string? key = groupKey(kv.Key, debuff);
            if (key == null) continue;
            bool isNever = (kv.Value & NeverBit) != 0;
            scratch[key] = scratch.TryGetValue(key, out bool wasNever) ? wasNever && isNever : isNever;
        }
        always = never = 0;
        foreach (var nv in scratch.Values) { if (nv) never++; else always++; }
    }

    public bool HasAlwaysPicks => _alwaysPicks > 0;

    /// <summary>
    /// The tracker must read the game's FULL (unfiltered) buff list: some type shows its hidden effects automatically,
    /// or an Always pick may be a hidden effect (picks show hidden or not).
    /// </summary>
    public bool NeedsFullList => (ShowAllDebuffs && ShowHiddenDebuffs) || (ShowAllBuffs && ShowHiddenBuffs) || _alwaysPicks > 0;

    /// <summary>
    /// Some type shows its effects automatically WITHOUT the hidden ones, so a full-list read must tell hidden effects
    /// apart (the tracker then also reads the game's display-filtered list).
    /// </summary>
    public bool NeedsHiddenFlag => (ShowAllDebuffs && !ShowHiddenDebuffs) || (ShowAllBuffs && !ShowHiddenBuffs);

    // ── the decision ─────────────────────────────────────────────────────────────────────────────────────────────
    /// <summary>
    /// The approved visibility table:
    ///   picked, Never                      → no (even with Show all on)
    ///   picked, Always, source on in From  → yes (hidden or not, regardless of the global FROM and Hide permanent)
    ///   picked, Always, source off         → no
    ///   not picked, Show all on            → yes if it passes the global FROM, Hide permanent and the type's Show hidden
    ///   not picked, Show all off           → no
    /// </summary>
    public bool ShouldShow(int baseId, bool debuff, EffectSource source, bool hidden, bool permanent)
    {
        if (Map(debuff).TryGetValue(baseId, out int f))
            return (f & NeverBit) == 0 && (f & (int)Bit(source)) != 0;
        if (!ShowAll(debuff)) return false;
        if (hidden && !ShowHidden(debuff)) return false;
        if (permanent && HidePermanent) return false;
        return source switch
        {
            EffectSource.Mine             => AutoMine,
            EffectSource.MonsterOrUnknown => AutoMonster,
            _                             => AutoOthers,
        };
    }

    public static EffectFrom Bit(EffectSource source) => source switch
    {
        EffectSource.Mine             => EffectFrom.Me,
        EffectSource.MonsterOrUnknown => EffectFrom.Monster,
        _                             => EffectFrom.Others,
    };

    // ── internals ────────────────────────────────────────────────────────────────────────────────────────────────
    private void Put(Dictionary<int, int> map, int baseId, int flags)
    {
        bool wasAlways = map.TryGetValue(baseId, out int old) && (old & NeverBit) == 0;
        map[baseId] = flags;
        bool isAlways = (flags & NeverBit) == 0;
        if (wasAlways != isAlways) _alwaysPicks += isAlways ? 1 : -1;
    }

    private void RecountAlways()
    {
        _alwaysPicks = 0;
        foreach (var f in _debuffs.Values) if ((f & NeverBit) == 0) _alwaysPicks++;
        foreach (var f in _buffs.Values)   if ((f & NeverBit) == 0) _alwaysPicks++;
    }
}
