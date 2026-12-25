using System.Collections.Generic;
using Stellar.Abstractions.Services;

namespace Stellar.TargetLens.Tests;

// In-memory IConfigSection (CooldownBar tests' TestConfig). Saves are counted so a test can pin "saved once".
internal sealed class TestConfig : IConfigSection
{
    public readonly Dictionary<string, object?> Store = new();
    public int Saves;
    public T? Get<T>(string key, T? defaultValue) => Store.TryGetValue(key, out var v) && v is T t ? t : defaultValue;
    public void Set<T>(string key, T value) => Store[key] = value;
    public void Save() => Saves++;
    public void SaveQuiet() => Saves++;
    public void RemoveByPrefix(string prefix)
    {
        foreach (var k in new List<string>(Store.Keys)) if (k.StartsWith(prefix, System.StringComparison.Ordinal)) Store.Remove(k);
    }
}
