using System;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.Cli.Diagnostics;

public static class CulpritExplainer
{
    public static string GetFriendlyExplanation(CrashReportDto report)
    {
        var exType = report.ExceptionType ?? string.Empty;
        var msg = report.Message ?? string.Empty;

        if (exType.Contains("NullReferenceException"))
        {
            return "Attempted to dereference a null object. Commonly occurs when a mod expects data or engine fields that were not initialized (version mismatch between mod and game).";
        }

        if (exType.Contains("MissingMethodException") || exType.Contains("MissingFieldException"))
        {
            return "A mod attempted to call an engine method or field that no longer exists in this version of Bannerlord. The mod is outdated and needs to be updated by its author for v1.2.x / v1.3.x.";
        }

        if (exType.Contains("FileNotFoundException") || exType.Contains("TypeLoadException"))
        {
            return "Failed to load a required type or DLL assembly. A prerequisite mod (such as Harmony, ButterLib, UIExtenderEx, MCM) is likely missing or load order is invalid.";
        }

        if (exType.Contains("Harmony") || exType.Contains("Transpiler") || (report.OffendingMethodPatches.Count > 0 && report.CulpritConfidence > 0.8))
        {
            return "Harmony patch conflict. Multiple mods attempted to patch the same engine method or a transpiler generated invalid IL instructions.";
        }

        if (exType.Contains("KeyNotFoundException") || msg.IndexOf("MBObjectBase", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return "Game object not found for the given string ID (item, hero, culture, settlement, troop tree). Typically happens when loading an existing save after removing a mod or due to invalid mod XML.";
        }

        if (exType.Contains("IndexOutOfRangeException") || exType.Contains("ArgumentOutOfRangeException"))
        {
            return "Array or collection index was out of bounds. Often occurs in AI tactics scripts, troop formations, or custom siege calculations.";
        }

        if (report.NativeCrash)
        {
            return "Low-level C++ native crash (Access Violation or GPU driver/VRAM crash). Possible causes include high-res texture overload, corrupt shaders, or overlay conflicts (Discord/GeForce Experience).";
        }

        return "Unexpected exception encountered during game execution.";
    }

    public static string GetRecommendedAction(CrashReportDto report)
    {
        if (!string.IsNullOrEmpty(report.CulpritModId))
        {
            return $"Temporarily disable mod [{report.CulpritModName ?? report.CulpritModId}] (Option [2] in menu) or check for updates on Nexus Mods / Steam Workshop.";
        }

        if (report.OffendingMethodPatches.Count > 0)
        {
            var patchOwners = string.Join(", ", report.OffendingMethodPatches.ConvertAll(p => p.OwnerMod));
            return $"Failing method is modified by: [{patchOwners}]. Try disabling them one by one to isolate the conflict.";
        }

        return "Verify game files integrity in Steam and ensure all active mods match your installed Bannerlord game version.";
    }
}
