using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// The Item settings window's state + actions (owner-approved restyle 2026-12-25: CooldownBar's Item window, which
/// replaces the old borderless Show / From popover; UI: Plugin.Item.Window.cs). It edits ONE picker row — a debuff or
/// buff name group (every member id gets the same settings). Opened from a row's where-chip or gear, centred on the
/// Select Effects window and in front (house OpenCentred); another row's chip / gear re-targets an open window (fronted
/// again — the CLAUDE.md Rule 5 exception for re-opening a visible child from its parent).
/// An unpicked row can be opened too: choosing Always or Never picks the whole group with that choice (From = all three).
/// The group reads "picked" the way its ROW does — only when EVERY member is (GroupAllTracked): in-game 2026-12-25 a
/// partly picked group (an old per-id pick of its first member) read members[0] alone and showed settings its row didn't.
/// Every change writes all member ids, saves, and bumps _selVersion (row chip + counts recompute).
/// </summary>
public sealed partial class Plugin
{
    private IWindowControl _itemWin = null!;   // registered in RegisterSelectWindow(); drained via _windows
    private CentreBurst? _itemCentre;

    private bool   _itemDebuff;
    private int    _itemId;                     // the row's representative id (its icon + the sub line's id)
    private int[]  _itemMembers = Array.Empty<int>();
    private string _itemName = string.Empty;
    private UvRect _itemUv;

    private void OpenItemFromSlot(int slot)
    {
        int i = _selOffset + slot;
        if (i < 0 || i >= SelFiltCount) return;
        OpenItem(_activeTab == 0, SelFiltIds[i], SelFiltMembers[i], SelFiltNames[i]);
    }

    private void OpenItem(bool debuff, int id, int[] members, string name)
    {
        _itemDebuff = debuff; _itemId = id; _itemMembers = members; _itemName = name;
        _itemPickedVer = -1;
        _itemEscHeld = true;   // the click that opened it isn't an Esc, but a held Esc must lift before it closes us
        _itemWin.SetVisible(true);
        _itemWin.BringToFront();   // house OpenCentred: always front (already visible → re-target, Rule 5 exception)
        _itemWin.MarkDirty();
        (_itemCentre ??= new CentreBurst(_itemWin, () => _selectWindow, _services.Framework, ItemWindowH)).Start();
    }

    private void CloseItemWindow()
    {
        _itemCentre?.Stop();
        if (string.Equals(_helpBodyKey, ItemShowHelpKey, StringComparison.Ordinal)) CloseHelp();   // its "?" tip
        if (_itemWin != null && _itemWin.IsShown) _itemWin.SetVisible(false);
    }

    // ── Esc closes it (TickSettingsUi → here; one compare while closed) ──────────────────────────────────────────
    // The framework's own Esc only defocuses a field (no callback to the plugin), so the key is read here — the
    // CooldownBar profile-edit recipe. The plugin tick is throttled, so this is a held-state edge: a tap shorter than
    // one tick can be missed (✕ / Done always work).
    private bool _itemEscHeld;

    private void TickItemWindow()
    {
        if (_itemWin == null || !_itemWin.IsShown) return;
        bool esc = UnityEngine.Input.GetKey(UnityEngine.KeyCode.Escape);
        if (esc && !_itemEscHeld) CloseItemWindow();
        _itemEscHeld = esc;
    }

    // ── state (one dictionary lookup on the group's first member, behind a cached whole-group check) ──────────────
    private int  _itemPickedVer = -1;
    private bool _itemPicked;

    private bool ItemPicked
    {
        get
        {
            if (_itemPickedVer == _selVersion) return _itemPicked;
            _itemPickedVer = _selVersion;
            _itemPicked = _itemMembers.Length > 0 && GroupAllTracked(_itemMembers, PickedFn(_itemDebuff));
            return _itemPicked;
        }
    }

    private bool ItemNever
        => ItemPicked && _selection.TryGetPick(_itemMembers[0], _itemDebuff, out bool never, out _) && never;

    // Picked and not Never. An unpicked row is neither Always nor Never: no Show pill is on.
    private bool ItemAlways
        => ItemPicked && _selection.TryGetPick(_itemMembers[0], _itemDebuff, out bool never, out _) && !never;

    // The saved sources (shown even while recessed on a Never row, so the panel still says what's stored).
    private EffectFrom ItemFrom
        => ItemPicked && _selection.TryGetPick(_itemMembers[0], _itemDebuff, out _, out var from) ? from : EffectFrom.None;

    // ── actions ───────────────────────────────────────────────────────────────────────────────────────────────────
    // From an unpicked (or partly picked) row this PICKS the whole group with that Show setting — every member gets a
    // fresh pick (Always, all three sources — replacing a stray old per-id pick, like a row tick does), then the Never
    // flag is applied to all of them.
    private void SetItemNever(bool never)
    {
        var m = _itemMembers;
        if (m.Length == 0) return;
        bool allPicked = ItemPicked;
        if (allPicked && ItemNever == never) return;
        foreach (int id in m)
        {
            if (!allPicked) _selection.Pick(id, _itemDebuff);
            _selection.SetNever(id, _itemDebuff, never);
        }
        _selection.Save(_selCfg);
        _selVersion++;
    }

    // At least one source stays on: turning off the last one is refused (the pill just stays on). Only while Always —
    // the pills are recessed otherwise, and this guard backs that up.
    private void ToggleItemFrom(EffectFrom source)
    {
        if (!ItemAlways) return;
        var from = ItemFrom;
        bool on = (from & source) == 0;
        if (!on && (from & ~source) == EffectFrom.None) return;
        foreach (int id in _itemMembers) _selection.SetFrom(id, _itemDebuff, source, on);
        _selection.Save(_selCfg);
        _selVersion++;
    }

    // "Remove from list": unpicks every member (its settings are forgotten), like an untick of the row, then closes.
    private void RemoveItem()
    {
        if (!ItemPicked) return;
        foreach (int id in _itemMembers) _selection.Unpick(id, _itemDebuff);
        _selection.Save(_selCfg);
        _selVersion++;
        CloseItemWindow();
    }

    // ── header ────────────────────────────────────────────────────────────────────────────────────────────────────
    // The list row's icon resolution: the game's buff icon, else the framework placeholder for an icon-less effect.
    private object? ItemIcon()
        => _services.GameAssets.LoadBuffIcon(_itemId, out _itemUv)
           ?? EffectPlaceholder(_itemId, _itemDebuff, ItemIconSize, otherArt: false, ref _itemUv);

    // "Debuff · id 32201 · group of 6" — recomposed only when the row, the language or the template changes.
    private string? _itemSubTpl, _itemSubKind;
    private int _itemSubId = -1, _itemSubN = -1;
    private string _itemSub = string.Empty;

    private string ItemSub()
    {
        string kind = _loc.T(_itemDebuff ? "tl.kind.debuff" : "tl.kind.buff");
        int n = _itemMembers.Length;
        string tpl = _loc.T(n > 1 ? "tl.item.subGroup" : "tl.item.sub");
        if (!ReferenceEquals(tpl, _itemSubTpl) || !ReferenceEquals(kind, _itemSubKind) || _itemId != _itemSubId || n != _itemSubN)
        {
            _itemSubTpl = tpl; _itemSubKind = kind; _itemSubId = _itemId; _itemSubN = n;
            try { _itemSub = string.Format(System.Globalization.CultureInfo.CurrentCulture, tpl, kind, _itemId, n); }
            catch (FormatException) { _itemSub = tpl; }
        }
        return _itemSub;
    }
}
