using System;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

namespace Stellar.TargetLens;

/// <summary>
/// Reads a live entity's display name off its <c>AttrName</c> attribute (<c>EAttrType</c> = 1). Used by the threat
/// table's player-name ladder (<c>TargetInfoTracker.Threat.cs</c>) — real names off the live entity.
///
/// Technique (the proven one, KB Threat-Aggro-Tracking.md): <c>ZEntity.GetLuaAttr(1)</c> returns the opaque
/// <c>IAttr</c> wrapper → native <c>get_Value</c> invoke on its pointer → <c>Il2CppStringToManaged</c>.
/// <c>GetAttr&lt;T&gt;</c> has no <c>string</c> instantiation on this build. ⚠️ Do NOT close <c>GetAttr&lt;T&gt;</c>
/// over <c>typeof(object)</c>: System.Object has no IL2CPP class pointer → it always threw and, behind the framework's
/// native fast-path stub, killed the game with an AccessViolation.
///
/// NOT a monster-name source: the S4 Illusion-Shroud Denvel boss (empty MonsterTable Name) has a null AttrName in-game
/// (2026-12-25) — monsters use the ModelID sibling instead (<see cref="MonsterModelName"/>).
/// Fully guarded: any miss returns "".
/// </summary>
internal static class EntityAttrName
{
    private const int AttrNameId = 1;   // EAttrType.AttrName

    // GetLuaAttr(int) resolved once off the first entity's runtime type (every caller passes a ZEntity).
    private static bool        _getLuaAttrResolved;
    private static MethodInfo? _miGetLuaAttr;

    // Reused Invoke args — the arg is never written back, so one boxed array serves every call (no per-read alloc).
    private static readonly object[] _args = { AttrNameId };

    // get_Value method pointer, cached against the wrapper's class pointer (the string-attr wrapper class is stable;
    // re-resolved only if a different class ever shows up).
    private static IntPtr _getValueClass;
    private static IntPtr _getValueMethod;

    public static string Read(object ent)
    {
        try
        {
            if (!ResolveGetLuaAttr(ent)) return "";
            object? iattr;
            try { iattr = _miGetLuaAttr!.Invoke(ent, _args); } catch { return ""; }
            if (iattr is not Il2CppObjectBase b) return "";

            IntPtr ptr = IL2CPP.Il2CppObjectBaseToPtr(b);
            if (ptr == IntPtr.Zero) return "";

            IntPtr klass = IL2CPP.il2cpp_object_get_class(ptr);
            if (klass == IntPtr.Zero) return "";
            if (klass != _getValueClass)
            {
                IntPtr method = IntPtr.Zero;
                for (IntPtr k = klass; k != IntPtr.Zero; k = IL2CPP.il2cpp_class_get_parent(k))
                {
                    method = IL2CPP.il2cpp_class_get_method_from_name(k, "get_Value", 0);
                    if (method != IntPtr.Zero) break;
                }
                if (method == IntPtr.Zero) return "";
                _getValueClass = klass; _getValueMethod = method;
            }

            IntPtr exc = IntPtr.Zero, res;
            unsafe { res = IL2CPP.il2cpp_runtime_invoke(_getValueMethod, ptr, (void**)null, ref exc); }
            if (exc != IntPtr.Zero || res == IntPtr.Zero) return "";
            return IL2CPP.Il2CppStringToManaged(res) ?? "";
        }
        catch { return ""; }
    }

    // Resolve ZEntity.GetLuaAttr(int) once. Walks the entity's runtime type + base types for the public instance
    // method named GetLuaAttr whose single parameter is System.Int32 (skips the enum-typed overloads).
    private static bool ResolveGetLuaAttr(object ent)
    {
        if (_getLuaAttrResolved) return _miGetLuaAttr != null;
        _getLuaAttrResolved = true;
        try
        {
            for (var t = ent.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != "GetLuaAttr") continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType == typeof(int)) { _miGetLuaAttr = m; break; }
                }
                if (_miGetLuaAttr != null) break;
            }
        }
        catch { _miGetLuaAttr = null; }
        return _miGetLuaAttr != null;
    }
}
