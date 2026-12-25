using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// Effect-picker footer (StatInspector Plugin.Settings.Feedback.cs port): "N ticked", or for
/// <see cref="SelFooterNoteDurS"/> after an "Untick all" its result line. A row tick / untick has no flash or footer
/// echo any more — the row's pick chip appearing or going is the feedback (owner 2026-12-25). The footer's Caution
/// "Untick all" pill (recessed while nothing is ticked) swaps the footer for an inline confirm: bold "Untick all N
/// debuffs?" + a muted consequence line (worded per mode) + [Untick all] [Cancel]; unanswered, it falls back after
/// <see cref="SelConfirmDurS"/>. The confirm is taller than the footer: the flexible list above gives up the difference,
/// so the window never changes height (Plugin.SelectWindow.cs sizing note).
/// </summary>
public sealed partial class Plugin
{
    private const float SelFooterNoteDurS = 3.0f;
    private const float SelConfirmDurS    = 4.0f;
    // Pill label boxes = the longest label in any shipped locale (bold 13; id "Hapus centang" ≈ 92, fil "Kanselahin"
    // ≈ 69, ja "キャンセル" ≈ 65) + headroom, so a language switch never resizes a pill (house rule 10).
    private const float UntickPillLabelW = 96f;
    private const float SelCancelLabelW  = 72f;
    // Confirm block: bold question (one line, pinned 18) + consequence (≤ 2 plain lines, pinned 36: id / fil / ja run
    // past one line in 376 px) + the 28 px pill row, 4 px apart = 90.
    private const float ConfirmQuestionH    = 18f;
    private const float ConfirmConsequenceH = 36f;

    private string _selFooterNote = string.Empty;   // composed once per "Untick all" (not per refresh)
    private float  _selFooterNoteAt = float.NegativeInfinity;
    private float  _untickConfirmAt = -1f;          // ≥ 0 while the inline "Untick all" confirm is showing

    private bool UntickConfirming => _untickConfirmAt >= 0f;

    private readonly FmtCache _selFooterFmt  = new();
    private readonly FmtCache _selConfirmFmt = new();

    // ── footer ────────────────────────────────────────────────────────────────────────────────────────────────────
    private HudElement BuildSelectFooter() => new ConditionalElement(() => UntickConfirming,
        new ColumnElement(new HudElement[]
        {
            new TextElement(UntickQuestion, Color: () => TextColor(), NoWrap: true, FontSize: 13)
                { Bold = true, Ellipsize = true, Height = ConfirmQuestionH },
            new TextElement(UntickConsequence, Color: () => MutedText()) { MaxLines = 2, Height = ConfirmConsequenceH },
            new RowElement(new HudElement[]
            {
                new SpacerElement(0f),   // flexible: the pills sit at the right edge
                CautionButton(() => _loc.T("tl.sel.untickAll"), ConfirmUntickAll, UntickPillLabelW),
                NeutralButton(() => _loc.T("tl.sel.cancel"), CancelUntickAll, SelCancelLabelW),
            }, Gap: 8f),
        }, Gap: 4f),
        new RowElement(new HudElement[]
        {
            new CellElement(new TextElement(SelFooterText, Color: () => SelFooterNoteShowing() ? SuccessColor() : MutedText(),
                NoWrap: true) { Ellipsize = true }, Weight: 1f),
            CautionButton(() => _loc.T("tl.sel.untickAll"), BeginUntickAll, UntickPillLabelW,
                enabled: () => SelActiveTicked > 0),
        }, Gap: 8f))
    { Prebuild = true, PrebuildName = "tl.select.confirm" };

    private bool SelFooterNoteShowing() => _services.Framework.TimeNow - _selFooterNoteAt < SelFooterNoteDurS;

    private string SelFooterText() => SelFooterNoteShowing()
        ? _selFooterNote
        : _selFooterFmt.Get(_loc.T("tl.sel.footer"), SelActiveTicked);

    private string UntickQuestion() => _selConfirmFmt.Get(
        _loc.T(_activeTab == 0 ? "tl.sel.confirm.debuffs" : "tl.sel.confirm.buffs"), SelActiveTicked);

    // What the HUD does once nothing of this type is picked depends on its "Show all" switch: on → the automatic part
    // decides (no Always / Never exceptions left); off → it shows none of this type.
    private string UntickConsequence() => _loc.T(_activeTab == 0
        ? (_selection.ShowAllDebuffs ? "tl.sel.consequence.autoDebuffs" : "tl.sel.consequence.noneDebuffs")
        : (_selection.ShowAllBuffs   ? "tl.sel.consequence.autoBuffs"   : "tl.sel.consequence.noneBuffs"));

    // ── events ────────────────────────────────────────────────────────────────────────────────────────────────────
    private void BeginUntickAll()
    {
        if (SelActiveTicked == 0) return;
        _untickConfirmAt = _services.Framework.TimeNow;
    }

    private void CancelUntickAll() => _untickConfirmAt = -1f;

    // Clears the ACTIVE tab's whole selection (every id, so a partially ticked group is cleared too) and persists it
    // like a row toggle does. Re-applying the filter re-sorts the list (nothing floats as ticked any more).
    private void ConfirmUntickAll()
    {
        _untickConfirmAt = -1f;
        ClosePickPopover();   // its pick is gone
        bool debuffs = _activeTab == 0;
        _selection.ClearPicks(debuffs);
        _selection.Save(_selCfg);
        if (debuffs) ApplyDebuffTabFilter(_dtFilter);   // also bumps _selVersion → counts + row caches recompute
        else         ApplyBuffTabFilter(_btFilter);
        _selFooterNote = _loc.T(debuffs ? "tl.sel.feedback.clearedDebuffs" : "tl.sel.feedback.clearedBuffs");
        _selFooterNoteAt = _services.Framework.TimeNow;
    }

    // Per-frame (TickSettingsUi): an unanswered confirm falls back to the normal footer. One compare when idle.
    private void AdvanceUntickConfirm()
    {
        if (UntickConfirming && _services.Framework.TimeNow - _untickConfirmAt > SelConfirmDurS) _untickConfirmAt = -1f;
    }
}
