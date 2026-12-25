using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// Effect-picker rows, house style. ONE scroll-windowed list serves both tabs: every slot reads the ACTIVE tab's filtered
/// arrays at <see cref="_selOffset"/>+slot. A row is a filled 26 px tile in a 28 px slot (<see cref="ListSlot"/>):
///   [16 px tick box] [game icon 20] [amber ★ recommended] [name …] [muted ×N | "hidden" | green flash] [pick chip]
/// The whole row is the click target: tick = pick every member id of the name group (Show = Always, From = all three),
/// untick = remove the pick (its settings are forgotten). Picked = accent wash + accent box with "✓" + the fixed-width
/// pick chip ("Always" / "Always · Me+Others" / red "Never"), which opens the pick popover
/// (Plugin.SelectWindow.Popover.cs). The list always includes the game's hidden effects, tagged a muted "hidden".
/// Hover follows the rounded tile (Bubble fill around a Bare selectable).
/// Per-refresh cost: each Func is O(1) — the group's picked / recommended / chip state is cached per slot and recomputed
/// only when the slot shows another group or <see cref="_selVersion"/> moved; the ×N label is a per-slot FmtCache.
/// </summary>
public sealed partial class Plugin
{
    private const float SelCheckBoxSize = 16f;
    private const float SelIconSize     = 20f;
    // Right column: the bold flash words (fil "Naidagdag" ≈ 66, th "นำออกแล้ว" ≈ 63) and "hidden" (id "tersembunyi"
    // ≈ 78 plain) fit, so the name column keeps one width on every row (house rule 10).
    private const float SelValueColW    = 80f;

    // ── active-tab views (no allocation: they return the existing arrays) ─────────────────────────────────────────
    private int      SelFiltCount   => _activeTab == 0 ? _dtFiltCount   : _btFiltCount;
    private int[]    SelFiltIds     => _activeTab == 0 ? _dtFiltIds     : _btFiltIds;
    private string[] SelFiltNames   => _activeTab == 0 ? _dtFiltNames   : _btFiltNames;
    private int[][]  SelFiltMembers => _activeTab == 0 ? _dtFiltMembers : _btFiltMembers;
    private bool[]   SelFiltHidden  => _activeTab == 0 ? _dtFiltHidden  : _btFiltHidden;
    private string   SelFilter      => _activeTab == 0 ? _dtFilter      : _btFilter;

    // Bound once (a method-group conversion allocates a delegate each time it is written).
    private Func<int, bool>? _isDebuffTrackedFn, _isBuffTrackedFn;
    private Func<int, bool> SelIsTracked => _activeTab == 0
        ? _isDebuffTrackedFn ??= id => _selection.IsPicked(id, true)
        : _isBuffTrackedFn ??= id => _selection.IsPicked(id, false);

    // ── ticked GROUP counts per tab (header status, tab chips, footer, confirm) ──────────────────────────────────
    // A group counts once it is fully ticked (the row's tick box). Recounted only when _selVersion moved (a click, a
    // load, a re-filter) — a walk over the groups, never per refresh. Before the tables load, the picked-group counts
    // (EnsurePickGroupCounts) stand in — never the raw id counts, which read e.g. 27 for 12 groups.
    // A group's Show is its first member's (a group's members are always written together).
    private int _tickCountVer = -1, _dtTicked, _btTicked, _dtAlways, _dtNever, _btAlways, _btNever;

    private void EnsureTickCounts()
    {
        if (_tickCountVer == _selVersion) return;
        if (!_buffTabLoaded)
        {
            if (!EnsurePickGroupCounts()) return;   // not countable yet → keep the old values, retry next call
            _tickCountVer = _selVersion;
            _dtAlways = _pgDtAlways; _dtNever = _pgDtNever; _btAlways = _pgBtAlways; _btNever = _pgBtNever;
            _dtTicked = _dtAlways + _dtNever; _btTicked = _btAlways + _btNever;
            return;
        }
        _tickCountVer = _selVersion;
        CountTicked(_dtMembers, _dtCount, true, out _dtAlways, out _dtNever);
        CountTicked(_btMembers, _btCount, false, out _btAlways, out _btNever);
        _dtTicked = _dtAlways + _dtNever; _btTicked = _btAlways + _btNever;
    }

