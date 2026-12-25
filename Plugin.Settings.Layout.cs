using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

// Settings window body, house style — the approved prototype's "PROPOSED" block (targetlens-settings.html):
//   ToolHeader: [40 px accent tile, white crosshair] [bold "Target Lens" / muted "N of 6 overlays on"]
//   left column : TARGET HUD (header chip + bar size) · BUFFS / DEBUFFS (header chip, Show title, Size, opacity,
//                 SHOW AUTOMATICALLY, AUTOMATIC: FROM, Select)
//   right column: THREAT / AGGRO · CAST BAR · BOSS SKILL TIMERS · NEARBY MONSTERS (each: header On/Off chip + rows)
// Every side effect is the one the old checkbox window had (same config keys, same SetVisible calls, same debounced
// scale setters) — only the controls changed. Built ONCE; every Func re-pulls live state on the capped refresh.
public sealed partial class Plugin
{
    // Window 700 wide (prototype ≈ 700): body 676 after the fixed 12 px window padding, two FIXED 333 px columns + a
    // 10 px gap. Fixed cells, not weighted ones: weighted cells only split equally when both children prefer the same
    // width (KB Stellar-Design-Language PillPair), and the two columns hold different content.
    private const float SettingsWindowWidth = 700f;
    private const float SettingsColumnW     = (SettingsWindowWidth - 24f - SettingsGap) / 2f;   // 333
    private const float SettingsGap         = 10f;   // between header / columns / panels (the prototype's 10)

    private HudElement BuildSettingsRoot() => new ColumnElement(new HudElement[]
    {
        ToolHeader("header-24.png", () => _loc.T("tl.settings.title"), SettingsStatus),   // Plugin.Settings.Rows.cs
        new RowElement(new HudElement[]
        {
            SettingsColumn(BuildTargetHudSection(), BuildBuffsSection()),
            SettingsColumn(BuildThreatSection(), BuildCastBarSection(), BuildBossTimerSection(), BuildNearbySection()),
        }, Gap: SettingsGap),
    }, Gap: SettingsGap);

    // A fixed-width, TOP-aligned column. A Row centres its children vertically (framework AddLayout: rows MiddleLeft)
    // and neither RowElement nor CellElement has a vertical-alignment option (SDK 2.34), so the shorter left column sat
    // centred with a gap above it. The always-true Fill Conditional gives the cell flexibleHeight, so the row stretches
    // it to the row's full height, and the column inside stays top-anchored (Column = UpperLeft) — the same trick as
    // CrestFrame. The window is content-sized, so there is no extra slack anywhere else.
    private static HudElement SettingsColumn(params HudElement[] sections) => new CellElement(
        new ConditionalElement(() => true, new ColumnElement(sections, Gap: SettingsGap), Fill: true), Width: SettingsColumnW);

    // ── left column ───────────────────────────────────────────────────────────────────────────────────────────────
    // TARGET HUD: caption + hint + the On/Off chip, and the boss-bar size (Slim 1× / Medium 1.5×, the default / Large 2×).
    // A size change re-registers the HUD window (SetHudBarSize), keeping its position and width.
    private HudElement BuildTargetHudSection() => SectionPanel(() => _loc.T("tl.section.targetHud"),
        () => _loc.T("tl.hint.targetHud"),
        OnOffChip(() => _targetHudOn, v =>
        {
            _targetHudOn = v;
            _targetHudWindow.SetVisible(v);
            _cfg.Set<bool>("target_hud_on", v);
            _cfg.Save();
        }),
        new HudElement[]
        {
            // "Size" like every other section ("Boss bar size" was cut to "Boss ba…" beside the 3 chips: the label gets
            // ≈ 65 px of the 333 px column). The "?" help still says it's the boss bar.
            ChoiceRow("tl.row.size", "tl.help.barSize", "tl.section.targetHud", new HudElement[]
            {
                ChoiceChip("tl.choice.slim",   () => _hudSize == 0, () => SetHudBarSize(0), BarSizeChipW),
                ChoiceChip("tl.choice.medium", () => _hudSize == 1, () => SetHudBarSize(1), BarSizeMidChipW),
                ChoiceChip("tl.choice.large",  () => _hudSize == 2, () => SetHudBarSize(2), BarSizeChipW),
            }),
            // Break text: what the break label shows — % / Value / Both (Plugin.TargetHud.BreakText.cs). Live, no rebuild.
            ChoiceRow("tl.row.breakText", "tl.help.breakText", "tl.section.targetHud", new HudElement[]
            {
                ChoiceChip("tl.choice.pct",   () => _breakTextMode == 0, () => SetBreakTextMode(0), BreakPctChipW),
                ChoiceChip("tl.choice.value", () => _breakTextMode == 1, () => SetBreakTextMode(1), BreakValueChipW),
                ChoiceChip("tl.choice.both",  () => _breakTextMode == 2, () => SetBreakTextMode(2), BreakBothChipW),
            }),
        });

