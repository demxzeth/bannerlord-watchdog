using System;
using System.Collections.Generic;

namespace Bannerlord.Watchdog.Shared.Models;

public class CrashReportDto
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    
    // Exception Information
    public string ExceptionType { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? StackTrace { get; set; }
    public string? InnerExceptionType { get; set; }
    public string? InnerExceptionMessage { get; set; }
    public string? SourceAssembly { get; set; }
    
    // Culprit analysis
    public string? CulpritModId { get; set; }
    public string? CulpritModName { get; set; }
    public double CulpritConfidence { get; set; } // 0.0 to 1.0
    public string? CulpritReason { get; set; }
    public string? OffendingMethod { get; set; }
    
    // Context & Telemetry
    public GamePhase PhaseAtCrash { get; set; } = GamePhase.Unknown;
    public List<HarmonyPatchDto> OffendingMethodPatches { get; set; } = new();
    public List<ModInfoDto> ActiveMods { get; set; } = new();
    public List<LogMessageDto> RecentLogs { get; set; } = new(); // Last 50 log records before crash
    
    // System & Environment
    public string GameVersion { get; set; } = string.Empty;
    public string OperatingSystem { get; set; } = string.Empty;
    public string ClrRuntime { get; set; } = string.Empty;
    public long MemoryUsedBytes { get; set; }
    public bool NativeCrash { get; set; }
    public string? MinidumpFilePath { get; set; }
}