    private void CountTicked(int[][] members, int count, bool debuff, out int always, out int never)
    {
        always = never = 0;
        var isPicked = debuff ? _isDebuffTrackedFn ??= id => _selection.IsPicked(id, true)
                              : _isBuffTrackedFn ??= id => _selection.IsPicked(id, false);
        for (int i = 0; i < count; i++)
        {
            if (!GroupAllTracked(members[i], isPicked)) continue;
            _selection.TryGetPick(members[i][0], debuff, out bool nv, out _);
            if (nv) never++; else always++;
        }
    }

    // ── picked NAME-GROUP counts without the picker's table (Settings "N always · M never") ───────────────────────
    // The picker groups ~all BuffTableBase rows by display label, which is too heavy for the login / Settings path. The
    // status only needs the PICKED ids' groups, so each picked id is keyed by the same label the picker groups by
    // (live table Name via BuffTrackPatch's cached row lookup → ResolveEffectLabel); ids the picker would not list under
    // that type (no row / other BuffType) are skipped. Matches the picker's header whenever no group is half-picked
    // (only an old per-id config can do that — the picker then reads the group unticked while this counts it).
    // Recounted only when _selVersion moved (a pick change, a table load, GameText Ready) — tens of row lookups, never
    // per refresh. "Countable" = the game's buff table answers AND every label that needs the framework's game text has
    // it; until then the status stays blank (retried ≤1 Hz) so it never shows a number that changes once both are in.
    private const float PickGroupRetryS = 1f;
    private int   _pgVer = -1, _pgDtAlways, _pgDtNever, _pgBtAlways, _pgBtNever;
    private bool  _pgKnown, _pgNeedsText;
    private float _pgRetryAt = float.MinValue;
    private readonly System.Collections.Generic.Dictionary<string, bool> _pgScratch = new(StringComparer.Ordinal);
    private Func<int, bool, string?>? _pgKeyFn;   // bound once

    private bool EnsurePickGroupCounts()
    {
        if (_pgVer == _selVersion && (_pgKnown || _services.Framework.TimeNow < _pgRetryAt)) return _pgKnown;
        _pgVer = _selVersion;
        _pgKnown = false;
        if (_selection.PickCount(true) + _selection.PickCount(false) == 0)
        {
            _pgDtAlways = _pgDtNever = _pgBtAlways = _pgBtNever = 0;
            return _pgKnown = true;
        }
        _pgRetryAt = _services.Framework.TimeNow + PickGroupRetryS;
        if (!BuffTrackPatch.BuffTableReady()) return false;
        _pgNeedsText = false;
        _pgKeyFn ??= PickGroupKey;
        _selection.CountPickGroups(true,  _pgKeyFn, _pgScratch, out int da, out int dn);
        _selection.CountPickGroups(false, _pgKeyFn, _pgScratch, out int ba, out int bn);
        if (_pgNeedsText) return false;   // a label would still change once the framework's game text is ready
        _pgDtAlways = da; _pgDtNever = dn; _pgBtAlways = ba; _pgBtNever = bn;
        return _pgKnown = true;
    }

    // The picker's grouping key for one picked id: null = the picker does not list it under this type.
    private string? PickGroupKey(int id, bool debuff)
    {
        BuffTrackPatch.LookupBuff(id, out var gameName, out int buffType, out _);
        if (buffType < 0 || (buffType == 0) != debuff) return null;
        var gt = _services.GameText;
        if (!gt.IsReady && (string.IsNullOrEmpty(gameName) || gt.IsPlaceholderName(gameName))
            && !EffectOverrides.ContainsKey(id))
            _pgNeedsText = true;
        return ResolveEffectLabel(id, gameName);
    }

    private int SelActiveTicked { get { EnsureTickCounts(); return _activeTab == 0 ? _dtTicked : _btTicked; } }

    // ── per-slot cache ────────────────────────────────────────────────────────────────────────────────────────────
    // Keyed by the group's member array (a group's identity: the filter re-uses the same arrays) + _selVersion.
    private readonly int[]?[] _slotMembers = new int[]?[SettingsPoolSize];
    private readonly int[]    _slotVer     = new int[SettingsPoolSize];
    private readonly bool[]   _slotTicked  = new bool[SettingsPoolSize];
    private readonly bool[]   _slotRec     = new bool[SettingsPoolSize];
    private readonly int[]    _slotPickKey = new int[SettingsPoolSize];   // PickKey of the group, -1 = not picked
    private readonly FmtCache[] _slotVarFmt = NewFmtCaches(SettingsPoolSize);

