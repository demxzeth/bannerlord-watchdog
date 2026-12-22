using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bannerlord.Watchdog.Cli.Diagnostics;
using Bannerlord.Watchdog.Cli.Ui;
using Bannerlord.Watchdog.Shared.Ipc;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.Cli;

public class ProcessWatchdog
{
    private static readonly string[] LauncherNames = new[]
    {
        "TaleWorlds.MountAndBlade.Launcher",
        "Launcher.Native",
        "BLSE.Launcher"
    };

    private readonly GameInstallationInfo _gameInfo;
    private readonly NamedPipeLogServer _pipeServer;
    private readonly ModManager _modManager;
    private Process? _gameProcess;
    private DateTime _lastHeartbeat = DateTime.MinValue;
    private CrashReportDto? _lastReport;
    private bool _freezeWarned;
    private bool _freezeDumpWritten;
    private int _lastReportedLauncherPid = -1;
    private bool _isClientConnected;
    private volatile bool _crashReportPending;

    public ProcessWatchdog(GameInstallationInfo gameInfo, NamedPipeLogServer pipeServer)
    {
        _gameInfo = gameInfo;
        _pipeServer = pipeServer;
        _modManager = new ModManager(gameInfo);

        _pipeServer.LogReceived += OnLogReceived;
        _pipeServer.HeartbeatReceived += OnHeartbeatReceived;
        _pipeServer.CrashReportReceived += OnCrashReportReceived;
        _pipeServer.ClientConnected += OnClientConnected;
        _pipeServer.ClientDisconnected += OnClientDisconnected;
        _pipeServer.StatusChanged += OnStatusChanged;
    }

    public async Task RunAsync(bool launchGameDirectly, CancellationToken token)
    {
        if (launchGameDirectly)
        {
            LaunchGame();
        }
        else
        {
            await WaitForGameProcessAsync(token);
        }

        while (!token.IsCancellationRequested)
        {
            // If a crash report arrived from the in-game module and IPC dropped, show the recovery menu immediately
            if (_crashReportPending && !_isClientConnected && _lastReport != null)
            {
                _crashReportPending = false;
                var report = _lastReport;
                _lastReport = null;
                ConsoleRenderer.ClearSpinnerLine();
                InteractiveRecoveryMenu.ShowCrashPrompt(report, _gameInfo, _modManager, LaunchGame);
                ReplaceTrackedProcess(null);
                continue;
            }

            // If we are currently tracking Bannerlord.exe shim, switch to Bannerlord.Native once it spawns
            if (_gameProcess != null && !_gameProcess.HasExited &&
                _gameProcess.ProcessName.Equals("Bannerlord", StringComparison.OrdinalIgnoreCase))
            {
                var nativeProc = FindFirstProcess("Bannerlord.Native");
                if (nativeProc != null)
                {
                    ReplaceTrackedProcess(nativeProc);
                    ConsoleRenderer.PrintStatus($"Focused on primary game engine: Bannerlord.Native [PID: {_gameProcess.Id}]", ConsoleColor.Green);
                }
            }

            if (_gameProcess == null || _gameProcess.HasExited)
            {
                if (_gameProcess != null && _gameProcess.HasExited)
                {
                    // Check if Bannerlord.Native is still running before treating shim exit as game exit
                    var nativeStillRunning = FindFirstProcess("Bannerlord.Native");
                    if (nativeStillRunning != null)
                    {
                        ReplaceTrackedProcess(nativeStillRunning);
                        ConsoleRenderer.PrintStatus($"Switching to active game process Bannerlord.Native [PID: {_gameProcess.Id}]", ConsoleColor.Green);
                        continue;
                    }

                    int exitCode = 0;
                    int exitedPid = 0;
                    try { exitedPid = _gameProcess.Id; } catch { }
                    try { exitCode = _gameProcess.ExitCode; } catch { exitCode = 1; }

                    ReplaceTrackedProcess(null);
                    HandleProcessExit(exitCode, exitedPid);
                }

                // Wait for next game run
                await WaitForGameProcessAsync(token);
            }

            CheckHeartbeatFreeze();
            await Task.Delay(1000, token);
        }

        ReplaceTrackedProcess(null);
    }

