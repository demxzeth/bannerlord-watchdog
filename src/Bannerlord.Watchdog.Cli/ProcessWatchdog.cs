using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bannerlord.Watchdog.Cli.Diagnostics;
using Bannerlord.Watchdog.Cli.Ui;
using Bannerlord.Watchdog.Shared.Ipc;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.Shared.Utils;

namespace Bannerlord.Watchdog.Cli;

public class ProcessWatchdog : IDisposable
{
    private static readonly string[] LauncherNames = new[]
    {
        "TaleWorlds.MountAndBlade.Launcher",
        "Launcher.Native",
        "BLSE.Launcher"
    };

    private static readonly string[] GameNames = new[]
    {
        "Bannerlord.Native",
        "Bannerlord"
    };

    private readonly object _stateLock = new();
    private readonly GameInstallationInfo _gameInfo;
    private readonly NamedPipeLogServer _pipeServer;
    private readonly ModManager _modManager;
    private Process? _gameProcess;
    private DateTime _lastHeartbeat = DateTime.MinValue;
    private CrashReportDto? _lastReport;
    private bool _freezeWarned;
    private bool _freezeDumpWritten;
    private int _lastReportedLauncherPid = -1;
    private int _lastHandledCrashPid = -1;
    private bool _isClientConnected;
    private bool _crashReportPending;
    private bool _disposed;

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
            // Check if a managed crash report arrived via IPC and the client disconnected
            CrashReportDto? pendingReport = null;
            int crashedPid = 0;
            lock (_stateLock)
            {
                if (_crashReportPending && !_isClientConnected && _lastReport != null)
                {
                    _crashReportPending = false;
                    pendingReport = _lastReport;
                    _lastReport = null;
                    crashedPid = SafeGetPid(_gameProcess);
                    if (crashedPid > 0) _lastHandledCrashPid = crashedPid;
                }
            }

            if (pendingReport != null)
            {
                // Release the crashed process handle BEFORE showing the menu so [4] Restart keeps its new process handle!
                ReplaceTrackedProcess(null);
                ConsoleRenderer.ClearSpinnerLine();
                ShowRecoveryMenu(pendingReport);
                continue;
            }

            // Switch from Bannerlord.exe shim to Bannerlord.Native once it spawns
            if (_gameProcess != null && !SafeHasExited(_gameProcess) &&
                string.Equals(SafeGetProcessName(_gameProcess), "Bannerlord", StringComparison.OrdinalIgnoreCase))
            {
                var nativeProc = FindFirstProcess("Bannerlord.Native", excludePid: _lastHandledCrashPid);
                if (nativeProc != null)
                {
                    ReplaceTrackedProcess(nativeProc);
                    ConsoleRenderer.PrintStatus($"Focused on primary game engine: Bannerlord.Native [PID: {SafeGetPid(_gameProcess)}]", ConsoleColor.Green);
                }
            }

            if (_gameProcess == null || SafeHasExited(_gameProcess))
            {
                if (_gameProcess != null && SafeHasExited(_gameProcess))
                {
                    var nativeStillRunning = FindFirstProcess("Bannerlord.Native", excludePid: _lastHandledCrashPid);
                    if (nativeStillRunning != null)
                    {
                        ReplaceTrackedProcess(nativeStillRunning);
                        ConsoleRenderer.PrintStatus($"Switching to active game process Bannerlord.Native [PID: {SafeGetPid(_gameProcess)}]", ConsoleColor.Green);
                        continue;
                    }

                    int exitedPid = SafeGetPid(_gameProcess);
                    int exitCode = SafeGetExitCode(_gameProcess);
                    ReplaceTrackedProcess(null);

                    if (exitedPid > 0 && exitedPid == _lastHandledCrashPid)
                    {
                        _lastHandledCrashPid = -1;
                    }
                    else
                    {
                        HandleProcessExit(exitCode, exitedPid);
                    }
                }

                await WaitForGameProcessAsync(token);
            }