    private static FmtCache[] NewFmtCaches(int n)
    {
        var a = new FmtCache[n];
        for (int i = 0; i < n; i++) a[i] = new FmtCache();
        return a;
    }

    private int[]? SlotMembers(int slot)
    {
        int i = _selOffset + slot;
        return i >= 0 && i < SelFiltCount ? SelFiltMembers[i] : null;
    }

    private void BindSlot(int slot)
    {
        var m = SlotMembers(slot);
        if (ReferenceEquals(m, _slotMembers[slot]) && _slotVer[slot] == _selVersion) return;
        _slotMembers[slot] = m;
        _slotVer[slot] = _selVersion;
        _slotTicked[slot] = m != null && GroupAllTracked(m, SelIsTracked);
        _slotRec[slot]    = m != null && IsRecommendedGroup(m);
        // The pick chip's state = the first member's settings (a group's members are always written together).
        _slotPickKey[slot] = _slotTicked[slot] ? PickKey(m![0], _activeTab == 0) : -1;
    }

    private bool SlotTicked(int slot)      { BindSlot(slot); return _slotTicked[slot]; }
    private bool SlotRecommended(int slot) { BindSlot(slot); return _slotRec[slot]; }
    private int  SlotPickKey(int slot)     { BindSlot(slot); return _slotPickKey[slot]; }

    // The game hides this group (every member has no raw name or icon) — the muted "hidden" tag. Always listed.
    private bool SlotHidden(int slot)
    {
        int i = _selOffset + slot;
        return i >= 0 && i < SelFiltCount && SelFiltHidden[i];
    }

    // ── the tile ──────────────────────────────────────────────────────────────────────────────────────────────────
    private HudElement BuildEffectTile(int slot) => new BubbleElement(new SelectableElement(
        new RowElement(new HudElement[]
        {
            new SpacerElement(2f, ListTileHeight),   // height strut + (with the 6 px gap) the 8 px left inset
            EffectTickBox(slot),
            // Fixed cell + centring Row: a bare picture in a Cell is stretched sideways (the icon-squish gotcha).
            new CellElement(new RowElement(new HudElement[]
                {
                    new GameTextureElement(() => SlotIcon(slot), (int)SelIconSize, (int)SelIconSize, () => _selUv[slot]),
                }, Gap: 0.01f, Justify: RowJustify.Center), Width: SelIconSize),
            // Curated "recommended" groups: an amber ★ (plain text — a bold ★ is untrusted). Not localized: a marker.
            new ConditionalElement(() => SlotRecommended(slot),
                new CellElement(new TextElement(() => "★", Color: () => CautionColor(), NoWrap: true), Width: 12f))
                { Prebuild = true },
            new CellElement(new TextElement(() => SlotName(slot), Color: () => TextColor(), NoWrap: true) { Ellipsize = true },
                Weight: 1f),
            // Right column: muted ×N / "hidden", or for ~1 s after a click on this group the bold green "Added" /
            // "Removed" (bold can't toggle live → two texts). Same fixed cell, so the swap never moves the name.
            new CellElement(new ConditionalElement(() => SlotFlashing(slot),
                new TextElement(SelFlashLabel, Color: () => SelFlashTextColor(), Align: TextAlign.Right, NoWrap: true,
                    FontSize: 13) { Bold = true },
                new TextElement(() => SlotRightLabel(slot), Color: () => MutedText(), Align: TextAlign.Right, NoWrap: true))
                { Prebuild = true }, Width: SelValueColW),
            // Pick chip (picked rows only) in a FIXED cell, so ticking never moves the name / right column.
            new CellElement(new ConditionalElement(() => SlotTicked(slot), PickChip(slot)) { Prebuild = true },
                Width: PickChipW),                   // Plugin.SelectWindow.Popover.cs
            new SpacerElement(2f, 1f),               // right inset
        }, Gap: 6f),
        OnClick: () => ToggleSlot(slot))
        { Bare = true, OnHover = over => SetSelSlotHover(slot, over) })
    {
        FillColorFn = () => Fade(EffectTileFill(slot)),
        CornerRadius = TileRadius, PaddingX = 0f, PaddingY = 0f,
    };

    // Tile → accent wash (picked, Always or Never — the chip tells them apart) → green while its click flash runs; hover
    // lightens whichever.
    private ColorRgba EffectTileFill(int slot)
    {
        var fill = SlotFlashing(slot)  ? Over(SuccessColor() with { A = FlashWashAlpha }, TileColor())
                 : !SlotTicked(slot)   ? TileColor()
                 :                       Over(AccentColor() with { A = AccentWashAlpha }, TileColor());
        return SelSlotHovered(slot) ? HoverFill(fill) : fill;
    }

