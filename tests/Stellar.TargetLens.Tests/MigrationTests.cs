using Xunit;

namespace Stellar.TargetLens.Tests;

// One-time v2 migration (targetlens-showall-APPROVED.md "Defaults & migration").
public class MigrationTests
{
    private static readonly EffectSource[] Sources = { EffectSource.Mine, EffectSource.Other, EffectSource.MonsterOrUnknown };

    [Fact]
    public void NewInstall_GetsNewDefaults_AndHidePermanentOffWritten()
    {
        var sel = new TestConfig(); var set = new TestConfig();
        var s = TargetEffectSelection.Load(sel, set);
        Assert.True(s.ShowAllDebuffs); Assert.True(s.ShowAllBuffs);
        Assert.False(s.ShowHiddenDebuffs); Assert.False(s.ShowHiddenBuffs);
        Assert.True(s.AutoMine); Assert.True(s.AutoOthers); Assert.True(s.AutoMonster);
        Assert.False(s.HidePermanent);
        Assert.Equal(0, s.PickCount(true) + s.PickCount(false));
        Assert.Equal(TargetEffectSelection.ModelVersion, sel.Get(TargetEffectSelection.KeyVersion, 0));
        Assert.Equal(false, set.Store["hide_permanent"]);
    }

    [Fact]
    public void Migration_RunsOnce_AndNeverTouchesOldKeys()
    {
        var sel = new TestConfig(); var set = new TestConfig();
        sel.Set("mode.debuffs", 0); sel.Set("track.debuffs", new[] { 5, 6 });
        sel.Set("mode.buffs", 1);   sel.Set("track.buffs", new[] { 7 });
        set.Set("show_hidden", false);
        var oldTrackD = sel.Store["track.debuffs"]; var oldTrackB = sel.Store["track.buffs"];
        var s = TargetEffectSelection.Load(sel, set);

        Assert.Same(oldTrackD, sel.Store["track.debuffs"]);
        Assert.Same(oldTrackB, sel.Store["track.buffs"]);
        Assert.Equal(0, sel.Store["mode.debuffs"]); Assert.Equal(1, sel.Store["mode.buffs"]);
        Assert.Equal(false, set.Store["show_hidden"]);
        Assert.False(set.Store.ContainsKey("hide_permanent"));    // existing player: absent key keeps meaning ON
        Assert.True(s.HidePermanent);

        // A second load must not migrate again: edits made after the first migration survive.
        s.Unpick(5, true);
        s.Save(sel);
        var again = TargetEffectSelection.Load(sel, set);
        Assert.False(again.IsPicked(5, true));
        Assert.True(again.IsPicked(6, true));
    }

    [Fact]
    public void ExistingPlayer_DetectedBySettingsKeyAlone()
    {
        var sel = new TestConfig(); var set = new TestConfig();
        set.Set("list_scale", 1.4f);                               // never opened the picker, never touched filters
        var s = TargetEffectSelection.Load(sel, set);
        Assert.True(s.ShowHiddenDebuffs); Assert.True(s.ShowHiddenBuffs);   // old show_hidden default ON
        Assert.True(s.HidePermanent);                                        // old hide_permanent default ON
        Assert.True(s.ShowAllDebuffs); Assert.True(s.ShowAllBuffs);          // old default mode = All-except
    }

    [Fact]
    public void OnlyTicked_AllGlobalFromOff_TicksBecomeNever()
    {
        var sel = new TestConfig(); var set = new TestConfig();
        sel.Set("mode.buffs", 0); sel.Set("track.buffs", new[] { 9 });
        set.Set("show_mine", false); set.Set("show_others", false); set.Set("show_monster", false);
        var s = TargetEffectSelection.Load(sel, set);
        Assert.True(s.TryGetPick(9, false, out bool never, out var from));
        Assert.True(never);
        Assert.Equal(EffectFrom.All, from);
        foreach (var src in Sources) Assert.False(s.ShouldShow(9, false, src, false, false));
    }

    // The old (≤ 2.0.x) decision for one effect, as TargetBuffTracker applied it: the game list read (full only with
    // Show hidden), Hide permanent, the global FROM filter, then the tab's mode against the ticked set.
    private static bool Old(bool onlyTicked, bool ticked, bool mine, bool others, bool monster, bool hidePerm,
        bool showHidden, EffectSource src, bool hidden, bool permanent)
    {
        if (hidden && !showHidden) return false;
        if (permanent && hidePerm) return false;
        bool keep = src switch { EffectSource.Mine => mine, EffectSource.MonsterOrUnknown => monster, _ => others };
        if (!keep) return false;
        return onlyTicked ? ticked : !ticked;
    }

    // Every combination of old settings × effect state: the migrated model must decide exactly like the old one.
    // Only exception (the approved rules: a picked Always effect shows "hidden or not, regardless of Hide permanent"):
    // an Only-ticked tick that was hidden by the old Show hidden OFF / Hide permanent ON now shows.
    [Fact]
    public void MigratedScreen_MatchesOldScreen()
    {
        const int Ticked = 100, Other = 200;
        bool[] tf = { false, true };
        int mismatches = 0, documented = 0;
        foreach (bool onlyTicked in tf)
        foreach (bool mine in tf) foreach (bool others in tf) foreach (bool monster in tf)
        foreach (bool hidePerm in tf) foreach (bool showHidden in tf)
        {
            var sel = new TestConfig(); var set = new TestConfig();
            sel.Set("mode.debuffs", onlyTicked ? 0 : 1); sel.Set("track.debuffs", new[] { Ticked });
            set.Set("show_mine", mine); set.Set("show_others", others); set.Set("show_monster", monster);
            set.Set("hide_permanent", hidePerm); set.Set("show_hidden", showHidden);
            var s = TargetEffectSelection.Load(sel, set);

            foreach (int id in new[] { Ticked, Other })
            foreach (var src in Sources) foreach (bool hidden in tf) foreach (bool permanent in tf)
            {
                bool old = Old(onlyTicked, id == Ticked, mine, others, monster, hidePerm, showHidden, src, hidden, permanent);
                bool now = s.ShouldShow(id, true, src, hidden, permanent);
                if (old == now) continue;
                bool isDocumented = onlyTicked && id == Ticked && now
                                    && ((hidden && !showHidden) || (permanent && hidePerm));
                if (isDocumented) documented++; else mismatches++;
            }
        }
        Assert.Equal(0, mismatches);
        Assert.True(documented > 0);   // the exception exists and is only the documented one
    }
}