    private void ReplaceTrackedProcess(Process? next)
    {
        if (_gameProcess != null && !ReferenceEquals(_gameProcess, next))
        {
            try { _gameProcess.Dispose(); } catch { }
        }
        _gameProcess = next;
    }

    /// <summary>
    /// Returns the first matching Process and disposes all remaining Process handles to prevent Win32 handle leaks.
    /// </summary>
    private static Process? FindFirstProcess(string processName)
    {
        Process[] procs;
        try
        {
            procs = Process.GetProcessesByName(processName);
        }
        catch
        {
            return null;
        }

        if (procs.Length == 0) return null;

        var chosen = procs[0];
        for (int i = 1; i < procs.Length; i++)
        {
            try { procs[i].Dispose(); } catch { }
        }
        return chosen;
    }

    private void LaunchGame()
    {
        var targetExe = _gameInfo.HasBlse && !string.IsNullOrEmpty(_gameInfo.BlseExePath)
            ? _gameInfo.BlseExePath
            : _gameInfo.ExePath;

        ConsoleRenderer.PrintStatus($"Launching game: {targetExe}", ConsoleColor.Cyan);

        var startInfo = new ProcessStartInfo
        {
            FileName = targetExe,
            WorkingDirectory = _gameInfo.BinDir,
            UseShellExecute = true
        };

        var started = Process.Start(startInfo);
        ReplaceTrackedProcess(started);

        if (_gameProcess != null)
        {
            ConsoleRenderer.PrintStatus($"Game process launched [PID: {_gameProcess.Id}]", ConsoleColor.Green);
            _lastHeartbeat = DateTime.UtcNow;
            _freezeWarned = false;
            _freezeDumpWritten = false;
        }
    }

    private async Task WaitForGameProcessAsync(CancellationToken token)
    {
        int spinnerTick = 0;
        bool launcherShown = false;

        while (!token.IsCancellationRequested)
        {
            // If a crash report arrived while we were still waiting (e.g. game ran inside Launcher process), exit wait immediately
            if (_crashReportPending && !_isClientConnected)
            {
                break;
            }

            // If in-game IPC module connected, lock onto the active host process immediately
            if (_isClientConnected)
            {
                var hostProc = FindFirstProcess("Bannerlord.Native")
                               ?? FindFirstProcess("Bannerlord")
                               ?? FindFirstProcess("TaleWorlds.MountAndBlade.Launcher")
                               ?? FindFirstProcess("Launcher.Native")
                               ?? FindFirstProcess("BLSE.Launcher");
                if (hostProc != null)
                {
                    ConsoleRenderer.ClearSpinnerLine();
                    ReplaceTrackedProcess(hostProc);
                    ConsoleRenderer.PrintStatus($"[LOCKED] Attached to host process {_gameProcess!.ProcessName} [PID: {_gameProcess.Id}]", ConsoleColor.Green);
                    _lastHeartbeat = DateTime.UtcNow;
                    _freezeWarned = false;
                    _freezeDumpWritten = false;
                    break;
                }
            }

            // 1. Check for actual game engine first (Bannerlord.Native preferred over Bannerlord shim)
            var nativeProc = FindFirstProcess("Bannerlord.Native");
            if (nativeProc != null)
            {
                ConsoleRenderer.ClearSpinnerLine();
                ReplaceTrackedProcess(nativeProc);
                ConsoleRenderer.PrintStatus($"[LOCKED] Attached to Bannerlord.Native [PID: {_gameProcess!.Id}]", ConsoleColor.Green);
                _lastHeartbeat = DateTime.UtcNow;
                _freezeWarned = false;
                _freezeDumpWritten = false;
                _lastReportedLauncherPid = -1;
                break;
            }

            var bannerlordProc = FindFirstProcess("Bannerlord");
            if (bannerlordProc != null)
            {
                ConsoleRenderer.ClearSpinnerLine();
                ReplaceTrackedProcess(bannerlordProc);
                ConsoleRenderer.PrintStatus($"[LOCKED] Attached to Bannerlord [PID: {_gameProcess!.Id}]", ConsoleColor.Green);
                _lastHeartbeat = DateTime.UtcNow;
                _freezeWarned = false;
                _freezeDumpWritten = false;
                _lastReportedLauncherPid = -1;
                break;
            }

            // 2. Check for Launcher
            foreach (var launcherName in LauncherNames)
            {
                using var launcher = FindFirstProcess(launcherName);
                if (launcher != null)
                {
                    if (launcher.Id != _lastReportedLauncherPid)
                    {
                        ConsoleRenderer.ClearSpinnerLine();
                        _lastReportedLauncherPid = launcher.Id;
                        launcherShown = true;
                        ConsoleRenderer.PrintStatus($"[LAUNCHER] Detected {launcherName} [PID: {launcher.Id}] — waiting for Play...", ConsoleColor.Cyan);
                    }
                    break;
                }
            }

            ConsoleRenderer.RenderWaitingSpinner(
                launcherShown ? "Launcher active — awaiting Bannerlord.Native launch" : "Scanning processes for Mount & Blade II: Bannerlord",
                spinnerTick++);

            await Task.Delay(150, token);
        }

        ConsoleRenderer.ClearSpinnerLine();
    }

