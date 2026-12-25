using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// The pick chip on a picked picker row + its popover (owner-approved Show-all model, 2026-12-25,
/// _scratch\prototypes\targetlens-showall-APPROVED.md).
///   Chip (fixed width, ellipsized): "Always" (all sources) · "Always · Me" · "Always · Me+Others" (the ON sources when
///   not all) · "Never" (red tint). Clicking it opens the popover anchored under it; clicking it again closes it.
///   Gear (every row, picked or not, 2026-12-25): opens the same popover. On an unpicked row no Show chip is on and
///   From is hidden; choosing Always or Never picks the whole group with that setting (From = all three).
///   Popover (title-bar-less GlassMenu, like the help tip): [EFFECT NAME (uppercase caption)] … [round ✕]
///     Show  [Always show] [Never]
///     From  [Me] [Others] [Monster]   — only while Always; on/off toggle chips (colour = state, no ✓ glyph); the last
///                                       one on can't be turned off
///     muted hint "At least one source stays on. Untick the row to remove it."
/// Every change writes all member ids of the row's name group, saves, and bumps _selVersion (row chip + counts recompute).
/// Per refresh: the chip label is a cached string per (flags, language) — 16 combinations, composed once each.
/// </summary>
public sealed partial class Plugin
{
    // Chip: 20 px tall so it sits inside the 26 px row tile; 136 wide → a 124 px label = "Always · Me+Others" in bold 12
    // (≈ 120 in en); longer combinations / locales ellipsize (house rule 10: fixed width, a state change never moves the row).
    private const float PickChipW    = 136f;
    private const float PickChipH    = 20f;
    private const float PickChipPadX = 6f;
    private const float PickNeverWashAlpha = 0.30f;   // Never: a red tint over the neutral chip fill

    // Popover: 340 wide → 316 inside the fixed 12 px window padding. Show row = label 64 + 6 + 2 × 120 + 4 = 314 (fil
    // "Hindi kailanman" ≈ 112 bold 13);
    // From row = label 64 + 6 + 3 × 76 + 2 × 4 = 306.
    private const float PopWidth     = 340f;
    private const float PopLabelW    = 64f;
    private const float PopShowChipW = 120f;
    private const float PopFromChipW = 76f;

    // Row gear: a round 22 px button around the 16 px pre-drawn glyph (CooldownBar's row gear).
    private const float RowGearSize  = 22f;
    private const int   RowGearGlyph = 16;

    private const int PickNeverBit = 8;   // the chip key: (int)EffectFrom | 8 for Never; -1 = not picked

    private IWindowControl _pickPopWindow = null!;   // registered in RegisterSelectWindow(); drained via _windows
    private int[]? _popMembers;                       // the open popover's name group (null = closed)
    private bool   _popDebuff;
    private string _popTitle = string.Empty;          // the effect name, UPPERCASE — composed once per open
    private WindowRect _popRect;
    private int _popRepositionTicks;
    private readonly HoverFlag _popCloseHover = new();

    private int PickKey(int baseId, bool debuff)
        => _selection.TryGetPick(baseId, debuff, out bool never, out var from) ? (int)from | (never ? PickNeverBit : 0) : -1;

    // ── chip label (cached per key + language) ───────────────────────────────────────────────────────────────────
    private readonly string?[] _pickLabels = new string?[16];
    private string? _pickLabelsLang;

    private string PickLabel(int key)
    {
        if (key < 0) return string.Empty;
        var always = _loc.T("tl.pick.always");
        if (!string.Equals(always, _pickLabelsLang, StringComparison.Ordinal))
        {
            Array.Clear(_pickLabels, 0, _pickLabels.Length);
            _pickLabelsLang = always;
        }
        return _pickLabels[key & 15] ??= ComposePickLabel(key, always);
    }

    // "Never" / "Always" / "Always · Me+Others" (the ON sources, in Me / Others / Monster order).
    private string ComposePickLabel(int key, string always)
    {
        if ((key & PickNeverBit) != 0) return _loc.T("tl.pick.never");
        var from = (EffectFrom)(key & (int)EffectFrom.All);
        if (from == EffectFrom.All || from == EffectFrom.None) return always;
        string parts = string.Empty;
        if ((from & EffectFrom.Me) != 0)      parts = _loc.T("tl.pick.me");
        if ((from & EffectFrom.Others) != 0)  parts = parts.Length > 0 ? parts + "+" + _loc.T("tl.pick.others") : _loc.T("tl.pick.others");
        if ((from & EffectFrom.Monster) != 0) parts = parts.Length > 0 ? parts + "+" + _loc.T("tl.pick.monster") : _loc.T("tl.pick.monster");
        return always + " · " + parts;
    }

