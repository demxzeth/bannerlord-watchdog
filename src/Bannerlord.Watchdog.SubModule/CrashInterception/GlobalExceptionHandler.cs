using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Bannerlord.Watchdog.Shared.Ipc;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.Shared.Utils;

namespace Bannerlord.Watchdog.SubModule.CrashInterception;

public class GlobalExceptionHandler
{
    private readonly NamedPipeLogClient _pipeClient;
    private readonly TailLogBuffer _logBuffer;
    private int _handlingFatalCrash;

    private static volatile int _currentPhase = (int)GamePhase.EngineInit;

    public static GamePhase CurrentPhase
    {
        get => (GamePhase)_currentPhase;
        set => _currentPhase = (int)value;
    }

    public GlobalExceptionHandler(NamedPipeLogClient pipeClient, TailLogBuffer logBuffer)
    {
        _pipeClient = pipeClient;
        _logBuffer = logBuffer;
    }

    public void Register()
    {
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    public void Unregister()
    {
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            HandleCrash(ex, isFatal: e.IsTerminating);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        // Unobserved background task exceptions are usually non-fatal.
        // Log them to the console/buffer WITHOUT locking out future fatal crash interception.
        try
        {
            var inner = e.Exception.InnerException ?? e.Exception;
            var dto = new LogMessageDto
            {
                Timestamp = DateTime.UtcNow,
                Level = LogLevel.Error,
                Source = "AsyncTask",
                Message = $"Unobserved task exception ({inner.GetType().Name}): {inner.Message}",
                StackTrace = inner.StackTrace,
                Phase = CurrentPhase
            };
            _logBuffer.Add(dto);
            _pipeClient.SendLog(dto);
        }
        catch { }
    }

    public void HandleCrash(Exception ex, bool isFatal = true)
    {
        if (isFatal)
        {
            if (Interlocked.CompareExchange(ref _handlingFatalCrash, 1, 0) != 0)
            {
                return;
            }
        }

        try
        {
            var recentLogs = _logBuffer.ToList();
            var analysis = ModAssemblyMapper.AnalyzeException(ex, recentLogs);
            var loadedMods = ModAssemblyMapper.GetLoadedMods();

            long memory = 0;
            try
            {
                using var proc = System.Diagnostics.Process.GetCurrentProcess();
                memory = proc.WorkingSet64;
            }
            catch
            {
                try { memory = GC.GetTotalMemory(false); } catch { }
            }

            var report = new CrashReportDto
            {
                Id = Guid.NewGuid().ToString("N"),
                Timestamp = DateTime.UtcNow,
                ExceptionType = ex.GetType().FullName ?? ex.GetType().Name,
                Message = ex.Message,
                StackTrace = ex.ToString(),
                InnerExceptionType = ex.InnerException?.GetType().FullName,
                InnerExceptionMessage = ex.InnerException?.Message,
                SourceAssembly = ex.Source,
                CulpritModId = analysis.modId,
                CulpritModName = analysis.modName,
                CulpritConfidence = analysis.confidence,
                CulpritReason = analysis.reason,
                OffendingMethod = analysis.offendingMethod,
                PhaseAtCrash = CurrentPhase,
                OffendingMethodPatches = analysis.methodPatches,
                ActiveMods = loadedMods,
                RecentLogs = recentLogs,
                GameVersion = DetectGameVersion(),
                OperatingSystem = Environment.OSVersion.ToString(),
                ClrRuntime = Environment.Version.ToString(),
                MemoryUsedBytes = memory,
                NativeCrash = false
            };

            // 1. Write emergency report to disk FIRST so pipe issues can never lose crash data
            SaveEmergencyReport(report);

            // 2. Send to external watchdog via IPC pipe (with timeout protection)
            _pipeClient.SendCrashReport(report);
        }
        catch (Exception fallbackEx)
        {
            try
            {
                var panicDir = Path.Combine(Path.GetTempPath(), "BannerlordWatchdog");
                Directory.CreateDirectory(panicDir);
                File.WriteAllText(Path.Combine(panicDir, "watchdog_panic.txt"), $"Fatal error inside crash handler: {fallbackEx}");
            }
            catch { }
        }
    }

    private static string DetectGameVersion()
    {
        try
        {
            var appVerType = Type.GetType("TaleWorlds.Library.ApplicationVersion, TaleWorlds.Library");
            var fromParams = appVerType?.GetMethod("FromParametersFile", BindingFlags.Public | BindingFlags.Static);
            if (fromParams != null)
            {
                var parameters = fromParams.GetParameters();
                var args = new object?[parameters.Length];
                for (int i = 0; i < parameters.Length; i++)
                {
                    args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
                }
                var verObj = fromParams.Invoke(null, args);
                if (verObj != null)
                {
                    var str = verObj.ToString();
                    if (!string.IsNullOrWhiteSpace(str)) return str;
                }
            }
        }
        catch { }

        return "Bannerlord (PC)";
    }

    private static void SaveEmergencyReport(CrashReportDto report)
    {
        try
        {
            var json = JsonHelper.Serialize(report, indented: true);
            var myDocs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var dumpDir = !string.IsNullOrEmpty(myDocs)
                ? Path.Combine(myDocs, "Mount and Blade II Bannerlord", "WatchdogReports")
                : Path.Combine(Path.GetTempPath(), "BannerlordWatchdog", "reports");

            Directory.CreateDirectory(dumpDir);
            var shortId = !string.IsNullOrEmpty(report.Id) && report.Id.Length >= 8 ? report.Id.Substring(0, 8) : Guid.NewGuid().ToString("N").Substring(0, 8);
            var filePath = Path.Combine(dumpDir, $"crash_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{shortId}.json");
            File.WriteAllText(filePath, json);
        }
        catch
        {
            // Ignore file write errors
        }
    }
}
