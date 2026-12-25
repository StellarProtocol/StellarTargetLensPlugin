using System;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

// Effect name / description resolution shared by EVERY surface (List rows, effect tooltip, Select Effects picker), so
// they all show the SAME label — and the same one as CooldownBar (EffectText.ResolveLabel). The translated fallback text
// comes from the framework's shared game-text table (IPluginServices.GameText, fw ≥2.33), which replaced TargetLens's
// own 8.6 MB BuffTable.json (issue #8).
//
// Order (Buff-Tracking.md "LIVE readback 2026-12-25"): the game's live BuffTableBase.Name is already in the CLIENT's
// language (SEA = English, JP client = Japanese), so it must WIN — putting the English game-text name first showed
// English on the JP client while the game's own UI shows Japanese. A hidden buff's live Name is EMPTY at runtime (the
// 气刃突刺计数 filler exists only in extracted tables), and only those fall through to the English (design) name.
//
// Ready (raised once per handler on the main thread, also when subscribed after the load) invalidates what was
// resolved early: the Select Effects table (names are its grouping keys) and the List window's per-slot name cache.
// The tooltip resolves on each open, so it picks the names up by itself.
public sealed partial class Plugin
{
    private void InitGameText()
    {
        try { _services.GameText.Ready += OnGameTextReady; }
        catch (Exception ex) { _services.Log.Warning($"[TargetLens] GameText unavailable: {ex.Message}"); }
    }

    private void DisposeGameText()
    {
        try { _services.GameText.Ready -= OnGameTextReady; } catch { }
    }

    private void OnGameTextReady()
    {
        _buffTabLoaded = false;                                  // Select Effects: regroup with the real names on next use
        _selVersion++;
        Array.Clear(_blNameRow, 0, _blNameRow.Length);           // List window: re-resolve each slot's name
    }

    // Label: manual override (EffectOverrides) → the game's live name (client language) unless empty / the unnamed
    // filler → the framework chain (English name → English design name) → "Buff <id>". Called on a cache miss / once per
    // table row only (never per frame); allocates only on the "Buff <id>" fallback.
    private string ResolveEffectLabel(int baseId, string? gameName)
    {
        if (EffectOverrides.TryGetValue(baseId, out var ov) && !string.IsNullOrEmpty(ov.Name)) return ov.Name;
        var gt = _services.GameText;
        if (!string.IsNullOrEmpty(gameName) && !gt.IsPlaceholderName(gameName)) return gameName!;
        // Up to fw 2.42 ResolveDisplayName's last resort is the raw game name EVEN when it is the filler (a row its table
        // lacks, e.g. a Season-4-only hidden buff), so re-check the result; 2.43+ answers "Buff <id>" itself.
        string label = gt.ResolveDisplayName(GameTextKind.Buff, baseId, gameName, out _) ?? "";
        return label.Length == 0 || gt.IsPlaceholderName(label) ? "Buff " + baseId : label;
    }

    // Description: the game's own description (client language) wins when present; else the English description /
    // design note; the unnamed filler (hidden rows carry it as Desc in extracted data) counts as "not present".
    private string ResolveEffectDescription(int baseId, string? gameDesc)
    {
        var gt = _services.GameText;
        if (!string.IsNullOrEmpty(gameDesc) && !gt.IsPlaceholderName(gameDesc)) return gameDesc!;
        var d = gt.GetDescription(GameTextKind.Buff, baseId);
        return string.IsNullOrEmpty(d) || gt.IsPlaceholderName(d) ? "" : d!;
    }
}
