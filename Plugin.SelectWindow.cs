using System;
using System.Globalization;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// The effect picker ("Target Effects"), house style (Stellar Design Language; user-approved prototype
/// <c>_scratch\prototypes\targetlens-select-effects.html</c>, 2026-11-12, reworked for the owner-approved Show-all model
/// 2026-12-25 — no SHOW mode panel any more; restyled the same day to CooldownBar's ALWAYS SHOW panel, owner-approved).
/// A fixed-size 520 px GlassMenu window:
///   ToolHeader: [40 px accent tile, white star] [bold "Target Effects" / muted "N debuffs · M buffs picked"]
///   PICK EFFECTS panel (hint "picked items · N"): [Debuffs n] [Buffs n] tabs tinted by type (debuff red, buff green) ·
///   search + ✕ · the virtual list (or "No … match") · footer
/// Rows (26 px tiles; the whole row picks / unpicks the group): Plugin.SelectWindow.Rows.cs. Where-chip + gear:
/// Plugin.SelectWindow.Where.cs; they open the Item settings window (Show Always / Never, From Me / Others / Monster):
/// Plugin.Item*.cs. Footer, "Untick all" + its inline confirm: Plugin.SelectWindow.Feedback.cs. Table load + grouping +
/// filter: Plugin.SelectWindow.Tables.cs.
/// Opening (centred on Settings, fronted): Plugin.Settings.Open.cs. Help popover ("?"): Plugin.Settings.Help.cs.
/// Tables load lazily the first time the window is SHOWN (game tables may not be ready at plugin init). A toggle writes
/// the config at once; the target HUD reflects it on its next rebuild (via TargetBuffTracker.Selection).
/// </summary>
public sealed partial class Plugin
{
    // Window: 520 wide (420 before the pick chip column: its 136 px of fixed row content would have left the name
    // ≈ 70 px — house rule R18, widen rather than cram; the name kept ≈ 166, ≈ 138 since the 22 px row gear + gap,
    // 2026-12-25). FIXED height (WindowSpec.FixedHeight), so
    // nothing it shows — search results, the empty note,
    // the Untick-all confirm, feedback — can grow or shrink it (house rule 14). Height = title bar 32 + body padding
    // 2×12 + header ≈42 + list panel (padding 16 + tab chips 24 + search 28 + 3 gaps of 6 ≈ 86, plus the list and the
    // footer) + 1 gap of 10 = 194 + list + footer. Normal footer 28 → the list gets ≈330 (11 rows; the SHOW mode panel
    // of the old Include/Exclude model gave its ≈74 px to the list);
    // the confirm block (≈90) takes 62 px of that → ≈268 (9 rows). +24 since the panel got its own PICK EFFECTS caption
    // row above the tabs (CooldownBar's ALWAYS SHOW look), so the list keeps its 11 rows. The list viewport is FLEXIBLE (no
    // VirtualListElement.FixedHeight): its base height is 6 rows and it takes the column's spare height, so the
    // footer ↔ confirm swap moves the list's bottom edge, never the window's — and the content never runs taller than
    // the window (which would squeeze text too, WindowBuilder-Patterns "Fixed-height windows").
    private const float SelectWindowWidth  = 520f;
    private const float SelectWindowHeight = 576f;
    private static readonly float SelectListBaseH = ListHeight(6);   // 166
    private const float SelectGap          = 10f;   // between header / panels (the prototype's 10)
    private const float SelectPanelGap     = 6f;    // inside a panel
    // Body 496 (520 − 2×12) − panel padding 2×10 = 476 inside a panel; the search field takes it minus the ✕ and a 6 px
    // gap. Fixed: InputElement.Width wins over the row layout.
    private const float SelectInnerW       = SelectWindowWidth - 24f - 20f;
    private const float SelectSearchW      = SelectInnerW - IconButtonSize - HiddenChipW - 2f * SelectPanelGap;   // 346
    // Tab chips "Debuffs 12" (CooldownBar's kind chips): name + count as ONE unit centred in the fixed chip (owner
    // 2026-12-25: was left-aligned); the count sits in a min-width slot sized for 2 digits (regular 14 ≈ 8 px a digit), so
    // the name doesn't shift when the count goes 9 → 10 (3+ digits widen the slot). Both tabs the same width; en / fil
    // "Debuffs" ≈ 52 bold 13 + 4 + 18 = 74 fits.
    private const float TabChipW           = 107f;
    private const float TabCountSlotW      = 18f;
    // "Hidden" list-filter chip right of the search's ✕: 28 px (the search row's height), wide enough for id
    // "Tersembunyi" (≈ 80 bold 13). The search field gives up its width.
    private const float HiddenChipW        = 90f;

