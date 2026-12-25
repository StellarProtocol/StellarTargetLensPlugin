using Xunit;

namespace Stellar.TargetLens.Tests;

// The approved visibility table (targetlens-showall-APPROVED.md "Visibility rules").
public class VisibilityModelTests
{
    private const int Id = 501706;
    private static readonly EffectSource[] Sources = { EffectSource.Mine, EffectSource.Other, EffectSource.MonsterOrUnknown };

    [Fact]
    public void NewModel_Defaults_ShowAllOn_HiddenOff_FromAllOn_HidePermanentOff()
    {
        var s = new TargetEffectSelection();
        Assert.True(s.ShowAllDebuffs); Assert.True(s.ShowAllBuffs);
        Assert.False(s.ShowHiddenDebuffs); Assert.False(s.ShowHiddenBuffs);
        Assert.True(s.AutoMine); Assert.True(s.AutoOthers); Assert.True(s.AutoMonster);
        Assert.False(s.HidePermanent);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Picked_Always_SourceOn_ShowsRegardlessOfGlobalFilters(bool debuff)
    {
        var s = new TargetEffectSelection
        {
            ShowAllDebuffs = false, ShowAllBuffs = false, AutoMine = false, AutoOthers = false, AutoMonster = false,
            HidePermanent = true,
        };
        s.Pick(Id, debuff);
        foreach (var src in Sources)
            Assert.True(s.ShouldShow(Id, debuff, src, hidden: true, permanent: true));
    }

    [Fact]
    public void Picked_Always_SourceOffInOwnFrom_Hidden()
    {
        var s = new TargetEffectSelection();
        s.Pick(Id, true);
        Assert.True(s.SetFrom(Id, true, EffectFrom.Others, false));
        Assert.True(s.SetFrom(Id, true, EffectFrom.Monster, false));
        Assert.True(s.ShouldShow(Id, true, EffectSource.Mine, false, false));
        Assert.False(s.ShouldShow(Id, true, EffectSource.Other, false, false));
        Assert.False(s.ShouldShow(Id, true, EffectSource.MonsterOrUnknown, false, false));
    }

    [Fact]
    public void Picked_Never_HiddenEvenWithShowAllOn()
    {
        var s = new TargetEffectSelection { ShowAllDebuffs = true, ShowHiddenDebuffs = true };
        s.Pick(Id, true);
        s.SetNever(Id, true, true);
        foreach (var src in Sources) Assert.False(s.ShouldShow(Id, true, src, false, false));
    }

    [Fact]
    public void NotPicked_ShowAllOn_PassesGlobalFrom_HidePermanent_AndTypeShowHidden()
    {
        var s = new TargetEffectSelection { AutoOthers = false, HidePermanent = true, ShowHiddenBuffs = false, ShowHiddenDebuffs = true };
        Assert.True(s.ShouldShow(1, false, EffectSource.Mine, false, false));
        Assert.False(s.ShouldShow(1, false, EffectSource.Other, false, false));      // global FROM off
        Assert.False(s.ShouldShow(1, false, EffectSource.Mine, false, true));        // permanent hidden
        Assert.False(s.ShouldShow(1, false, EffectSource.Mine, true, false));        // buffs: Show hidden off
        Assert.True(s.ShouldShow(1, true, EffectSource.Mine, true, false));          // debuffs: Show hidden on
    }

    [Fact]
    public void NotPicked_ShowAllOff_NeverShown()
    {
        var s = new TargetEffectSelection { ShowAllBuffs = false };
        foreach (var src in Sources) Assert.False(s.ShouldShow(1, false, src, false, false));
        Assert.True(s.ShouldShow(1, true, EffectSource.Mine, false, false));         // the other type is independent
    }

    [Fact]
    public void Types_AreIndependent_ForPicks()
    {
        var s = new TargetEffectSelection();
        s.Pick(Id, true);
        s.SetNever(Id, true, true);
        Assert.False(s.ShouldShow(Id, true, EffectSource.Mine, false, false));
        Assert.True(s.ShouldShow(Id, false, EffectSource.Mine, false, false));       // same id as a buff: not picked
    }

    [Fact]
    public void From_LastSourceCannotBeTurnedOff()
    {
        var s = new TargetEffectSelection();
        s.Pick(Id, false);
        Assert.True(s.SetFrom(Id, false, EffectFrom.Me, false));
        Assert.True(s.SetFrom(Id, false, EffectFrom.Others, false));
        Assert.False(s.SetFrom(Id, false, EffectFrom.Monster, false));               // refused
        Assert.True(s.TryGetPick(Id, false, out _, out var from));
        Assert.Equal(EffectFrom.Monster, from);
    }

    [Fact]
    public void Unpick_ForgetsSettings_RepickIsAlwaysAllSources()
    {
        var s = new TargetEffectSelection();
        s.Pick(Id, true);
        s.SetNever(Id, true, true);
        s.SetFrom(Id, true, EffectFrom.Me, false);
        s.Unpick(Id, true);
        Assert.False(s.IsPicked(Id, true));
        s.Pick(Id, true);
        Assert.True(s.TryGetPick(Id, true, out bool never, out var from));
        Assert.False(never);
        Assert.Equal(EffectFrom.All, from);
    }

    [Fact]
    public void NeedsFullList_And_HiddenFlag()
    {
        var s = new TargetEffectSelection();                     // Show all on, Show hidden off, no picks
        Assert.False(s.NeedsFullList);
        s.Pick(Id, true);                                         // an Always pick may be a hidden effect
        Assert.True(s.NeedsFullList);
        Assert.True(s.NeedsHiddenFlag);
        s.SetNever(Id, true, true);                               // Never picks need nothing extra
        Assert.False(s.NeedsFullList);
        s.ClearPicks(true);
        s.ShowHiddenBuffs = true;
        Assert.True(s.NeedsFullList);
        Assert.True(s.NeedsHiddenFlag);                           // debuffs still filter their hidden ones
        s.ShowHiddenDebuffs = true;
        Assert.False(s.NeedsHiddenFlag);
    }

    [Fact]
    public void CountPicks_SplitsAlwaysAndNever()
    {
        var s = new TargetEffectSelection();
        s.Pick(1, false); s.Pick(2, false); s.Pick(3, false);
        s.SetNever(2, false, true);
        s.CountPicks(false, out int always, out int never);
        Assert.Equal(2, always); Assert.Equal(1, never);
        Assert.Equal(3, s.PickCount(false));
        Assert.Equal(0, s.PickCount(true));
    }

    // The Settings status counts NAME GROUPS (as the picker lists them), not ids: 27 picked ids in 12 groups read 12.
    [Fact]
    public void CountPickGroups_CountsGroupsNotIds()
    {
        var s = new TargetEffectSelection();
        var scratch = new System.Collections.Generic.Dictionary<string, bool>();
        // Debuffs: 9 groups of 3 ids each = 27 ids.
        for (int g = 0; g < 9; g++) for (int k = 0; k < 3; k++) s.Pick(1000 + g * 10 + k, true);
        // Buffs: 3 groups (2 + 2 + 1 ids), one of them Never.
        foreach (int id in new[] { 2000, 2001, 2010, 2011, 2020 }) s.Pick(id, false);
        s.SetNever(2020, false, true);
        string Key(int id, bool debuff) => "G" + (id / 10);

        s.CountPickGroups(true, Key, scratch, out int da, out int dn);
        Assert.Equal(9, da); Assert.Equal(0, dn);
        Assert.Equal(27, s.PickCount(true));                      // the raw id count the old status showed
        s.CountPickGroups(false, Key, scratch, out int ba, out int bn);
        Assert.Equal(2, ba); Assert.Equal(1, bn);
    }

    [Fact]
    public void CountPickGroups_SkipsUnlistedIds_AndMixedGroupReadsAlways()
    {
        var s = new TargetEffectSelection();
        var scratch = new System.Collections.Generic.Dictionary<string, bool>();
        s.Pick(1, false); s.Pick(2, false); s.Pick(3, false); s.Pick(99, false);
        s.SetNever(1, false, true);                               // group "A" = {1 Never, 2 Always} → Always
        s.SetNever(3, false, true);                               // group "B" = {3 Never} → Never
        string? Key(int id, bool debuff) => id switch { 1 or 2 => "A", 3 => "B", _ => null };   // 99: no table row

        s.CountPickGroups(false, Key, scratch, out int always, out int never);
        Assert.Equal(1, always); Assert.Equal(1, never);
        s.CountPickGroups(true, Key, scratch, out always, out never);   // scratch is reused (cleared)
        Assert.Equal(0, always); Assert.Equal(0, never);
    }

    [Fact]
    public void SaveLoad_RoundTrips_PicksAndSwitches()
    {
        var sel = new TestConfig(); var set = new TestConfig();
        var s = TargetEffectSelection.Load(sel, set);
        s.ShowAllBuffs = false; s.ShowHiddenDebuffs = true;
        s.Pick(10, true); s.SetFrom(10, true, EffectFrom.Others, false);
        s.Pick(20, false); s.SetNever(20, false, true);
        s.Save(sel);
        var r = TargetEffectSelection.Load(sel, set);
        Assert.False(r.ShowAllBuffs); Assert.True(r.ShowAllDebuffs); Assert.True(r.ShowHiddenDebuffs);
        Assert.True(r.TryGetPick(10, true, out bool n10, out var f10));
        Assert.False(n10); Assert.Equal(EffectFrom.Me | EffectFrom.Monster, f10);
        Assert.True(r.TryGetPick(20, false, out bool n20, out _));
        Assert.True(n20);
        Assert.True(r.HasAlwaysPicks);
    }
}