    private void CheckHeartbeatFreeze()
    {
        // Do not raise false freeze alerts once a crash report has already been intercepted
        if (_crashReportPending || _lastReport != null) return;
        if (_gameProcess == null || _gameProcess.HasExited) return;

        if (_pipeServer.IsConnected && _lastHeartbeat != DateTime.MinValue)
        {
            var elapsed = (DateTime.UtcNow - _lastHeartbeat).TotalMilliseconds;
            if (elapsed > IpcConstants.FreezeThresholdMs && !_freezeWarned)
            {
                _freezeWarned = true;
                ConsoleRenderer.PrintStatus($"[FREEZE ALERT] Main thread unresponsive for >{elapsed / 1000:F1}s — possible deadlock or infinite loop!", ConsoleColor.Magenta);
            }

            // Auto-capture a live MiniDump if frozen for > 20s while process is still alive
            if (elapsed > 20000 && !_freezeDumpWritten)
            {
                _freezeDumpWritten = true;
                ConsoleRenderer.PrintStatus("[MINIDUMP] Capturing live memory snapshot of frozen game process...", ConsoleColor.Yellow);
                var dumpPath = MiniDumpWriter.WriteDump(_gameProcess, "reports");
                if (!string.IsNullOrEmpty(dumpPath))
                {
                    ConsoleRenderer.PrintStatus($"[MINIDUMP] Saved live dump: {dumpPath}", ConsoleColor.Green);
                }
            }
        }
    }