    // ── the chip ─────────────────────────────────────────────────────────────────────────────────────────────────
    // A round 20 px chip: Bubble (fill + hover) → Bare Selectable (its own click target inside the row's — uGUI hands
    // the click to the innermost Button, so the row doesn't toggle) → Row[strut, bold 12 label, strut]. Neutral for
    // Always, red-tinted for Never; accent-tinted while ITS popover is open (like the help "?").
    private HudElement PickChip(int slot)
    {
        var hover = new HoverFlag();
        return new BubbleElement(new SelectableElement(
            new RowElement(new HudElement[]
            {
                new SpacerElement(PickChipPadX, PickChipH),
                DropBold(new TextElement(() => PickLabel(SlotPickKey(slot)), Color: () => PickChipText(slot),
                    Width: PickChipW - 2f * PickChipPadX, Align: TextAlign.Center, NoWrap: true, FontSize: 12)
                    { Bold = true, Ellipsize = true }),
                new SpacerElement(PickChipPadX, PickChipH),
            }, Gap: 0.01f, Justify: RowJustify.Center),
            OnClick: () => { })   // the real work is in OnClickWithRect (needs the chip's rect)
            {
                Bare = true,
                OnHover = over => hover.On = over,
                OnClickWithRect = r => TogglePickPopover(slot, r),
            })
        {
            FillColorFn = () => Fade(PickChipFill(slot, hover.On)),
            CornerRadius = RoundRadius(PickChipH), PaddingX = 0f, PaddingY = 0f, MaxWidth = PickChipW,
        };
    }

    private ColorRgba PickChipBase(int slot) => (SlotPickKey(slot) & PickNeverBit) != 0 && SlotPickKey(slot) >= 0
        ? Over(DangerColor() with { A = PickNeverWashAlpha }, NeutralFill())
        : NeutralFill();

    private ColorRgba PickChipFill(int slot, bool hovered)
    {
        var fill = PickChipBase(slot);
        if (PopOpenFor(slot)) fill = Over(AccentColor() with { A = 0.35f }, fill);
        return hovered ? HoverFill(fill) : fill;
    }

    private bool PopOpenFor(int slot)
        => _pickPopWindow.IsShown && _popMembers != null && ReferenceEquals(_popMembers, SlotMembers(slot));

    // ── the row gear ─────────────────────────────────────────────────────────────────────────────────────────────
    // Round 22 px icon-only gear at the end of EVERY row (CooldownBar's look + art, Resources\gear-16.png): clear at
    // rest, a soft MenuText @10 % wash on hover (accent-tinted while ITS popover is open); white PNG tinted muted → text.
    // Its own Bare Selectable inside the row's, like the chip, so a gear click never toggles the row's tick.
    private HudElement PickGearButton(int slot)
    {
        var hover = new HoverFlag();
        float pad = (RowGearSize - RowGearGlyph) / 2f;
        return new CellElement(new BubbleElement(new SelectableElement(new RowElement(new HudElement[]
            {
                new SpacerElement(pad, RowGearSize),
                new ImageElement(() => CachedPng("gear-16.png"), RowGearGlyph, RowGearGlyph)
                    { Tint = () => hover.On || PopOpenFor(slot) ? TextColor() : MutedText() },
                new SpacerElement(pad, RowGearSize),
            }, Gap: 0.01f, Justify: RowJustify.Center),
            OnClick: () => { })   // the real work is in OnClickWithRect (needs the gear's rect)
            {
                Bare = true,
                OnHover = over => hover.On = over,
                OnClickWithRect = r => TogglePickPopover(slot, r),
            })
        {
            FillColorFn = () => PopOpenFor(slot) ? Fade(AccentColor() with { A = 0.35f })
                              : hover.On         ? Fade(TextColor() with { A = HoverMix })
                              :                    Transparent,
            CornerRadius = RoundRadius(RowGearSize), PaddingX = 0f, PaddingY = 0f,
        }, Width: RowGearSize);
    }

