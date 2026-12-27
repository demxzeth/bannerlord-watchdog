using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Bannerlord.Watchdog.Cli;

public class GameInstallationInfo
{
    public string RootDir { get; set; } = string.Empty;
    public string BinDir { get; set; } = string.Empty;
    public string ExePath { get; set; } = string.Empty;
    public string ModulesDir { get; set; } = string.Empty;
    public string? LauncherDataPath { get; set; }
    public string? EngineLogsDir { get; set; }
    public string? ProtonCompatDataDir { get; set; }
    public bool IsProton => !string.IsNullOrEmpty(ProtonCompatDataDir);
    public bool HasBlse { get; set; }
    public string? BlseExePath { get; set; }
}

public static class BannerlordDetector
{
    private const string BannerlordSteamAppId = "261550";

    public static GameInstallationInfo? DetectGame(string? explicitPath = null)
    {
        string? root = null;

        // 1. Explicit CLI argument (--path)
        if (!string.IsNullOrEmpty(explicitPath) && IsValidGameDir(explicitPath))
        {
            root = explicitPath;
        }

        // 2. Environment variable (BANNERLORD_GAME_DIR)
        if (root == null)
        {
            var env = Environment.GetEnvironmentVariable("BANNERLORD_GAME_DIR");
            if (!string.IsNullOrEmpty(env) && IsValidGameDir(env))
            {
                root = env;
            }
        }

        // 3. Detect from currently running game or launcher process
        if (root == null)
        {
            root = DetectFromRunningProcess();
        }

        // 4. Steam installation & all custom library folders (libraryfolders.vdf)
        if (root == null)
        {
            root = DetectFromSteamLibraries();
        }

        // 5. Windows Uninstall Registry (Steam App 261550, GOG, TaleWorlds)
        if (root == null && OperatingSystem.IsWindows())
        {
            root = DetectFromRegistry();
        }

        // 6. Current directory or parent folder (if exe is dropped in game folder)
        if (root == null)
        {
            root = DetectFromCurrentFolder();
        }

        // 7. Dynamic scan across fixed/removable drives (Windows drives & Steam Deck SD cards)
        if (root == null)
        {
            root = DetectFromAllDrives();
        }

        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            return null;
        }

        var binDir = Path.Combine(root, "bin", "Win64_Shipping_Client");
        var exePath = Path.Combine(binDir, "Bannerlord.exe");
        if (!File.Exists(exePath))
        {
            exePath = Path.Combine(binDir, "Bannerlord.Native.exe");
        }

        var blsePath = Path.Combine(binDir, "BLSE.Launcher.exe");
        var hasBlse = File.Exists(blsePath);
        var modulesDir = Path.Combine(root, "Modules");

        string? protonCompatData = null;
        string? launcherData = null;
        string? engineLogsDir = null;