    private void HandleProcessExit(int exitCode, int exitedPid)
    {
        ConsoleRenderer.ClearSpinnerLine();
        ConsoleRenderer.PrintStatus($"Game process exited. Return code: {exitCode} (0x{exitCode:X8})", exitCode == 0 ? ConsoleColor.Cyan : ConsoleColor.Red);

        if (_lastReport != null)
        {
            _crashReportPending = false;
            InteractiveRecoveryMenu.ShowCrashPrompt(_lastReport, _gameInfo, _modManager, LaunchGame);
            _lastReport = null;
        }
        else if (exitCode != 0)
        {
            var engineLogs = ReadLatestEngineLogs(exitedPid);

            var nativeReport = new CrashReportDto
            {
                ExceptionType = $"NativeCrash (ExitCode 0x{exitCode:X8})",
                Message = $"Game process terminated unexpectedly with exit code 0x{exitCode:X8} (likely C++ Access Violation or early startup crash).",
                NativeCrash = true,
                Timestamp = DateTime.UtcNow,
                OperatingSystem = Environment.OSVersion.ToString(),
                CulpritConfidence = 0.4,
                CulpritReason = "Failure occurred at native engine level (C++). Possible causes: corrupt config, asset failure, shader issue, or memory corruption."
            };

            // Check if LauncherData.xml is corrupt
            if (!string.IsNullOrEmpty(_gameInfo.LauncherDataPath) && File.Exists(_gameInfo.LauncherDataPath))
            {
                try
                {
                    System.Xml.Linq.XDocument.Load(_gameInfo.LauncherDataPath);
                }
                catch (Exception ex)
                {
                    nativeReport.ExceptionType = "CorruptConfigException (LauncherData.xml)";
                    nativeReport.Message = $"Corrupt XML configuration detected in LauncherData.xml: {ex.Message}";
                    nativeReport.CulpritConfidence = 1.0;
                    nativeReport.CulpritReason = "LauncherData.xml in user Documents folder is malformed XML. The game fails before reaching the main menu.";
                }
            }

            // Inspect engine logs for exact failure message
            if (engineLogs.Count > 0)
            {
                foreach (var log in engineLogs)
                {
                    nativeReport.RecentLogs.Add(new LogMessageDto
                    {
                        Level = LogLevel.Error,
                        Source = "EngineLog",
                        Message = log,
                        Timestamp = DateTime.UtcNow
                    });
                }

                var errorLine = engineLogs.LastOrDefault(l =>
                    l.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("fatal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf(".xml", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.IndexOf("exception", StringComparison.OrdinalIgnoreCase) >= 0);

                if (!string.IsNullOrEmpty(errorLine))
                {
                    nativeReport.Message = $"Engine reported failure: {errorLine}";
                    nativeReport.CulpritReason = $"Detailed engine log error: {errorLine}";
                    nativeReport.CulpritConfidence = Math.Max(nativeReport.CulpritConfidence, 0.7);
                }
            }

            InteractiveRecoveryMenu.ShowCrashPrompt(nativeReport, _gameInfo, _modManager, LaunchGame);
        }
    }

    private static List<string> ReadLatestEngineLogs(int processId)
    {
        var result = new List<string>();
        try
        {
            var logDirs = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Mount and Blade II Bannerlord", "logs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "Configs")
            };

            foreach (var dir in logDirs)
            {
                if (!Directory.Exists(dir)) continue;

                var query = Directory.GetFiles(dir, "*.txt")
                    .Where(f => f.IndexOf("rgl_log", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                f.IndexOf("launcher_log", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                (processId > 0 && f.IndexOf(processId.ToString(), StringComparison.OrdinalIgnoreCase) >= 0))
                    .Select(f => new FileInfo(f))
                    .Where(f => (DateTime.UtcNow - f.LastWriteTimeUtc).TotalMinutes < 30)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(3);

                foreach (var file in query)
                {
                    try
                    {
                        using var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
                        var lines = new List<string>();
                        string? line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (!string.IsNullOrWhiteSpace(line)) lines.Add(line);
                        }
                        result.AddRange(lines.Skip(Math.Max(0, lines.Count - 25)));
                    }
                    catch { }
                }
            }
        }
        catch { }

        return result.Distinct().ToList();
    }

    private void OnClientConnected()
    {
        if (!_isClientConnected)
        {
            _isClientConnected = true;
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus("[IPC LINK ESTABLISHED] In-game BannerlordWatchdog telemetry online.", ConsoleColor.Green);
        }
    }

    private void OnClientDisconnected()
    {
        if (_isClientConnected)
        {
            _isClientConnected = false;
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus("[IPC LINK CLOSED] Connection to in-game module terminated.", ConsoleColor.DarkYellow);
        }
    }

    private void OnStatusChanged(string status)
    {
        if (status.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus(status, ConsoleColor.Red);
        }
    }

    private void OnLogReceived(LogMessageDto log)
    {
        ConsoleRenderer.ClearSpinnerLine();
        ConsoleRenderer.RenderLog(log);
    }

    private void OnHeartbeatReceived(HeartbeatDto hb)
    {
        _lastHeartbeat = DateTime.UtcNow;
        _freezeWarned = false;
        _freezeDumpWritten = false;
        ConsoleRenderer.RenderHeartbeat(hb);
    }

    private void OnCrashReportReceived(CrashReportDto report)
    {
        _lastReport = report;
        _crashReportPending = true;
        ConsoleRenderer.ClearSpinnerLine();
        ConsoleRenderer.PrintStatus($"[CRASH INTERCEPTED] {report.ExceptionType} -> Culprit: {report.CulpritModName ?? "Unidentified / Core"}", ConsoleColor.Red);
    }
}
