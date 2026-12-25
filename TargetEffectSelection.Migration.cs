using System;
using System.Collections.Generic;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// Persistence + the one-time, versioned migration from the old Include/Exclude model (TargetLens ≤ 2.0.x).
///
/// New keys ("select" section): <c>model.version</c> (2), <c>show_all.debuffs|buffs</c>, <c>show_hidden.debuffs|buffs</c>,
/// <c>pick.debuffs|buffs</c> (int[] interleaved <c>[id, flags, id, flags, …]</c>; flags bits 0-2 = From, bit 3 = Never).
/// The global FROM filter + Hide permanent keep their old "settings" keys (<c>show_mine</c>, <c>show_others</c>,
/// <c>show_monster</c>, <c>hide_permanent</c>) — same meaning, now applied to the automatic part only.
///
/// Old keys are NEVER written or removed (downgrade safety): <c>track.buffs|debuffs</c>, <c>mode.buffs|debuffs</c>
/// ("select") and <c>show_hidden</c> ("settings") stay exactly as the old version left them.
///
/// Migration (runs once, when <c>model.version</c> &lt; 2):
///   • New install (no old key at all) → Show all ON, Show hidden OFF (both types), no picks; Hide permanent OFF is
///     written to "settings" (the old code default was ON, so an EXISTING user's absent key keeps meaning ON).
///   • Existing player — the screen must look as before:
///       – a tab in Only-ticked mode → Show all OFF; its ticked ids become Always with From = the old global FROM
///         values (all three off → Never: the old screen showed none of them);
///       – a tab in All-except mode → Show all ON; its ticked ids become Never;
///       – both types' Show hidden = the old global <c>show_hidden</c> (default ON).
/// </summary>
internal sealed partial class TargetEffectSelection
{
    internal const int ModelVersion = 2;

    internal const string KeyVersion           = "model.version";
    internal const string KeyShowAllDebuffs    = "show_all.debuffs";
    internal const string KeyShowAllBuffs      = "show_all.buffs";
    internal const string KeyShowHiddenDebuffs = "show_hidden.debuffs";
    internal const string KeyShowHiddenBuffs   = "show_hidden.buffs";
    internal const string KeyPickDebuffs       = "pick.debuffs";
    internal const string KeyPickBuffs         = "pick.buffs";

    // "settings" section (old keys, still live).
    internal const string KeyAutoMine      = "show_mine";
    internal const string KeyAutoOthers    = "show_others";
    internal const string KeyAutoMonster   = "show_monster";
    internal const string KeyHidePermanent = "hide_permanent";

    // Old model (read-only here).
    private const string OldTrackBuffs   = "track.buffs";
    private const string OldTrackDebuffs = "track.debuffs";
    private const string OldModeBuffs    = "mode.buffs";
    private const string OldModeDebuffs  = "mode.debuffs";
    private const string OldShowHidden   = "show_hidden";
    private const int    OldIncludeOnly  = 0;   // old TrackMode.IncludeOnly; anything else = ExcludeBelow (its default)

    // Any of these present → the plugin has run before (an existing player). Every key the ≤ 2.0.x settings window or
    // picker could have written.
    private static readonly string[] OldSelectKeys = { OldTrackBuffs, OldTrackDebuffs, OldModeBuffs, OldModeDebuffs };
    private static readonly string[] OldSettingsKeys =
    {
        "buff_style", "list_scale", "show_effect_title", OldShowHidden, KeyAutoMine, KeyAutoOthers, KeyAutoMonster,
        KeyHidePermanent, "target_hud_on", "hud_bar_size", "boss_bar_size", "break_text", "show_threat", "threat_mode",
        "show_threat_title", "threat_scale", "cast_bar_on", "cast_scale", "boss_timer_on", "show_bosstimer_title",
        "bosstimer_scale", "nearby_on", "show_nearby_title", "nearby_targetable_only", "nearby_scale", "overlay_bg",
    };

    /// <summary>Migrates once if needed, then loads the model from both sections.</summary>
    public static TargetEffectSelection Load(IConfigSection select, IConfigSection settings)
    {
        if (select.Get(KeyVersion, 0) < ModelVersion) Migrate(select, settings);

        var s = new TargetEffectSelection
        {
            ShowAllDebuffs    = select.Get(KeyShowAllDebuffs, true),
            ShowAllBuffs      = select.Get(KeyShowAllBuffs, true),
            ShowHiddenDebuffs = select.Get(KeyShowHiddenDebuffs, false),
            ShowHiddenBuffs   = select.Get(KeyShowHiddenBuffs, false),
            AutoMine          = settings.Get(KeyAutoMine, true),
            AutoOthers        = settings.Get(KeyAutoOthers, true),
            AutoMonster       = settings.Get(KeyAutoMonster, true),
            // Old default ON: an existing player's absent key keeps meaning ON; a new install had OFF written by Migrate.
            HidePermanent     = settings.Get(KeyHidePermanent, true),
        };
        ReadPicks(select.Get<int[]?>(KeyPickDebuffs, null), s._debuffs);
        ReadPicks(select.Get<int[]?>(KeyPickBuffs, null), s._buffs);
        s.RecountAlways();
        return s;
    }