            CheckHeartbeatFreeze();
            await Task.Delay(1000, token);
        }

        ReplaceTrackedProcess(null);
    }

    private void ShowRecoveryMenu(CrashReportDto report)
    {
        ConsoleRenderer.SuppressLiveLogs = true;
        try
        {
            InteractiveRecoveryMenu.ShowCrashPrompt(report, _gameInfo, _modManager, LaunchGame);
        }
        finally
        {
            ConsoleRenderer.SuppressLiveLogs = false;
        }
    }

    private void ReplaceTrackedProcess(Process? next)
    {
        if (_gameProcess != null && !ReferenceEquals(_gameProcess, next))
        {
            try { _gameProcess.Dispose(); } catch { }
        }
        _gameProcess = next;
    }

    private static bool SafeHasExited(Process? proc)
    {
        if (proc == null) return true;
        try
        {
            return proc.HasExited;
        }
        catch (Win32Exception)
        {
            // Process may be running elevated; verify liveness via PID lookup
            try
            {
                using var check = Process.GetProcessById(proc.Id);
                return false;
            }
            catch
            {
                return true;
            }
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch
        {
            return true;
        }
    }

    private static int SafeGetPid(Process? proc)
    {
        if (proc == null) return 0;
        try { return proc.Id; } catch { return 0; }
    }

    private static string SafeGetProcessName(Process? proc)
    {
        if (proc == null) return string.Empty;
        try { return proc.ProcessName; } catch { return string.Empty; }
    }

    private static int SafeGetExitCode(Process? proc)
    {
        if (proc == null) return 1;
        try { return proc.ExitCode; } catch { return 1; }
    }

    /// <summary>
    /// Finds a running game/launcher process by name on Windows, or by parsing /proc/&lt;pid&gt;/cmdline on Linux/SteamOS
    /// (working around the 15-character /proc/&lt;pid&gt;/comm kernel limit under Proton).
    /// Disposes all unused Process handles.
    /// </summary>
    private static Process? FindFirstProcess(string processName, int excludePid = -1)
    {
        if (OperatingSystem.IsLinux())
        {
            return FindProcessByLinuxCmdline(processName, excludePid);
        }

        Process[] procs;
        try
        {
            procs = Process.GetProcessesByName(processName);
        }
        catch
        {
            return null;
        }

        Process? chosen = null;
        foreach (var p in procs)
        {
            if (chosen == null && SafeGetPid(p) != excludePid)
            {
                chosen = p;
            }
            else
            {
                try { p.Dispose(); } catch { }
            }
        }
        return chosen;
    }

    private static Process? FindProcessByLinuxCmdline(string targetName, int excludePid)
    {
        var needle = targetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? targetName
            : targetName + ".exe";

        try
        {
            foreach (var dir in Directory.GetDirectories("/proc"))
            {
                var pidStr = Path.GetFileName(dir);
                if (!int.TryParse(pidStr, out int pid) || pid == excludePid) continue;

                try
                {
                    var cmdlinePath = Path.Combine(dir, "cmdline");
                    if (!File.Exists(cmdlinePath)) continue;

                    var raw = File.ReadAllText(cmdlinePath);
                    if (string.IsNullOrEmpty(raw)) continue;

                    // Proton cmdlines are NUL-separated and may contain Windows backslashes or forward slashes
                    var tokens = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var tok in tokens)
                    {
                        var fileName = tok.Replace('\\', '/');
                        var slashIdx = fileName.LastIndexOf('/');
                        if (slashIdx >= 0) fileName = fileName.Substring(slashIdx + 1);

                        if (string.Equals(fileName, needle, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(fileName, targetName, StringComparison.OrdinalIgnoreCase))
                        {
                            return Process.GetProcessById(pid);
                        }
                    }
                }
                catch { }
            }
        }
        catch { }

        return null;
    }

    private void LaunchGame()
    {
        if (!OperatingSystem.IsWindows())
        {
            ConsoleRenderer.PrintStatus("Launching Bannerlord via Steam (Proton): steam://rungameid/261550", ConsoleColor.Cyan);
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "xdg-open",
                    ArgumentList = { "steam://rungameid/261550" },
                    UseShellExecute = false
                });
                lock (_stateLock)
                {
                    _lastHeartbeat = DateTime.UtcNow;
                    _freezeWarned = false;
                    _freezeDumpWritten = false;
                    _lastHandledCrashPid = -1;
                }
            }
            catch (Exception ex)
            {
                ConsoleRenderer.PrintStatus($"[ERROR] Could not launch via Steam: {ex.Message}", ConsoleColor.Red);
            }
            return;
        }

        var targetExe = _gameInfo.HasBlse && !string.IsNullOrEmpty(_gameInfo.BlseExePath)
            ? _gameInfo.BlseExePath
            : _gameInfo.ExePath;

        ConsoleRenderer.PrintStatus($"Launching game: {targetExe}", ConsoleColor.Cyan);

        try
        {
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
                ConsoleRenderer.PrintStatus($"Game process launched [PID: {SafeGetPid(_gameProcess)}]", ConsoleColor.Green);
                lock (_stateLock)
                {
                    _lastHeartbeat = DateTime.UtcNow;
                    _freezeWarned = false;
                    _freezeDumpWritten = false;
                    _lastHandledCrashPid = -1;
                }
            }
        }
        catch (Exception ex)
        {
            ConsoleRenderer.PrintStatus($"[ERROR] Failed to launch Bannerlord: {ex.Message}", ConsoleColor.Red);
        }
    }

    private async Task WaitForGameProcessAsync(CancellationToken token)
    {
        int spinnerTick = 0;
        bool launcherShown = false;

        while (!token.IsCancellationRequested)
        {
            bool connected;
            bool crashPending;
            lock (_stateLock)
            {
                connected = _isClientConnected;
                crashPending = _crashReportPending;
            }

            if (crashPending && !connected)
            {
                break;
            }

            if (connected)
            {
                var hostProc = FindFirstProcess("Bannerlord.Native", _lastHandledCrashPid)
                               ?? FindFirstProcess("Bannerlord", _lastHandledCrashPid)
                               ?? FindFirstProcess("TaleWorlds.MountAndBlade.Launcher", _lastHandledCrashPid)
                               ?? FindFirstProcess("Launcher.Native", _lastHandledCrashPid)
                               ?? FindFirstProcess("BLSE.Launcher", _lastHandledCrashPid);
                if (hostProc != null)
                {
                    ConsoleRenderer.ClearSpinnerLine();
                    ReplaceTrackedProcess(hostProc);
                    ConsoleRenderer.PrintStatus($"[LOCKED] Attached to host process {SafeGetProcessName(_gameProcess)} [PID: {SafeGetPid(_gameProcess)}]", ConsoleColor.Green);
                    lock (_stateLock)
                    {
                        _lastHeartbeat = DateTime.UtcNow;
                        _freezeWarned = false;
                        _freezeDumpWritten = false;
                    }
                    break;
                }
            }

            foreach (var gameName in GameNames)
            {
                var gameProc = FindFirstProcess(gameName, _lastHandledCrashPid);
                if (gameProc != null)
                {
                    ConsoleRenderer.ClearSpinnerLine();
                    ReplaceTrackedProcess(gameProc);
                    ConsoleRenderer.PrintStatus($"[LOCKED] Attached to {gameName} [PID: {SafeGetPid(_gameProcess)}]", ConsoleColor.Green);
                    lock (_stateLock)
                    {
                        _lastHeartbeat = DateTime.UtcNow;
                        _freezeWarned = false;
                        _freezeDumpWritten = false;
                        _lastReportedLauncherPid = -1;
                    }
                    return;
                }
            }

            foreach (var launcherName in LauncherNames)
            {
                using var launcher = FindFirstProcess(launcherName, _lastHandledCrashPid);
                if (launcher != null)
                {
                    int pid = SafeGetPid(launcher);
                    if (pid != _lastReportedLauncherPid)
                    {
                        ConsoleRenderer.ClearSpinnerLine();
                        _lastReportedLauncherPid = pid;
                        launcherShown = true;
                        ConsoleRenderer.PrintStatus($"[LAUNCHER] Detected {launcherName} [PID: {pid}] — waiting for Play...", ConsoleColor.Cyan);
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
        bool shouldWarn = false;
        bool shouldDump = false;
        double elapsedMs = 0;

        lock (_stateLock)
        {
            if (_crashReportPending || _lastReport != null) return;
            if (!_pipeServer.IsConnected || _lastHeartbeat == DateTime.MinValue) return;

            elapsedMs = (DateTime.UtcNow - _lastHeartbeat).TotalMilliseconds;
            if (elapsedMs > IpcConstants.FreezeThresholdMs && !_freezeWarned)
            {
                _freezeWarned = true;
                shouldWarn = true;
            }
            if (elapsedMs > 20000 && !_freezeDumpWritten)
            {
                _freezeDumpWritten = true;
                shouldDump = true;
            }
        }

        if (_gameProcess == null || SafeHasExited(_gameProcess)) return;

        if (shouldWarn)
        {
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus($"[FREEZE ALERT] Main thread unresponsive for >{elapsedMs / 1000:F1}s — possible deadlock or infinite loop!", ConsoleColor.Magenta);
        }

        if (shouldDump)
        {
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus("[MINIDUMP] Capturing live memory snapshot of frozen game process...", ConsoleColor.Yellow);
            var reportsDir = Path.Combine(AppContext.BaseDirectory, "reports");
            var dumpPath = MiniDumpWriter.WriteDump(_gameProcess, reportsDir);
            if (!string.IsNullOrEmpty(dumpPath))
            {
                ConsoleRenderer.PrintStatus($"[MINIDUMP] Saved live dump: {dumpPath}", ConsoleColor.Green);
            }
        }
    }

    private void HandleProcessExit(int exitCode, int exitedPid)
    {
        ConsoleRenderer.ClearSpinnerLine();
        ConsoleRenderer.PrintStatus($"Game process exited. Return code: {exitCode} (0x{exitCode:X8})", exitCode == 0 ? ConsoleColor.Cyan : ConsoleColor.Red);

        CrashReportDto? managedReport;
        lock (_stateLock)
        {
            managedReport = _lastReport;
            _lastReport = null;
            _crashReportPending = false;
        }

        // H4: Fallback to emergency JSON saved by SubModule if IPC disconnected before sending
        if (managedReport == null && exitCode != 0)
        {
            managedReport = TryLoadRecentEmergencyReport();
            if (managedReport != null)
            {
                ConsoleRenderer.PrintStatus($"[RECOVERY] Loaded emergency crash report saved by SubModule: {managedReport.ExceptionType}", ConsoleColor.Yellow);
            }
        }

        if (managedReport != null)
        {
            ShowRecoveryMenu(managedReport);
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

            ShowRecoveryMenu(nativeReport);
        }
    }

    private CrashReportDto? TryLoadRecentEmergencyReport()
    {
        try
        {
            var candidateDirs = new List<string>();
            if (!string.IsNullOrEmpty(_gameInfo.LauncherDataPath))
            {
                // <Docs>\Mount and Blade II Bannerlord\Configs\LauncherData.xml -> ..\WatchdogReports
                var docsGameDir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_gameInfo.LauncherDataPath)!, ".."));
                candidateDirs.Add(Path.Combine(docsGameDir, "WatchdogReports"));
            }
            if (OperatingSystem.IsWindows())
            {
                candidateDirs.Add(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "Mount and Blade II Bannerlord",
                    "WatchdogReports"));
            }
            candidateDirs.Add(Path.Combine(Path.GetTempPath(), "BannerlordWatchdog", "reports"));

            foreach (var dir in candidateDirs.Distinct())
            {
                if (!Directory.Exists(dir)) continue;

                var latest = Directory.GetFiles(dir, "crash_*.json")
                    .Select(f => new FileInfo(f))
                    .Where(f => (DateTime.UtcNow - f.LastWriteTimeUtc).TotalSeconds <= 60)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault();

                if (latest != null)
                {
                    var json = File.ReadAllText(latest.FullName, Encoding.UTF8);
                    return JsonHelper.Deserialize<CrashReportDto>(json);
                }
            }
        }
        catch { }

        return null;
    }

    private List<string> ReadLatestEngineLogs(int processId)
    {
        var result = new List<string>();
        try
        {
            var logDirs = new List<string>();
            if (!string.IsNullOrEmpty(_gameInfo.EngineLogsDir))
            {
                logDirs.Add(_gameInfo.EngineLogsDir);
            }
            if (!string.IsNullOrEmpty(_gameInfo.LauncherDataPath))
            {
                var configDir = Path.GetDirectoryName(_gameInfo.LauncherDataPath);
                if (!string.IsNullOrEmpty(configDir)) logDirs.Add(configDir);
            }
            if (OperatingSystem.IsWindows())
            {
                logDirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Mount and Blade II Bannerlord", "logs"));
                logDirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "Configs"));
            }

            foreach (var dir in logDirs.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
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
                    result.AddRange(ReadTailLines(file.FullName, maxLines: 25, maxTailBytes: 65536));
                }
            }
        }
        catch { }

        return result;
    }

    private static List<string> ReadTailLines(string filePath, int maxLines, int maxTailBytes)
    {
        var lines = new List<string>();
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length > maxTailBytes)
            {
                fs.Seek(-maxTailBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            if (fs.Position > 0)
            {
                // Discard partial first line after seek
                reader.ReadLine();
            }

            var queue = new Queue<string>(maxLines);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (queue.Count >= maxLines) queue.Dequeue();
                queue.Enqueue(line);
            }

            lines.AddRange(queue);
        }
        catch { }

        return lines;
    }

    private void OnClientConnected()
    {
        bool announce = false;
        lock (_stateLock)
        {
            if (!_isClientConnected)
            {
                _isClientConnected = true;
                announce = true;
            }
        }

        if (announce && !ConsoleRenderer.SuppressLiveLogs)
        {
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus("[IPC LINK ESTABLISHED] In-game BannerlordWatchdog telemetry online.", ConsoleColor.Green);
        }
    }

    private void OnClientDisconnected()
    {
        bool announce = false;
        lock (_stateLock)
        {
            if (_isClientConnected)
            {
                _isClientConnected = false;
                announce = true;
            }
        }

        if (announce && !ConsoleRenderer.SuppressLiveLogs)
        {
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus("[IPC LINK CLOSED] Connection to in-game module terminated.", ConsoleColor.DarkYellow);
        }
    }

    private void OnStatusChanged(string status)
    {
        if (status.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 && !ConsoleRenderer.SuppressLiveLogs)
        {
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus(status, ConsoleColor.Red);
        }
    }

    private void OnLogReceived(LogMessageDto log)
    {
        if (ConsoleRenderer.SuppressLiveLogs) return;
        ConsoleRenderer.ClearSpinnerLine();
        ConsoleRenderer.RenderLog(log);
    }

    private void OnHeartbeatReceived(HeartbeatDto hb)
    {
        lock (_stateLock)
        {
            _lastHeartbeat = DateTime.UtcNow;
            _freezeWarned = false;
            _freezeDumpWritten = false;
        }
        ConsoleRenderer.RenderHeartbeat(hb);
    }

    private void OnCrashReportReceived(CrashReportDto report)
    {
        lock (_stateLock)
        {
            _lastReport = report;
            _crashReportPending = true;
        }
        if (!ConsoleRenderer.SuppressLiveLogs)
        {
            ConsoleRenderer.ClearSpinnerLine();
            ConsoleRenderer.PrintStatus($"[CRASH INTERCEPTED] {report.ExceptionType} -> Culprit: {report.CulpritModName ?? "Unidentified / Core"}", ConsoleColor.Red);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pipeServer.LogReceived -= OnLogReceived;
        _pipeServer.HeartbeatReceived -= OnHeartbeatReceived;
        _pipeServer.CrashReportReceived -= OnCrashReportReceived;
        _pipeServer.ClientConnected -= OnClientConnected;
        _pipeServer.ClientDisconnected -= OnClientDisconnected;
        _pipeServer.StatusChanged -= OnStatusChanged;

        ReplaceTrackedProcess(null);
    }
}