    // BUFFS / DEBUFFS: header On/Off chip like the right-column sections (on = the Target Effects window, buff_style 1;
    // off = no effect display, 2). Live: SetBuffsOn flips the window's visibility. While off, EVERY row is recessed
    // (values kept), the Show all / FROM filters and the effect picker included.
    private HudElement BuildBuffsSection()
    {
        Func<bool> on = () => _buffStyle == 1;
        return SectionPanel(() => _loc.T("tl.section.buffs"), () => SectionOffHint(_buffStyle == 1),
            OnOffChip(on, SetBuffsOn), new HudElement[]
        {
            // "Show title" — the List window's header row. Live via the title's ConditionalElement (no window rebuild).
            ChipRow("tl.row.showTitle", "tl.help.buffTitle", "tl.section.buffs", () => _showEffectTitle, v =>
            {
                _showEffectTitle = v;
                _cfg.Set<bool>("show_effect_title", v);
                _cfg.Save();
            }, on),
            // Row size (1.0–2.5x): the drag only stashes the value + readout; the buff-list window is rebuilt
            // ONCE after the slider settles (SetListScale → TickListScaleRebuild), so a live drag never tears it down.
            SliderRow("tl.row.size", "tl.help.buffSize", "tl.section.buffs", () => _listScale, SetListScale, on),
            // The List window's plate (navy fill + gold ring) opacity; 0 % = floating. Live, saved once the drag settles.
            PercentSliderRow("tl.row.bgOpacity", "tl.help.bgOpacity", "tl.section.buffs", () => _overlayBg[OvEffects], SetOverlayBg(OvEffects), on),
            // SHOW AUTOMATICALLY (owner-approved Show-all model): per type, a Show all chip + an indented Show hidden items
            // sub-row, recessed while its parent is Off. Picked effects (Select effects…) override both.
            SubCaption("tl.sub.showAuto", enabled: on),
            ChipRow("tl.row.showAllDebuffs", "tl.help.showAllDebuffs", "tl.section.buffs", () => _selection.ShowAllDebuffs,
                v => SetShowAll(true, v), on),
            SubChipRow("tl.row.showHiddenItems", "tl.help.showHiddenItems", "tl.section.buffs",
                () => _selection.ShowHiddenDebuffs, v => SetShowHiddenItems(true, v), () => on() && _selection.ShowAllDebuffs),
            ChipRow("tl.row.showAllBuffs", "tl.help.showAllBuffs", "tl.section.buffs", () => _selection.ShowAllBuffs,
                v => SetShowAll(false, v), on),
            SubChipRow("tl.row.showHiddenItems", "tl.help.showHiddenItems", "tl.section.buffs",
                () => _selection.ShowHiddenBuffs, v => SetShowHiddenItems(false, v), () => on() && _selection.ShowAllBuffs),
            // AUTOMATIC: FROM — the old SHOW filters, same keys; they now filter only the automatic part.
            SubCaption("tl.sub.autoFrom", "tl.hint.globalFilter", on),
            ChipRow("tl.row.byMe", "tl.help.byMe", "tl.section.buffs", () => _selection.AutoMine,
                v => SetAutoFrom(EffectSource.Mine, v), on),
            ChipRow("tl.row.byOthers", "tl.help.byOthers", "tl.section.buffs", () => _selection.AutoOthers,
                v => SetAutoFrom(EffectSource.Other, v), on),
            ChipRow("tl.row.monster", "tl.help.monster", "tl.section.buffs", () => _selection.AutoMonster,
                v => SetAutoFrom(EffectSource.MonsterOrUnknown, v), on),
            ChipRow("tl.row.hidePermanent", "tl.help.hidePermanent", "tl.section.buffs", () => _selection.HidePermanent,
                SetHidePermanent, on),
            SelectEffectsRow(on),
        });
    }

    // ── right column ──────────────────────────────────────────────────────────────────────────────────────────────
    // Each overlay is its own window, so every header chip takes full effect live: flip that window's visibility
    // straight away (no reserved-height reload caveat). While a section is off its rows are recessed (values kept).
    private HudElement BuildThreatSection()
    {
        Func<bool> on = () => _showThreat;
        return SectionPanel(() => _loc.T("tl.section.threat"), () => SectionOffHint(_showThreat),
            OnOffChip(on, v =>
            {
                _showThreat = v;
                _threatWindow.SetVisible(v);
                _cfg.Set<bool>("show_threat", v);
                _cfg.Save();
            }),
            new HudElement[]
            {
                // ThreatDisplay() reads _threatMode each frame → the rows switch live, no window-size change.
                ChoiceRow("tl.row.display", "tl.help.threatDisplay", "tl.section.threat", new HudElement[]
                {
                    ChoiceChip("tl.choice.topAggro", () => _threatMode == 0, () => SetThreatMode(0), TopAggroChipW, on),
                    ChoiceChip("tl.choice.list",     () => _threatMode == 1, () => SetThreatMode(1), ListChipW, on),
                }, on),
                // The threat window's header row. Live via the title's ConditionalElement (no rebuild).
                ChipRow("tl.row.showTitle", "tl.help.threatTitle", "tl.section.threat", () => _showThreatTitle, v =>
                {
                    _showThreatTitle = v;
                    _cfg.Set<bool>("show_threat_title", v);
                    _cfg.Save();
                }, on),
                // Rebuilt ONCE after the slider settles (SetThreatScale → TickThreatScaleRebuild).
                SliderRow("tl.row.size", "tl.help.threatSize", "tl.section.threat", () => _threatScale, SetThreatScale, on),
                // This overlay's plate (navy fill + gold ring) opacity; 0 % = floating. Live, saved once the drag settles.
                PercentSliderRow("tl.row.bgOpacity", "tl.help.bgOpacity", "tl.section.threat", () => _overlayBg[OvThreat], SetOverlayBg(OvThreat), on),
            });
    }