    // Loaded/assigned in the ctor (see Plugin.cs): the dedicated "select" config section + the persisted selection.
    private IConfigSection        _selCfg    = null!;
    private TargetEffectSelection _selection = null!;
    private IWindowControl        _selectWindow = null!;   // registered in RegisterSelectWindow(); drained via _windows

    private int _activeTab = 0;   // 0 = Debuffs, 1 = Buffs

    private void RegisterSelectWindow()
    {
        _selectWindow = _services.Windows.Register(new WindowRegistration(
            Spec: new WindowSpec(
                Id:          "targetlens.select",
                Title:       _loc.T("tl.window.select"),
                DefaultRect: new WindowRect(900f, 120f, SelectWindowWidth, SelectWindowHeight),   // constant; opens centred
                Category:    WindowCategory.Tools,
                Style:       WindowPanelStyle.GlassMenu)
            {
                TitleProvider = () => _loc.T("tl.window.select"),   // live-localized; Title stays the fallback
                StartVisible = false, Closable = true, Draggable = true,
                FixedHeight  = true,   // the height is DefaultRect.Height, never the content's (see the sizing note above)
                // Gameplay tool: draw only while in-world, and hide during loading screens.
                ShouldRender = () => _services.ClientState.Phase == GamePhase.World
                                     && (_services.ClientState.UiState & GameUIState.Loading) == 0,
                // Framework pre-build (fw 2.30.0): the 14-row tile pool is built at the title screen and filled
                // off-screen once in the world, so the first open is a re-show. The value lambdas only read plugin
                // fields (+ _loc); the table load itself waits for a real show (SelListCount), so the fill never runs
                // the BuffTable reflection walk behind the player's back.
                Prebuild = true,
            },
            Root:    BuildSelectRoot(),
            OnClose: CloseSelectEffects));
        _windows.Add(_selectWindow);   // Dispose already loops _windows and Remove()s each
        _itemWin = RegisterItemWindow();   // the rows' Item settings window (Plugin.Item.Window.cs)
        _windows.Add(_itemWin);
    }

    // Built ONCE; every Func re-pulls live state on the framework's capped refresh.
    private HudElement BuildSelectRoot() => new ColumnElement(new HudElement[]
    {
        ToolHeader("star-24.png", () => _loc.T("tl.window.select"), SelectStatus),
        BuildSelectListSection(),
    }, Gap: SelectGap);

    // The PICK EFFECTS panel — CooldownBar's ALWAYS SHOW panel: caption + "picked items · N", the type tabs, the search,
    // the list (or the no-match note), then the footer.
    private HudElement BuildSelectListSection()
    {
        var tabs = new RowElement(new HudElement[] { TabChip(0), TabChip(1) }, Gap: 4f);

        var search = new RowElement(new HudElement[]
        {
            // One field for both tabs: Get returns the ACTIVE tab's filter, so a tab switch re-seeds it with that tab's
            // own search; typing filters the active tab only.
            new InputElement(() => _activeTab == 0 ? _dtFilter : _btFilter, SetSelectFilter, SelectSearchW,
                OnChange: SetSelectFilter)
            {
                SingleLine  = true,   // one fixed 28 px line: a long paste scrolls sideways instead of growing the panel
                Placeholder = () => _loc.T(_activeTab == 0 ? "tl.sel.search.debuffs" : "tl.sel.search.buffs"),
            },
            ClearButton(() => SetSelectFilter(string.Empty)),
            HiddenFilterChip(),
        }, Gap: SelectPanelGap);

        var pool = new HudElement[SettingsPoolSize];
        for (int i = 0; i < SettingsPoolSize; i++) pool[i] = ListSlot(BuildEffectTile(i));   // Plugin.SelectWindow.Rows.cs
        var list = new VirtualListElement(SelListCount, ListRowPitch, pool, f => _selOffset = f, Height: SelectListBaseH)
        {
            ResetScroll = ConsumeSelScrollReset,
        };

        // Search with no matches: a centred muted note in the same (flexible) list area.
        var empty = new ColumnElement(new HudElement[]
        {
            new SpacerElement(0f, SelectListBaseH / 2f + 20f),
            new TextElement(SelectEmptyText, Color: () => MutedText(), Align: TextAlign.Center, NoWrap: true)
                { Ellipsize = true },
        }, Gap: 0.01f);

        return SectionPanel(() => _loc.T("tl.sel.pickCaption"), SelectListHint, null, new HudElement[]
        {
            tabs,
            search,
            new ConditionalElement(SelectShowsEmpty, empty, list, Fill: true),
            BuildSelectFooter(),   // Plugin.SelectWindow.Feedback.cs
        });
    }

