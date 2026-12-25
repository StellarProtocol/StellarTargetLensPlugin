using System.Collections.Generic;
using Xunit;

namespace Stellar.TargetLens.Tests;

// The PICK EFFECTS list's "Hidden" chip (owner 2026-12-25): Off lists no hidden group unless it is picked; On lists every
// group. Search applies on top; the picked → recommended → rest order still holds.
public class ListFilterTests
{
    // Groups: 1 normal, 2 hidden + picked, 3 hidden, 4 normal + picked, 5 hidden with one of two members picked.
    // Ids are outside the curated "recommended" set, so only picked-first sorting applies.
    private static readonly int[]    Ids     = { 1, 2, 3, 4, 5 };
    private static readonly string[] Names   = { "Alpha", "Bravo hidden", "Charlie hidden", "Delta", "Echo hidden" };
    private static readonly string[] Descs   = { "", "", "", "", "" };
    private static readonly int[][]  Members = { new[] { 1 }, new[] { 2 }, new[] { 3 }, new[] { 4 }, new[] { 5, 2 } };
    private static readonly bool[]   Hidden  = { false, true, true, false, true };
    private static readonly HashSet<int> Picked = new() { 2, 4 };

    private static int[] Run(string q, bool showHidden)
    {
        Plugin.SettingsFilterGroups(q, Ids, Names, Descs, Members, Hidden, Ids.Length, Picked.Contains, showHidden,
            out var ids, out _, out _, out var members, out var hidden, out int count);
        Assert.Equal(count, ids.Length);
        Assert.Equal(count, members.Length);
        for (int i = 0; i < count; i++) Assert.Equal(Hidden[System.Array.IndexOf(Ids, ids[i])], hidden[i]);   // tag carried
        return ids;
    }

    [Fact]
    public void Off_KeepsPickedHidden_DropsUnpickedHidden()
        => Assert.Equal(new[] { 2, 4, 1 }, Run("", showHidden: false));   // 3 and the half-picked 5 are gone

    [Fact]
    public void On_ListsEverything()
        => Assert.Equal(new[] { 2, 4, 1, 3, 5 }, Run("", showHidden: true));

    [Fact]
    public void Search_AppliesOnTopOfTheFilter()
    {
        Assert.Equal(new[] { 2 }, Run("hidden", showHidden: false));
        Assert.Equal(new[] { 2, 3, 5 }, Run("hidden", showHidden: true));
    }
}