    /// <summary>Persists the picks + per-type switches ("select" section) and saves. Never touches the old keys.</summary>
    public void Save(IConfigSection select)
    {
        select.Set(KeyShowAllDebuffs, ShowAllDebuffs);
        select.Set(KeyShowAllBuffs, ShowAllBuffs);
        select.Set(KeyShowHiddenDebuffs, ShowHiddenDebuffs);
        select.Set(KeyShowHiddenBuffs, ShowHiddenBuffs);
        select.Set(KeyPickDebuffs, WritePicks(_debuffs));
        select.Set(KeyPickBuffs, WritePicks(_buffs));
        select.Save();
    }

    /// <summary>Persists the global FROM filter + Hide permanent ("settings" section, their old keys) and saves.</summary>
    public void SaveAuto(IConfigSection settings)
    {
        settings.Set(KeyAutoMine, AutoMine);
        settings.Set(KeyAutoOthers, AutoOthers);
        settings.Set(KeyAutoMonster, AutoMonster);
        settings.Set(KeyHidePermanent, HidePermanent);
        settings.Save();
    }

    // ── migration ────────────────────────────────────────────────────────────────────────────────────────────────
    internal static void Migrate(IConfigSection select, IConfigSection settings)
    {
        bool existing = AnyPresent(select, OldSelectKeys) || AnyPresent(settings, OldSettingsKeys);
        var m = new TargetEffectSelection();
        if (!existing)
        {
            // New install: Show all ON, Show hidden OFF (the property defaults), no picks; global FROM all ON (the
            // unchanged key defaults); Hide permanent OFF — written, because its key default stays ON for old players.
            m.ShowHiddenDebuffs = m.ShowHiddenBuffs = false;
            settings.Set(KeyHidePermanent, false);
            settings.Save();
        }
        else
        {
            bool hidden = settings.Get(OldShowHidden, true);   // old default ON
            m.ShowHiddenDebuffs = m.ShowHiddenBuffs = hidden;
            int from = (settings.Get(KeyAutoMine, true) ? (int)EffectFrom.Me : 0)
                     | (settings.Get(KeyAutoOthers, true) ? (int)EffectFrom.Others : 0)
                     | (settings.Get(KeyAutoMonster, true) ? (int)EffectFrom.Monster : 0);
            m.ShowAllDebuffs = MigrateType(select.Get(OldModeDebuffs, 1), select.Get<int[]?>(OldTrackDebuffs, null), from, m._debuffs);
            m.ShowAllBuffs   = MigrateType(select.Get(OldModeBuffs, 1),   select.Get<int[]?>(OldTrackBuffs, null),   from, m._buffs);
        }
        m.Save(select);                       // writes only the new keys (+ Save)
        select.Set(KeyVersion, ModelVersion);
        select.Save();
    }

    // One type: returns its Show all; fills the picks. Only-ticked → Show all OFF + ticks Always with the old global
    // FROM (none on → Never: the old screen showed none of them, and From must keep one source on). All-except →
    // Show all ON + ticks Never.
    private static bool MigrateType(int mode, int[]? ticked, int globalFrom, Dictionary<int, int> picks)
    {
        bool onlyTicked = mode == OldIncludeOnly;
        int flags = !onlyTicked ? FromMask | NeverBit : globalFrom != 0 ? globalFrom : FromMask | NeverBit;
        if (ticked != null)
            foreach (int id in ticked) picks[id] = flags;
        return !onlyTicked;
    }

    // Presence test that works for any stored type: the framework deserializes a present key to a non-null JsonElement.
    private static bool AnyPresent(IConfigSection cfg, string[] keys)
    {
        foreach (var k in keys) if (cfg.Get<object?>(k, null) != null) return true;
        return false;
    }

    private static void ReadPicks(int[]? flat, Dictionary<int, int> into)
    {
        if (flat == null) return;
        for (int i = 0; i + 1 < flat.Length; i += 2)
        {
            int flags = flat[i + 1] & (FromMask | NeverBit);
            if ((flags & FromMask) == 0) flags |= FromMask;   // a hand-edited "no source" pick → all sources (UI invariant)
            into[flat[i]] = flags;
        }
    }

    private static int[] WritePicks(Dictionary<int, int> picks)
    {
        var flat = new int[picks.Count * 2];
        int i = 0;
        foreach (var kv in picks) { flat[i++] = kv.Key; flat[i++] = kv.Value; }
        return flat;
    }
}