        if (OperatingSystem.IsWindows())
        {
            var myDocs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var candidateLauncher = Path.Combine(myDocs, "Mount and Blade II Bannerlord", "Configs", "LauncherData.xml");
            if (File.Exists(candidateLauncher))
            {
                launcherData = candidateLauncher;
            }

            var candidateLogs = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Mount and Blade II Bannerlord",
                "logs");
            if (Directory.Exists(candidateLogs))
            {
                engineLogsDir = candidateLogs;
            }
        }
        else
        {
            // SteamOS / Linux: locate Proton prefix for Bannerlord (AppID 261550)
            protonCompatData = DetectProtonCompatDataDir(root);
            if (!string.IsNullOrEmpty(protonCompatData))
            {
                var pfxDriveC = Path.Combine(protonCompatData, "pfx", "drive_c");
                var candidateLauncher = Path.Combine(
                    pfxDriveC,
                    "users",
                    "steamuser",
                    "Documents",
                    "Mount and Blade II Bannerlord",
                    "Configs",
                    "LauncherData.xml");
                if (File.Exists(candidateLauncher))
                {
                    launcherData = candidateLauncher;
                }

                var candidateLogs = Path.Combine(pfxDriveC, "ProgramData", "Mount and Blade II Bannerlord", "logs");
                if (Directory.Exists(candidateLogs))
                {
                    engineLogsDir = candidateLogs;
                }
            }
        }

        return new GameInstallationInfo
        {
            RootDir = root,
            BinDir = binDir,
            ExePath = exePath,
            ModulesDir = modulesDir,
            LauncherDataPath = launcherData,
            EngineLogsDir = engineLogsDir,
            ProtonCompatDataDir = protonCompatData,
            HasBlse = hasBlse,
            BlseExePath = hasBlse ? blsePath : null
        };
    }

    public static bool IsSteamOs()
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            if (File.Exists("/etc/os-release"))
            {
                var content = File.ReadAllText("/etc/os-release");
                return content.IndexOf("ID=steamos", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       content.IndexOf("SteamOS", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
        catch { }
        return false;
    }

    private static bool IsValidGameDir(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
        var exe1 = Path.Combine(dir, "bin", "Win64_Shipping_Client", "Bannerlord.exe");
        var exe2 = Path.Combine(dir, "bin", "Win64_Shipping_Client", "Bannerlord.Native.exe");
        return File.Exists(exe1) || File.Exists(exe2);
    }

    private static string? DetectFromRunningProcess()
    {
        var targetProcNames = new[]
        {
            "Bannerlord.Native",
            "Bannerlord",
            "TaleWorlds.MountAndBlade.Launcher",
            "BLSE.Launcher",
            "Launcher.Native"
        };

        foreach (var name in targetProcNames)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                try
                {
                    if (procs.Length > 0)
                    {
                        var mainModule = procs[0].MainModule;
                        if (mainModule != null && !string.IsNullOrEmpty(mainModule.FileName))
                        {
                            var dir = Path.GetDirectoryName(mainModule.FileName);
                            if (!string.IsNullOrEmpty(dir))
                            {
                                var candidate = Path.GetFullPath(Path.Combine(dir, "..", ".."));
                                if (IsValidGameDir(candidate)) return candidate;
                            }
                        }
                    }
                }
                finally
                {
                    foreach (var p in procs)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
            catch { }
        }

        return null;
    }

    private static List<string> GetSteamLibraryRoots()
    {
        var libraries = new List<string>();
        var steamRoots = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            var regPath = GetWindowsSteamPath();
            if (!string.IsNullOrEmpty(regPath)) steamRoots.Add(regPath);
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                steamRoots.Add(Path.Combine(home, ".steam", "steam"));
                steamRoots.Add(Path.Combine(home, ".local", "share", "Steam"));
                // Flatpak Steam (common on Linux desktops / some SteamOS setups)
                steamRoots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
            }

            // Steam Deck MicroSD card standard mount points
            AddIfDirExists(libraries, "/run/media/mmcblk0p1");
            try
            {
                const string runMedia = "/run/media";
                if (Directory.Exists(runMedia))
                {
                    foreach (var userDir in Directory.GetDirectories(runMedia))
                    {
                        AddIfDirExists(libraries, userDir);
                        foreach (var subDir in Directory.GetDirectories(userDir))
                        {
                            AddIfDirExists(libraries, subDir);
                        }
                    }
                }
            }
            catch { }
        }

        foreach (var steamPath in steamRoots)
        {
            if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath)) continue;
            AddUniquePath(libraries, steamPath);

            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) continue;

            try
            {
                var text = File.ReadAllText(vdfPath);
                var matches = Regex.Matches(text, @"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase);
                foreach (Match match in matches)
                {
                    if (match.Groups.Count <= 1) continue;
                    var rawPath = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (!OperatingSystem.IsWindows())
                    {
                        rawPath = rawPath.Replace('\\', '/');
                    }
                    AddIfDirExists(libraries, rawPath);
                }
            }
            catch { }
        }

        return libraries;
    }

    private static void AddIfDirExists(List<string> list, string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
            {
                AddUniquePath(list, path);
            }
        }
        catch { }
    }

    private static void AddUniquePath(List<string> list, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!list.Any(existing => string.Equals(existing, path, comparison)))
        {
            list.Add(path);
        }
    }

    private static string? DetectFromSteamLibraries()
    {
        try
        {
            foreach (var lib in GetSteamLibraryRoots())
            {
                var candidate = Path.Combine(lib, "steamapps", "common", "Mount & Blade II Bannerlord");
                if (IsValidGameDir(candidate))
                {
                    return candidate;
                }

                // Some SteamOS SD cards mount directly at steamapps parent
                var directCandidate = Path.Combine(lib, "common", "Mount & Blade II Bannerlord");
                if (IsValidGameDir(directCandidate))
                {
                    return directCandidate;
                }
            }
        }
        catch { }

        return null;
    }

    private static string? DetectProtonCompatDataDir(string gameRoot)
    {
        // Check explicit Steam override env vars first
        var envCompat = Environment.GetEnvironmentVariable("STEAM_COMPAT_DATA_PATH");
        if (!string.IsNullOrEmpty(envCompat) && Directory.Exists(Path.Combine(envCompat, "pfx")))
        {
            return envCompat;
        }

        // 1. Check compatdata relative to the game's own Steam library (<lib>/steamapps/common/<game> -> ../../compatdata/261550)
        try
        {
            var localCompat = Path.GetFullPath(Path.Combine(gameRoot, "..", "..", "compatdata", BannerlordSteamAppId));
            if (Directory.Exists(Path.Combine(localCompat, "pfx")))
            {
                return localCompat;
            }
        }
        catch { }

        // 2. Fallback: search all known Steam libraries (Steam often keeps compatdata on internal NVMe even when game is on SD card)
        foreach (var lib in GetSteamLibraryRoots())
        {
            var candidate = Path.Combine(lib, "steamapps", "compatdata", BannerlordSteamAppId);
            if (Directory.Exists(Path.Combine(candidate, "pfx")))
            {
                return candidate;
            }
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? GetWindowsSteamPath()
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            {
                var steamPath = key?.GetValue("SteamPath")?.ToString();
                if (!string.IsNullOrEmpty(steamPath)) return steamPath;
            }

            using var lmKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam") ??
                              Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
            return lmKey?.GetValue("InstallPath")?.ToString();
        }
        catch
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? DetectFromRegistry()
    {
        var steamAppKeys = new[]
        {
            $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App {BannerlordSteamAppId}",
            $@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App {BannerlordSteamAppId}"
        };

        foreach (var subKeyPath in steamAppKeys)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subKeyPath) ?? Registry.CurrentUser.OpenSubKey(subKeyPath);
                var loc = key?.GetValue("InstallLocation")?.ToString();
                if (!string.IsNullOrEmpty(loc) && IsValidGameDir(loc)) return loc;
            }
            catch { }
        }

        try
        {
            using var gogKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games\1703662253") ??
                               Registry.LocalMachine.OpenSubKey(@"SOFTWARE\GOG.com\Games\1703662253");
            var gogPath = gogKey?.GetValue("path")?.ToString();
            if (!string.IsNullOrEmpty(gogPath) && IsValidGameDir(gogPath)) return gogPath;
        }
        catch { }

        var hives = new[] { Registry.LocalMachine, Registry.CurrentUser };
        var uninstallPaths = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        foreach (var hive in hives)
        {
            foreach (var unPath in uninstallPaths)
            {
                try
                {
                    using var unKey = hive.OpenSubKey(unPath);
                    if (unKey == null) continue;

                    foreach (var name in unKey.GetSubKeyNames())
                    {
                        using var appKey = unKey.OpenSubKey(name);
                        var dispName = appKey?.GetValue("DisplayName")?.ToString();
                        if (dispName != null && dispName.IndexOf("Mount & Blade II: Bannerlord", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var loc = appKey?.GetValue("InstallLocation")?.ToString();
                            if (!string.IsNullOrEmpty(loc) && IsValidGameDir(loc)) return loc;
                        }
                    }
                }
                catch { }
            }
        }

        return null;
    }

    private static string? DetectFromCurrentFolder()
    {
        try
        {
            var cur = AppDomain.CurrentDomain.BaseDirectory;
            if (IsValidGameDir(cur)) return cur;

            var parent = Path.GetFullPath(Path.Combine(cur, ".."));
            if (IsValidGameDir(parent)) return parent;

            var grandParent = Path.GetFullPath(Path.Combine(cur, "..", ".."));
            if (IsValidGameDir(grandParent)) return grandParent;
        }
        catch { }

        return null;
    }

    private static string? DetectFromAllDrives()
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) continue;
                if (!drive.IsReady) continue;

                var testPaths = new[]
                {
                    Path.Combine(drive.RootDirectory.FullName, "SteamLibrary", "steamapps", "common", "Mount & Blade II Bannerlord"),
                    Path.Combine(drive.RootDirectory.FullName, "Games", "SteamLibrary", "steamapps", "common", "Mount & Blade II Bannerlord"),
                    Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "Steam", "steamapps", "common", "Mount & Blade II Bannerlord"),
                    Path.Combine(drive.RootDirectory.FullName, "Program Files", "Steam", "steamapps", "common", "Mount & Blade II Bannerlord"),
                    Path.Combine(drive.RootDirectory.FullName, "Games", "Mount & Blade II Bannerlord")
                };

                foreach (var p in testPaths)
                {
                    if (IsValidGameDir(p)) return p;
                }
            }
        }
        catch { }

        return null;
    }
}
