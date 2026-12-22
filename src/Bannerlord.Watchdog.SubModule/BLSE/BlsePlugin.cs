using System;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.SubModule.BLSE;

/// <summary>
/// Early hook interface for BLSE (Bannerlord Software Extender).
/// Delegates to the shared singleton initializer in WatchdogSubModule to avoid duplicate hooks.
/// </summary>
public static class BlsePlugin
{
    public static void EarlyInitialize()
    {
        try
        {
            WatchdogSubModule.InitializeCore(GamePhase.EngineInit, "BLSE");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Watchdog BLSE Error] {ex}");
        }
    }
}
