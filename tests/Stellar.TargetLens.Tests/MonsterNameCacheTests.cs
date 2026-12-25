using Xunit;

namespace Stellar.TargetLens.Tests;

// Nearby list name cache (perf fix 2026-12-26): each monster uuid resolves its name once, the "" nameless result is
// cached too, a scene change (local uuid change) drops everything, and the size is bounded.
public class MonsterNameCacheTests
{
    [Fact]
    public void Miss_ThenHit_IncludingEmptyName()
    {
        var c = new MonsterNameCache();
        c.SetScope(1);
        Assert.False(c.TryGet(100, out var n0));
        Assert.Equal("", n0);

        c.Set(100, "Goblin");
        c.Set(200, "");   // nameless helper — cached so it never re-resolves
        Assert.True(c.TryGet(100, out var n1));
        Assert.Equal("Goblin", n1);
        Assert.True(c.TryGet(200, out var n2));
        Assert.Equal("", n2);
    }

    [Fact]
    public void SameScope_Keeps_NewScope_Clears()
    {
        var c = new MonsterNameCache();
        c.SetScope(1);
        c.Set(100, "Goblin");
        c.SetScope(1);
        Assert.True(c.TryGet(100, out _));
        c.SetScope(2);   // scene change / relog → uuids are only unique per scene
        Assert.False(c.TryGet(100, out _));
        Assert.Equal(0, c.Count);
    }

    [Fact]
    public void Bounded_ClearsWhenFull()
    {
        var c = new MonsterNameCache();
        for (long i = 1; i <= MonsterNameCache.MaxEntries; i++) c.Set(i, "m");
        Assert.Equal(MonsterNameCache.MaxEntries, c.Count);
        c.Set(1, "again");   // overwrite an existing key never resets
        Assert.Equal(MonsterNameCache.MaxEntries, c.Count);
        c.Set(MonsterNameCache.MaxEntries + 1, "new");   // a new key past the cap → reset, then insert
        Assert.Equal(1, c.Count);
        Assert.True(c.TryGet(MonsterNameCache.MaxEntries + 1, out var n));
        Assert.Equal("new", n);
    }
}
