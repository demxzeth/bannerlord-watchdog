using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.SubModule.CrashInterception;

public static class HarmonyCulpritDetector
{
    private static readonly object InitLock = new();
    private static MethodInfo? _getPatchInfoMethod;
    private static MethodInfo? _getOriginalMethod;

    private static void EnsureInitialized()
    {
        if (_getPatchInfoMethod != null) return;

        lock (InitLock)
        {
            if (_getPatchInfoMethod != null) return;

            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name?.IndexOf("Harmony", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var harmonyType = asm.GetType("HarmonyLib.Harmony");
                        if (harmonyType != null)
                        {
                            _getPatchInfoMethod = harmonyType.GetMethod(
                                "GetPatchInfo",
                                BindingFlags.Public | BindingFlags.Static,
                                null,
                                new[] { typeof(MethodBase) },
                                null);
                            _getOriginalMethod = harmonyType.GetMethod(
                                "GetOriginalMethod",
                                BindingFlags.Public | BindingFlags.Static,
                                null,
                                new[] { typeof(MethodInfo) },
                                null);
                            if (_getPatchInfoMethod != null) break;
                        }
                    }
                }
            }
            catch
            {
                // Harmony not yet loaded or reflection failed; allow retry on next call
            }
        }
    }

    public static List<HarmonyPatchDto> GetPatchesForMethod(MethodBase method)
    {
        var details = GetPatchDetailsForMethod(method);
        var result = new List<HarmonyPatchDto>(details.Count);
        foreach (var d in details) result.Add(d.Patch);
        return result;
    }

    public static List<(HarmonyPatchDto Patch, string? AssemblyLocation)> GetPatchDetailsForMethod(MethodBase method)
    {
        var result = new List<(HarmonyPatchDto Patch, string? AssemblyLocation)>();
        if (method == null) return result;

        EnsureInitialized();
        if (_getPatchInfoMethod == null) return result;

        try
        {
            // Unwrap dynamic Harmony replacement methods (*_Patch1) back to the original MethodBase
            MethodBase targetMethod = method;
            if (_getOriginalMethod != null && method is MethodInfo mi)
            {
                try
                {
                    if (_getOriginalMethod.Invoke(null, new object[] { mi }) is MethodBase orig)
                    {
                        targetMethod = orig;
                    }
                }
                catch { }
            }

            var patchInfo = _getPatchInfoMethod.Invoke(null, new object[] { targetMethod });
            if (patchInfo == null && !ReferenceEquals(targetMethod, method))
            {
                patchInfo = _getPatchInfoMethod.Invoke(null, new object[] { method });
            }
            if (patchInfo == null) return result;

            var patchInfoType = patchInfo.GetType();

            ExtractPatches(patchInfo, patchInfoType, "Prefixes", PatchKind.Prefix, targetMethod, result);
            ExtractPatches(patchInfo, patchInfoType, "Transpilers", PatchKind.Transpiler, targetMethod, result);
            ExtractPatches(patchInfo, patchInfoType, "Postfixes", PatchKind.Postfix, targetMethod, result);
            ExtractPatches(patchInfo, patchInfoType, "Finalizers", PatchKind.Finalizer, targetMethod, result);
        }
        catch
        {
            // Ignore reflection errors on individual methods
        }

        return result;
    }

    private static void ExtractPatches(
        object patchInfo,
        Type patchInfoType,
        string memberName,
        PatchKind kind,
        MethodBase originalMethod,
        List<(HarmonyPatchDto Patch, string? AssemblyLocation)> result)
    {
        var patchesCollection = GetMemberValue(patchInfo, patchInfoType, memberName) as IEnumerable;
        if (patchesCollection == null) return;

        foreach (var p in patchesCollection)
        {
            if (p == null) continue;
            var pType = p.GetType();

            // Harmony 2.x exposes owner, priority, index as public readonly fields; newer versions may use properties
            var ownerObj = GetMemberValue(p, pType, "owner", "Owner");
            var owner = ownerObj?.ToString() ?? "Unknown";

            var priorityObj = GetMemberValue(p, pType, "priority", "Priority");
            var priority = TryToInt(priorityObj);

            var indexObj = GetMemberValue(p, pType, "index", "Index");
            var index = TryToInt(indexObj);

            var patchMethod = GetMemberValue(p, pType, "PatchMethod", "patch", "method") as MethodInfo;
            string? asmLoc = null;
            try
            {
                var patchAsm = patchMethod?.DeclaringType?.Assembly;
                if (patchAsm != null && !patchAsm.IsDynamic) asmLoc = patchAsm.Location;
            }
            catch { }

            result.Add((new HarmonyPatchDto
            {
                Kind = kind,
                OwnerMod = owner,
                DeclaringType = patchMethod?.DeclaringType?.FullName ?? originalMethod.DeclaringType?.FullName ?? "UnknownType",
                MethodName = patchMethod?.Name ?? originalMethod.Name,
                Priority = priority,
                Index = index
            }, asmLoc));
        }
    }

    private static object? GetMemberValue(object target, Type type, params string[] names)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        foreach (var name in names)
        {
            var prop = type.GetProperty(name, flags);
            if (prop != null)
            {
                try { return prop.GetValue(target); } catch { }
            }

            var field = type.GetField(name, flags);
            if (field != null)
            {
                try { return field.GetValue(target); } catch { }
            }
        }
        return null;
    }

    private static int TryToInt(object? value)
    {
        if (value == null) return 0;
        try { return Convert.ToInt32(value); } catch { return 0; }
    }
}