    // One tab chip "Debuffs 12" — CooldownBar's kind chip: on = the TYPE's colour (debuff red / buff green) bold on its
    // 22 % wash, off = muted on the Tile; the ticked count is regular weight in both. Two complete chips in one fixed
    // cell, swapped by a Conditional (bold can't toggle live), sharing one hover flag — switching never moves anything.
    // Layout: a chip-wide Cell around a CENTRED Row [Cell(name), Cell(count slot)]. Both Row children MUST be plain,
    // content-sized CellElements: DropBold and the count slot are Columns, and a Column in a Row reports itself growable,
    // so it swallows the Row's spare width and Justify.Center has nothing left to centre (in game 2026-12-25, 06e0c39:
    // inactive tabs sat left, the active one read "Debuffs ····· 9" — WindowBuilder-Patterns "DropBold / any Column in a
    // centred Row steals the spare width"). A Cell with no Width / Weight is content-sized and never grows.
    private HudElement TabChip(int tab)
    {
        var hover = new HoverFlag();
        string key = tab == 0 ? "tl.select.tab.debuffs" : "tl.select.tab.buffs";
        var kind = tab == 0 ? DebuffCol : BuffCol;
        ColorRgba OnFill() => Over(kind with { A = AccentWashAlpha }, PanelColor());
        ColorRgba OnText() => EnsureContrast(kind, OnFill(), SolidMinContrast);
        string Label() => _loc.T(key);
        string Count() => TabTickedText(tab);
        void Pick() => SwitchSelectTab(tab);
        HudElement Inner(bool on) => new CellElement(new RowElement(new HudElement[]
        {
            new CellElement(on
                ? DropBold(new TextElement(Label, Color: () => OnText(), NoWrap: true, FontSize: 13) { Bold = true })
                : new TextElement(Label, Color: () => MutedText(), NoWrap: true)),
            CountSlot(Count, () => on ? Mix(OnText(), OnFill(), 0.2f) : MutedText(), TabCountSlotW),
        }, Gap: 4f, Justify: RowJustify.Center), Width: TabChipW);
        return new CellElement(new ConditionalElement(() => _activeTab == tab,
            ChipShell(Inner(true), OnFill, hover, Pick, TabChipW, () => true),
            ChipShell(Inner(false), TileColor, hover, Pick, TabChipW, () => true)), Width: TabChipW);
    }

    // A left-aligned count in a MIN-width slot: a fixed-width zero-height strut over the text, so the column is never
    // narrower than `minW` but a longer count widens it (a fixed Cell would clip / spill it). The plain Cell around the
    // Column makes it content-sized: a bare Column in a Row is growable and would stretch across the chip.
    private static HudElement CountSlot(Func<string> count, Func<ColorRgba> color, float minW) => new CellElement(
        new ColumnElement(new HudElement[]
        {
            new SpacerElement(minW, 0.01f),
            new TextElement(count, Color: () => color(), NoWrap: true),
        }, Gap: 0.01f));

    // ── "Hidden" list filter (owner 2026-12-25) ───────────────────────────────────────────────────────────────────
    // Off (default, for everyone) = hidden effects are listed only when picked; On = everything. It filters only which
    // rows the picker lists — never the HUD, the picks or the counts. Saved in the plugin's "settings" section.
    private const string ListShowHiddenKey = "picker_show_hidden";
    private bool _listShowHidden;   // loaded in the ctor (Plugin.cs)

    // On = green bold on the green wash (the house On/Off chip's On), Off = muted on the Tile; "Hidden" in both states.
    private HudElement HiddenFilterChip()
    {
        var hover = new HoverFlag();
        ColorRgba OnFill() => Over(SuccessColor() with { A = AccentWashAlpha }, PanelColor());
        Func<string> label = () => _loc.T("tl.sel.hiddenFilter");
        void Click() => SetListShowHidden(!_listShowHidden);
        return new CellElement(new ConditionalElement(() => _listShowHidden,
            ChipShell(DropBold(new TextElement(label, Color: () => EnsureContrast(SuccessColor(), OnFill(), SolidMinContrast),
                    Width: HiddenChipW, Align: TextAlign.Center, NoWrap: true, FontSize: 13) { Bold = true, Ellipsize = true }),
                OnFill, hover, Click, HiddenChipW, () => true, SelectRowH),
            ChipShell(new TextElement(label, Color: () => MutedText(),
                    Width: HiddenChipW, Align: TextAlign.Center, NoWrap: true) { Ellipsize = true },
                TileColor, hover, Click, HiddenChipW, () => true, SelectRowH)), Width: HiddenChipW);
    }