    private HudElement BuildCastBarSection()
    {
        Func<bool> on = () => _castBarOn;
        return SectionPanel(() => _loc.T("tl.section.castBar"), () => SectionOffHint(_castBarOn),
            OnOffChip(on, v =>
            {
                _castBarOn = v;
                _castBarWindow.SetVisible(v);
                _cfg.Set<bool>("cast_bar_on", v);
                _cfg.Save();
            }),
            new HudElement[]
            {
                // Rebuilt ONCE after the slider settles (SetCastScale → TickCastScaleRebuild).
                SliderRow("tl.row.size", "tl.help.castSize", "tl.section.castBar", () => _castScale, SetCastScale, on),
                // This overlay's plate (navy fill + gold ring) opacity; 0 % = floating. Live, saved once the drag settles.
                PercentSliderRow("tl.row.bgOpacity", "tl.help.bgOpacity", "tl.section.castBar", () => _overlayBg[OvCast], SetOverlayBg(OvCast), on),
            });
    }

    private HudElement BuildBossTimerSection()
    {
        Func<bool> on = () => _bossTimerOn;
        return SectionPanel(() => _loc.T("tl.section.bossTimers"), () => SectionOffHint(_bossTimerOn),
            OnOffChip(on, v =>
            {
                _bossTimerOn = v;
                _bossTimerWindow.SetVisible(v);
                _cfg.Set<bool>("boss_timer_on", v);
                _cfg.Save();
            }),
            new HudElement[]
            {
                ChipRow("tl.row.showTitle", "tl.help.bossTitle", "tl.section.bossTimers", () => _showBossTimerTitle, v =>
                {
                    _showBossTimerTitle = v;
                    _cfg.Set<bool>("show_bosstimer_title", v);
                    _cfg.Save();
                }, on),
                // Rebuilt ONCE after the slider settles (SetBossTimerScale → TickBossTimerScaleRebuild).
                SliderRow("tl.row.size", "tl.help.bossSize", "tl.section.bossTimers", () => _bossTimerScale,
                    SetBossTimerScale, on),
                // This overlay's plate (navy fill + gold ring) opacity; 0 % = floating. Live, saved once the drag settles.
                PercentSliderRow("tl.row.bgOpacity", "tl.help.bgOpacity", "tl.section.bossTimers", () => _overlayBg[OvBoss], SetOverlayBg(OvBoss), on),
            });
    }

    private HudElement BuildNearbySection()
    {
        Func<bool> on = () => _nearbyOn;
        return SectionPanel(() => _loc.T("tl.section.nearby"), () => SectionOffHint(_nearbyOn),
            OnOffChip(on, v =>
            {
                _nearbyOn = v;
                _nearbyWindow.SetVisible(v);
                _cfg.Set<bool>("nearby_on", v);
                _cfg.Save();
            }),
            new HudElement[]
            {
                ChipRow("tl.row.showTitle", "tl.help.nearbyTitle", "tl.section.nearby", () => _showNearbyTitle, v =>
                {
                    _showNearbyTitle = v;
                    _cfg.Set<bool>("show_nearby_title", v);
                    _cfg.Save();
                }, on),
                // Cap the list by the player's lock range (LockCancelRange) instead of the fixed ~60 m. Pushed into the
                // tracker, which reads LockableRangeOnly each poll → live, no rebuild. Config key keeps its old name.
                ChipRowLive(LockRangeLabel, "tl.row.lockRange", "tl.help.lockRange", "tl.section.nearby",
                    () => _nearbyLockableOnly, v =>
                    {
                        _nearbyLockableOnly = v;
                        _nearby.LockableRangeOnly = v;
                        _cfg.Set<bool>("nearby_targetable_only", v);
                        _cfg.Save();
                    }, on),
                // Rebuilt ONCE after the slider settles (SetNearbyScale → TickNearbyScaleRebuild).
                SliderRow("tl.row.size", "tl.help.nearbySize", "tl.section.nearby", () => _nearbyScale, SetNearbyScale, on),
                // This overlay's plate (navy fill + gold ring) opacity; 0 % = floating. Live, saved once the drag settles.
                PercentSliderRow("tl.row.bgOpacity", "tl.help.bgOpacity", "tl.section.nearby", () => _overlayBg[OvNearby], SetOverlayBg(OvNearby), on),
            });
    }
}