    // 16 px rounded tick box: picked = solid accent + white "✓", unticked = an empty Neutral box. One element (live
    // glyph + live fill), so ticking never rebuilds anything. Text.Height pins the plain 14 px glyph's line box to 16,
    // so the box stays exactly 16 × 16.
    private HudElement EffectTickBox(int slot) => new CellElement(new BubbleElement(new RowElement(new HudElement[]
        {
            new SpacerElement(0f, SelCheckBoxSize),
            new TextElement(() => !SlotTicked(slot) ? string.Empty : "✓",
                () => EnsureContrast(White, AccentColor(), SolidMinContrast),
                Width: SelCheckBoxSize, Align: TextAlign.Center, NoWrap: true) { Height = SelCheckBoxSize },
        }, Gap: 0.01f, Justify: RowJustify.Center))
    {
        FillColorFn = () => Fade(!SlotTicked(slot) ? NeutralFill() : AccentColor()),
        CornerRadius = 4f, PaddingX = 0f, PaddingY = 0f,
    }, Width: SelCheckBoxSize);

    private object? SlotIcon(int slot)
    {
        int i = _selOffset + slot;
        if (i >= SelFiltCount) { _selUv[slot] = default; return null; }
        int id = SelFiltIds[i];
        return _services.GameAssets.LoadBuffIcon(id, out _selUv[slot])
            ?? EffectPlaceholder(id, debuff: _activeTab == 0, SelIconSize, otherArt: false, ref _selUv[slot]);   // icon-less → placeholder
    }

    private string SlotName(int slot)
    {
        int i = _selOffset + slot;
        return i < SelFiltCount ? SelFiltNames[i] : string.Empty;
    }

    // "hidden" for a group the game hides; otherwise "×N" when same-name variants collapsed into this row (N > 1).
    private string SlotRightLabel(int slot)
    {
        if (SlotHidden(slot)) return _loc.T("tl.sel.hidden");
        var m = SlotMembers(slot);
        return m != null && m.Length > 1 ? _slotVarFmt[slot].Get(_loc.T("tl.group.variants"), m.Length) : string.Empty;
    }

    // ── hover (per pool slot) ─────────────────────────────────────────────────────────────────────────────────────
    // Keyed by the slot's LOGICAL row: when the slot is re-bound to another row (scroll, filter, tab), the flag resets
    // until the pointer re-enters, so a recycled slot never inherits the previous row's hover.
    private readonly bool[] _selSlotHover    = new bool[SettingsPoolSize];
    private readonly int[]  _selSlotHoverRow = new int[SettingsPoolSize];

    private void SetSelSlotHover(int slot, bool over)
    {
        _selSlotHover[slot] = over;
        _selSlotHoverRow[slot] = _selOffset + slot;
    }

    private bool SelSlotHovered(int slot)
    {
        if (_selSlotHoverRow[slot] != _selOffset + slot) { _selSlotHoverRow[slot] = _selOffset + slot; _selSlotHover[slot] = false; }
        return _selSlotHover[slot];
    }

    // ── click ─────────────────────────────────────────────────────────────────────────────────────────────────────
    // Toggle the whole name group. ON only when every member id is picked (a partial group reads OFF, so one tap picks
    // all of it, each as Always + all sources). OFF removes every member's pick (settings forgotten) and closes its
    // popover. Picks stay per-id, so the HUD's per-id display path is unchanged.
    // No re-sort on click (rows never jump under the cursor); the next tab switch / search re-sorts picked to the top.
    private void ToggleSlot(int slot)
    {
        int i = _selOffset + slot;
        if (i < 0 || i >= SelFiltCount) return;
        var members = SelFiltMembers[i];
        bool on = !GroupAllTracked(members, SelIsTracked);
        foreach (int id in members)
        {
            if (on) _selection.Pick(id, _activeTab == 0);
            else    _selection.Unpick(id, _activeTab == 0);
        }
        _selection.Save(_selCfg);
        _selVersion++;
        if (!on && ReferenceEquals(members, _popMembers)) ClosePickPopover();
        OnEffectToggled(members, SelFiltNames[i], on);   // Plugin.SelectWindow.Feedback.cs — row flash + footer line
    }
}