    private const float SelectRowH = 28f;   // the search field / ✕ height

    // Saved at once. The active tab re-filters now (scroll back to the top); the other re-filters on its next switch.
    private void SetListShowHidden(bool on)
    {
        if (_listShowHidden == on) return;
        _listShowHidden = on;
        _cfg.Set(ListShowHiddenKey, on);
        _cfg.Save();
        ReapplySelectFilter();
    }

    private void SwitchSelectTab(int tab)
    {
        if (_activeTab == tab) return;
        _activeTab = tab;
        CancelUntickAll();
        EnsureBuffTabLoaded();
        ReapplySelectFilter();
    }

    // Re-apply the active tab's filter (keeps its search): re-sorts so ticked rows float to the top, rebinds every row
    // (_selVersion) and scrolls the list back to the top (_selScrollReset). Tab switch, the Hidden chip, and every open
    // (Plugin.Settings.Open.cs — the list kept its scroll while hidden and reopened mid-list).
    private void ReapplySelectFilter()
    {
        if (_activeTab == 0) ApplyDebuffTabFilter(_dtFilter);
        else                 ApplyBuffTabFilter(_btFilter);
    }

    private void SetSelectFilter(string s)
    {
        s ??= string.Empty;
        if (string.Equals(s, _activeTab == 0 ? _dtFilter : _btFilter, StringComparison.Ordinal)) return;
        if (_activeTab == 0) ApplyDebuffTabFilter(s);
        else                 ApplyBuffTabFilter(s);
    }

    // The list's Count func. Loads the tables on the first refresh the window is really SHOWN (not during the hidden
    // pre-build fill); a failed load (tables not ready yet) retries on the next refresh while the window stays open.
    private int SelListCount()
    {
        if (!_buffTabLoaded && _selectWindow != null && _selectWindow.IsShown) EnsureBuffTabLoaded();
        return SelFiltCount;
    }

    private bool ConsumeSelScrollReset()
    {
        if (!_selScrollReset) return false;
        _selScrollReset = false;
        return true;
    }

    // Close (title-bar ✕): stop the open-centring burst, drop a pending confirm, and close the Item settings window.
    private void CloseSelectEffects()
    {
        _selectWindow.SetVisible(false);
        _selectCentre?.Stop();
        CancelUntickAll();
        CloseItemWindow();
    }

    // ── live text (each composed only when its inputs change) ─────────────────────────────────────────────────────
    private readonly FmtCache _selStatusFmt = new();
    private readonly FmtCache _selHintFmt   = new();   // picked items · N
    private readonly FmtCache[] _tabCountFmt = { new(), new() };

    // Header status (the ONE status builder): ticked GROUPS per tab — "ticked" reads right in both modes.
    private string SelectStatus()
    {
        EnsureTickCounts();
        return _selStatusFmt.Get(_loc.T("tl.sel.status"), _dtTicked, _btTicked);
    }

    private string TabTickedText(int tab)
    {
        EnsureTickCounts();
        return _tabCountFmt[tab].Get("{0}", tab == 0 ? _dtTicked : _btTicked);
    }

    // "picked items · 12" — the picked groups of both tabs.
    private string SelectListHint()
    {
        EnsureTickCounts();
        return _selHintFmt.Get(_loc.T("tl.sel.pickedHint"), _dtTicked + _btTicked);
    }

    private bool SelectShowsEmpty() => SelFiltCount == 0 && !string.IsNullOrWhiteSpace(SelFilter);

    // "No debuffs match “q”" — rebuilt only when the query, the tab or the language changes.
    private string? _emptyTpl, _emptyQ;
    private string _emptyText = string.Empty;

    private string SelectEmptyText()
    {
        var tpl = _loc.T(_activeTab == 0 ? "tl.sel.empty.debuffs" : "tl.sel.empty.buffs");
        var q = SelFilter;
        if (!string.Equals(tpl, _emptyTpl, StringComparison.Ordinal) || !string.Equals(q, _emptyQ, StringComparison.Ordinal))
        {
            _emptyTpl = tpl; _emptyQ = q;
            try { _emptyText = string.Format(CultureInfo.CurrentCulture, tpl, q.Trim()); }
            catch (FormatException) { _emptyText = tpl; }
        }
        return _emptyText;
    }
}
