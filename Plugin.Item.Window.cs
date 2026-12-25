using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens;

/// <summary>
/// The Item settings window, house style — CooldownBar's Item window (owner-approved 2026-12-25). A fixed-size 420 px
/// GlassMenu child of Select Effects:
///   header: [40 px effect icon] [bold name / muted "Debuff · id 32201 · group of 6"]
///   SHOW: [Always show] [Never] … [?]
///   FROM (hint "who applied it"): [Me] [Others] [Monster] + muted "At least one stays on." — ALWAYS present (fixed
///         window size); its pills are RECESSED (rule 22) while Show = Never or the row is unpicked
///   footer: … [Remove from list] (neutral; recessed when the row isn't picked) [Done] (primary)
/// Pills are the house 24 px StateChips (CooldownBar's SHOW ON pills), so a choice never moves anything.
/// </summary>
public sealed partial class Plugin
{
    private const float ItemWindowW = 420f;
    // Title bar 32 + padding 24 + header 42 + SHOW ≈64 (caption, the 24 px pill row with its "?") + FROM ≈88 (caption,
    // the pill row, the 18 px note) + footer 28 + 3 gaps of 10 = 308, +4 spare so a taller caption face never squeezes.
    private const float ItemWindowH = 312f;
    private const float ItemIconSize = 36f;
    private const float ItemShowW   = 120f;   // Always show / Never (fil "Hindi kailanman" ≈ 112 bold 13)
    private const float ItemFromW   = 96f;    // Me / Others / Monster (ja "モンスター" ≈ 70 bold 13)
    private const float ItemNoteH   = 18f;
    private const float ItemRemoveW = 120f;   // "Remove from list" (fil "Alisin sa listahan" ≈ 118 bold 13)
    private const float ItemDoneW   = 72f;
    private const string ItemShowHelpKey = "tl.help.itemShow";

    private IWindowControl RegisterItemWindow() => _services.Windows.Register(new WindowRegistration(
        new WindowSpec(
            Id:          "targetlens.item",
            Title:       _loc.T("tl.item.title"),
            DefaultRect: new WindowRect(930f, 260f, ItemWindowW, ItemWindowH),   // constant; every open centres it
            Category:    WindowCategory.Tools,
            Style:       WindowPanelStyle.GlassMenu)
        {
            TitleProvider = () => _loc.T("tl.item.title"),
            StartVisible = false, Closable = true, Draggable = true, FixedHeight = true,
            ShouldRender = () => _services.ClientState.Phase == GamePhase.World
                                 && (_services.ClientState.UiState & GameUIState.Loading) == 0,
        },
        BuildItemRoot(),
        OnClose: CloseItemWindow));

    private HudElement BuildItemRoot() => new ColumnElement(new HudElement[]
    {
        ItemHeader(),
        SectionPanel(() => _loc.T("tl.pick.show"), () => string.Empty, null, new HudElement[]
        {
            new RowElement(new HudElement[]
            {
                ChoiceChip("tl.pick.alwaysShow", () => ItemAlways, () => SetItemNever(false), ItemShowW),
                ChoiceChip("tl.pick.never",      () => ItemNever,  () => SetItemNever(true),  ItemShowW),
                new SpacerElement(0f),   // flexible: the "?" lands on the panel's right edge
                HelpDot("tl.pick.show", ItemShowHelpKey, "tl.item.title"),
            }, Gap: 4f),
        }),
        SectionPanel(() => _loc.T("tl.pick.from"), () => _loc.T("tl.item.fromHint"), null, new HudElement[]
        {
            new RowElement(new HudElement[]
            {
                ItemFromChip("tl.pick.me",      EffectFrom.Me),
                ItemFromChip("tl.pick.others",  EffectFrom.Others),
                ItemFromChip("tl.pick.monster", EffectFrom.Monster),
            }, Gap: 4f),
            new TextElement(() => _loc.T("tl.item.fromNote"), Color: () => MutedText(), NoWrap: true)
                { Ellipsize = true, Height = ItemNoteH },
        }),
        new RowElement(new HudElement[]
        {
            new SpacerElement(0f),   // flexible: the pills sit at the right edge
            NeutralButton(() => _loc.T("tl.item.remove"), RemoveItem, ItemRemoveW, () => ItemPicked),
            PrimaryButton(() => _loc.T("tl.item.done"), CloseItemWindow, ItemDoneW),
        }, Gap: 8f),
    }, Gap: SettingsGap);

    // [40 px icon on a Tile box] [bold name / muted sub line], one line each (ellipsized) so the header never changes height.
    private HudElement ItemHeader() => new RowElement(new HudElement[]
    {
        new CellElement(new BubbleElement(new RowElement(new HudElement[]
            {
                new GameTextureElement(ItemIcon, (int)ItemIconSize, (int)ItemIconSize, () => _itemUv) { CornerRadius = 5 },
            }, Gap: 0.01f, Justify: RowJustify.Center))
        {
            FillColorFn = () => Fade(TileColor()), CornerRadius = MathF.Round(ToolIconSize * 0.22f), PaddingX = 2f, PaddingY = 2f,
        }, Width: ToolIconSize),
        new CellElement(new ColumnElement(new HudElement[]
        {
            new TextElement(() => _itemName, Color: () => TextColor(), Emphasis: true, NoWrap: true) { Ellipsize = true },
            new TextElement(ItemSub, Color: () => MutedText(), NoWrap: true) { Ellipsize = true },
        }, Gap: 2f), Weight: 1f),
    }, Gap: 10f);

    // On/off toggle pill per source: on = the bold accent "on" look, off = muted on the Tile — the colour IS the state.
    // Recessed (rule 22) unless the row shows Always; it still shows what's saved.
    private HudElement ItemFromChip(string key, EffectFrom source)
    {
        Func<string> label = () => _loc.T(key);
        return StateChip(label, label, () => (ItemFrom & source) != 0, () => ToggleItemFrom(source), ItemFromW,
            () => ItemAlways);
    }
}
