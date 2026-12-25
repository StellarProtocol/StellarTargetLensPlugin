using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// The where-chip and the gear of a picker row — CooldownBar's (Plugin.Settings.Where.cs), owner-approved 2026-12-25.
/// Only picked rows carry a chip:
///   "Always" (all sources) · "Always · Me" · "Always · Me+Others" (the ON sources when not all) — accent tint ·
///   "Never" — red tint.
/// Clicking the chip or the gear (every row, picked or not) opens the Item settings window (Plugin.Item*.cs). Both are
/// nested Bare selectables (the icon pattern: uGUI hands the click to the innermost Button), so their click doesn't toggle
/// the row. The gear is a pre-drawn white PNG (the game font lacks "⚙"), tinted.
/// The chip's state is cached per slot with the picked state (Plugin.SelectWindow.Rows.cs BindSlot), and its label per
/// (flags, language) — 16 combinations, composed once each — so its Funcs are O(1) and allocation-free.
/// </summary>
public sealed partial class Plugin
{
    // 120×20 (CooldownBar's is 104: "Always · Me+Others" regular 11 ≈ 100 needs the extra room; longer combinations /
    // locales ellipsize — house rule 10: fixed width, a state change never moves the row).
    private const float WhereChipW   = 120f;
    private const float WhereChipH   = 20f;
    private const float RowGearSize  = 22f;
    private const int   RowGearGlyph = 16;

    private const int PickNeverBit = 8;   // the chip key: (int)EffectFrom | 8 for Never; -1 = not picked

    private readonly HoverFlag[] _slotChipHover = NewHoverFlags(SettingsPoolSize);
    private readonly HoverFlag[] _slotGearHover = NewHoverFlags(SettingsPoolSize);

    private static HoverFlag[] NewHoverFlags(int n)
    {
        var a = new HoverFlag[n];
        for (int i = 0; i < n; i++) a[i] = new HoverFlag();
        return a;
    }

    private int PickKey(int baseId, bool debuff)
        => _selection.TryGetPick(baseId, debuff, out bool never, out var from) ? (int)from | (never ? PickNeverBit : 0) : -1;

    private bool SlotNever(int slot) { int k = SlotPickKey(slot); return k >= 0 && (k & PickNeverBit) != 0; }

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
    // The chip's own wash laid OVER the row's (picked) wash, so an accent chip never vanishes on a tinted row.
    private ColorRgba WhereTone(int slot) => SlotNever(slot) ? DangerColor() : AccentColor();

    private ColorRgba WhereFill(int slot)
    {
        var row = Over(SelKindColor with { A = RowWashAlpha }, TileColor());
        var f = Over(WhereTone(slot) with { A = AccentWashAlpha }, row);
        return _slotChipHover[slot].On ? HoverFill(f) : f;
    }

    private ColorRgba WhereLabel(int slot) => EnsureContrast(WhereTone(slot), WhereFill(slot), SolidMinContrast);

    // Right-aligned 120×20 chip; regular 11 via the TMP face (RichEmoji) so "Always · Me+Others" fits. One element with
    // a live label + fill: the state change never rebuilds or resizes it.
    private HudElement WhereChipCell(int slot)
    {
        var hover = _slotChipHover[slot];
        var chip = new BubbleElement(new SelectableElement(
            new RowElement(new HudElement[]
            {
                new SpacerElement(0f, WhereChipH),
                new TextElement(() => PickLabel(SlotPickKey(slot)), Color: () => WhereLabel(slot), Width: WhereChipW - 8f,
                    Align: TextAlign.Center, NoWrap: true, FontSize: 11) { RichEmoji = true, Ellipsize = true },
            }, Gap: 0.01f, Justify: RowJustify.Center),
            OnClick: () => OpenItemFromSlot(slot)) { Bare = true, OnHover = over => hover.On = over })
        {
            FillColorFn = () => Fade(WhereFill(slot)),
            CornerRadius = RoundRadius(WhereChipH), PaddingX = 4f, PaddingY = 0f, MaxWidth = WhereChipW,
        };
        return new ConditionalElement(() => SlotTicked(slot), chip) { Prebuild = true };
    }

    // ── the row gear ─────────────────────────────────────────────────────────────────────────────────────────────
    // Round 22 px icon-only gear (Resources\gear-16.png, CooldownBar's art): clear at rest, a soft MenuText @10 % wash on
    // hover; white PNG tinted muted → text.
    private HudElement GearButtonSmall(int slot)
    {
        var hover = _slotGearHover[slot];
        float pad = (RowGearSize - RowGearGlyph) / 2f;
        return new CellElement(new BubbleElement(new SelectableElement(new RowElement(new HudElement[]
            {
                new SpacerElement(pad, RowGearSize),
                new ImageElement(() => CachedPng("gear-16.png"), RowGearGlyph, RowGearGlyph)
                    { Tint = () => hover.On ? TextColor() : MutedText() },
                new SpacerElement(pad, RowGearSize),
            }, Gap: 0.01f, Justify: RowJustify.Center),
            OnClick: () => OpenItemFromSlot(slot)) { Bare = true, OnHover = over => hover.On = over })
        {
            FillColorFn = () => hover.On ? Fade(TextColor() with { A = HoverMix }) : Transparent,
            CornerRadius = RoundRadius(RowGearSize), PaddingX = 0f, PaddingY = 0f,
        }, Width: RowGearSize);
    }
}