    private ColorRgba PickChipText(int slot) => (SlotPickKey(slot) & PickNeverBit) != 0 && SlotPickKey(slot) >= 0
        ? EnsureContrast(DangerColor(), PickChipBase(slot), PillMinContrast)
        : NeutralText();

    // ── the popover window ───────────────────────────────────────────────────────────────────────────────────────
    private IWindowControl RegisterPickPopover() => _services.Windows.Register(new WindowRegistration(
        Spec: new WindowSpec(
            Id:          "targetlens.pick",
            Title:       _loc.T("tl.window.select"),
            DefaultRect: new WindowRect(930f, 260f, PopWidth, 0f),   // constant; every open re-anchors it; auto-fit height
            Category:    WindowCategory.Tools,
            Style:       WindowPanelStyle.GlassMenu)
        {
            TitleProvider = () => _loc.T("tl.window.select"),
            Draggable = true, Closable = true, StartVisible = false,
            ShowTitleBar = false,   // the header carries the title + a close; the whole frame is the drag handle
            ShouldRender = () => _services.ClientState.Phase == GamePhase.World
                                 && (_services.ClientState.UiState & GameUIState.Loading) == 0,
        },
        Root: BuildPickPopoverRoot(),
        OnClose: ClosePickPopover));

    private HudElement BuildPickPopoverRoot() => new ColumnElement(new HudElement[]
    {
        new RowElement(new HudElement[]
        {
            new CellElement(new TextElement(() => _popTitle, Color: () => TextColor(), NoWrap: true, FontSize: 12)
                { Bold = true, Ellipsize = true }, Weight: 1f),
            PickPopCloseButton(),
        }, Gap: 10f),
        new RowElement(new HudElement[]
        {
            PopLabel("tl.pick.show"),
            new RowElement(new HudElement[]
            {
                ChoiceChip("tl.pick.alwaysShow", PopAlways, () => SetPopNever(false), PopShowChipW),
                ChoiceChip("tl.pick.never",      PopNever,  () => SetPopNever(true),  PopShowChipW),
            }, Gap: ChoiceChipGap),
        }, Gap: 6f),
        // From: only while Always (a Never pick ignores its sources; an unpicked row has no sources yet).
        new ConditionalElement(PopAlways, new RowElement(new HudElement[]
        {
            PopLabel("tl.pick.from"),
            new RowElement(new HudElement[]
            {
                PopFromChip("tl.pick.me",      EffectFrom.Me),
                PopFromChip("tl.pick.others",  EffectFrom.Others),
                PopFromChip("tl.pick.monster", EffectFrom.Monster),
            }, Gap: ChoiceChipGap),
        }, Gap: 6f)) { Prebuild = true },
        new TextElement(() => _loc.T("tl.pick.hint"), Color: () => MutedText()),
    }, Gap: 8f);

    private HudElement PopLabel(string key) => new CellElement(
        new TextElement(() => _loc.T(key), Color: () => TextColor(), NoWrap: true) { Ellipsize = true }, Width: PopLabelW);

    // On/off toggle chip: on = the bold accent "on" look, off = muted on the Tile — the colour IS the state (no ✓).
    private HudElement PopFromChip(string key, EffectFrom source)
    {
        Func<string> label = () => _loc.T(key);
        return StateChip(label, label, () => (PopFrom() & source) != 0, () => TogglePopFrom(source), PopFromChipW, null);
    }

    // Round 24 px ✕ (plain text — a bold ✕ can draw blank), the help tip's close.
    private HudElement PickPopCloseButton() => new BubbleElement(new SelectableElement(new RowElement(new HudElement[]
        {
            new SpacerElement(0f, HelpSize),
            new TextElement(() => "✕", Color: () => _popCloseHover.On ? TextColor() : MutedText(), Width: HelpSize,
                Align: TextAlign.Center, NoWrap: true),
        }, Gap: 0.01f, Justify: RowJustify.Center),
        OnClick: ClosePickPopover) { Bare = true, OnHover = over => _popCloseHover.On = over })
    {
        FillColorFn = () => _popCloseHover.On ? Fade(Over(TextColor() with { A = HoverMix }, PanelColor())) : Transparent,
        CornerRadius = RoundRadius(HelpSize), PaddingX = 0f, PaddingY = 0f,
    };

