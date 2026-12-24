using System;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

namespace Stellar.TargetLens;

/// <summary>
/// Reads a live entity's display name off its <c>AttrName</c> attribute (<c>EAttrType</c> = 1) — the name the game's
/// own UI prefers (<c>dmg_loop_item.lua</c> refreshLab reads AttrName FIRST, the MonsterTable name only as fallback).
/// Shared by <see cref="TargetInfoTracker"/> (threat-row player names + the target HUD name) and
/// <see cref="NearbyMonsterTracker"/> (Nearby list rows). Needed for monsters whose MonsterTable row has an EMPTY
/// Name — e.g. the S4 "Illusion-Shroud" Denvel / Void Denvel boss variants (MonsterTable 1708 / 1709): the server
/// sets AttrName for them, so without this read they showed "(unknown)" and vanished from Nearby.
///
/// Technique (the proven one, KB Threat-Aggro-Tracking.md): <c>ZEntity.GetLuaAttr(1)</c> returns the opaque
/// <c>IAttr</c> wrapper → native <c>get_Value</c> invoke on its pointer → <c>Il2CppStringToManaged</c>.
/// <c>GetAttr&lt;T&gt;</c> has no <c>string</c> instantiation on this build. ⚠️ Do NOT close <c>GetAttr&lt;T&gt;</c>
/// over <c>typeof(object)</c>: System.Object has no IL2CPP class pointer → it always threw and, behind the framework's
/// native fast-path stub, killed the game with an AccessViolation.
///
/// It is a native invoke + a managed string per call, so callers cache the result per uuid — never read it per frame.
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

    public static string Read(object ent) => ReadCore(ent, out _);

    /// <summary>
    /// Diagnostic-only variant: says WHICH step failed, for the once-per-target <c>[TargetName]</c> log line —
    /// <c>no-iattr</c> (GetLuaAttr unresolved / threw / returned no IL2CPP wrapper), <c>no-get_Value</c>,
    /// <c>exception</c> (get_Value threw natively, or a managed throw), <c>null</c> (get_Value returned null),
    /// <c>''</c> (empty string) or <c>'value'</c>. Allocates the result string — never call it on a hot path.
    /// </summary>
    public static string ReadDiag(object ent)
    {
        string v = ReadCore(ent, out int st);
        return st switch
        {
            StNoIAttr     => "no-iattr",
            StNoGetValue  => "no-get_Value",
            StException   => "exception",
            StNull        => "null",
            _             => "'" + v + "'",   // StOk — '' when the attr exists but is empty
        };
    }

    // ReadCore status codes (int constants, so the hot path Read() pays nothing for the diagnostic split).
    private const int StOk = 0, StNoIAttr = 1, StNoGetValue = 2, StException = 3, StNull = 4;

    private static string ReadCore(object ent, out int status)
    {
        status = StNoIAttr;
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
            status = StNoGetValue;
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
            if (exc != IntPtr.Zero) { status = StException; return ""; }
            if (res == IntPtr.Zero) { status = StNull; return ""; }
            status = StOk;
            return IL2CPP.Il2CppStringToManaged(res) ?? "";
        }
        catch { status = StException; return ""; }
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