    // ── state (all reads are one dictionary lookup on the group's first member) ──────────────────────────────────
    private bool PopNever()
        => _popMembers != null && _selection.TryGetPick(_popMembers[0], _popDebuff, out bool never, out _) && never;

    // Picked and not Never. An unpicked row (opened from its gear) is neither Always nor Never: no Show chip is on.
    private bool PopAlways()
        => _popMembers != null && _selection.TryGetPick(_popMembers[0], _popDebuff, out bool never, out _) && !never;

    private EffectFrom PopFrom()
        => _popMembers != null && _selection.TryGetPick(_popMembers[0], _popDebuff, out _, out var from) ? from : EffectFrom.None;

    // From an unpicked (or partly picked) row this PICKS the whole group with that Show setting — every unpicked member
    // gets a fresh pick (Always, all three sources) first, then the Never flag is applied to all of them.
    private void SetPopNever(bool never)
    {
        var m = _popMembers;
        if (m == null) return;
        bool allPicked = GroupAllTracked(m, id => _selection.IsPicked(id, _popDebuff));
        if (allPicked && PopNever() == never) return;
        foreach (int id in m)
        {
            if (!_selection.IsPicked(id, _popDebuff)) _selection.Pick(id, _popDebuff);
            _selection.SetNever(id, _popDebuff, never);
        }
        _selection.Save(_selCfg);
        _selVersion++;
    }

    // At least one source stays on: turning off the last one is refused (the chip just stays on).
    private void TogglePopFrom(EffectFrom source)
    {
        var m = _popMembers;
        if (m == null) return;
        var from = PopFrom();
        bool on = (from & source) == 0;
        if (!on && (from & ~source) == EffectFrom.None) return;
        foreach (int id in m) _selection.SetFrom(id, _popDebuff, source, on);
        _selection.Save(_selCfg);
        _selVersion++;
    }

    // ── open / close ─────────────────────────────────────────────────────────────────────────────────────────────
    // Opened from a row's chip or gear. Re-clicking the same group's chip / gear closes it; another row re-targets it.
    // Anchored under the clicked button, right-aligned to it.
    private void TogglePickPopover(int slot, WindowRect r)
    {
        var m = SlotMembers(slot);
        if (m == null) return;   // the gear opens it on unpicked rows too
        if (_pickPopWindow.IsShown && ReferenceEquals(m, _popMembers)) { ClosePickPopover(); return; }
        _popMembers = m;
        _popDebuff = _activeTab == 0;
        _popTitle = SlotName(slot).ToUpperInvariant();
        // OnClickWithRect reports SCREEN PIXELS; SetRect takes CANVAS units (WindowBuilder-Patterns, click-to-open tip).
        var fw = _services.Framework;
        float k = fw.ScreenWidth > 0 && fw.CanvasWidth > 1f ? (float)fw.CanvasWidth / fw.ScreenWidth : 1f;
        r = new WindowRect(r.X * k, r.Y * k, r.Width * k, r.Height * k);
        float canvasH = fw.CanvasHeight > 1f ? fw.CanvasHeight : fw.ScreenHeight;
        float x = MathF.Max(10f, r.X + r.Width - PopWidth);
        float y = MathF.Min(r.Y + r.Height + 4f, canvasH - 40f);
        _popRect = new WindowRect(x, y, PopWidth, 0f);
        _pickPopWindow.SetVisible(true);
        _pickPopWindow.SetRect(_popRect);
        // Re-targeting from another chip: the popover is already visible (no remount → no fresh stacking position), so
        // front it explicitly — CLAUDE.md Rule 5 exception, same as the help tip.
        _pickPopWindow.BringToFront();
        _pickPopWindow.MarkDirty();
        // The first-ever open mounts the window and applies DefaultRect AFTER this SetRect → re-apply for a few ticks.
        _popRepositionTicks = 4;
    }

    private void ClosePickPopover()
    {
        _popRepositionTicks = 0;
        _popMembers = null;
        if (_pickPopWindow != null && _pickPopWindow.IsShown) _pickPopWindow.SetVisible(false);
    }

    // TickSettingsUi: re-assert the popover position while the reposition window is open (one compare when idle).
    private void PickPopRepositionTick()
    {
        if (_popRepositionTicks <= 0) return;
        _popRepositionTicks--;
        if (_pickPopWindow.IsShown) _pickPopWindow.SetRect(_popRect);
    }
}
