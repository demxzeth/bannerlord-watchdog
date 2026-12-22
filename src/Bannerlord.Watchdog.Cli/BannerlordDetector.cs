using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
    public bool HasBlse { get; set; }
    public string? BlseExePath { get; set; }
}

public static class BannerlordDetector
{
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
        if (root == null)
        {
            root = DetectFromRegistry();
        }

        // 6. Current directory or parent folder (if exe is dropped in game folder)
        if (root == null)
        {
            root = DetectFromCurrentFolder();
        }

        // 7. Dynamic scan across all fixed drives on the user's PC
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

        var myDocs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var launcherData = Path.Combine(myDocs, "Mount and Blade II Bannerlord", "Configs", "LauncherData.xml");

        return new GameInstallationInfo
        {
            RootDir = root,
            BinDir = binDir,
            ExePath = exePath,
            ModulesDir = modulesDir,
            LauncherDataPath = File.Exists(launcherData) ? launcherData : null,
            HasBlse = hasBlse,
            BlseExePath = hasBlse ? blsePath : null
        };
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
                if (procs.Length > 0)
                {
                    var mainModule = procs[0].MainModule;
                    if (mainModule != null && !string.IsNullOrEmpty(mainModule.FileName))
                    {
                        var dir = Path.GetDirectoryName(mainModule.FileName);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            // Typically: <GameRoot>\bin\Win64_Shipping_Client
                            var candidate = Path.GetFullPath(Path.Combine(dir, @"..\.."));
                            if (IsValidGameDir(candidate)) return candidate;
                        }
                    }
                }
            }
            catch { }
        }

        return null;
    }

    private static string? DetectFromSteamLibraries()
    {
        try
        {
            string? steamPath = null;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            {
                steamPath = key?.GetValue("SteamPath")?.ToString();
            }

            if (string.IsNullOrEmpty(steamPath))
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam") ??
                                Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
                steamPath = key?.GetValue("InstallPath")?.ToString();
            }

            if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath))
            {
                return null;
            }

            var libraries = new List<string> { steamPath };

            // Parse libraryfolders.vdf for any external libraries on other drives
            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                var text = File.ReadAllText(vdfPath);
                var matches = Regex.Matches(text, @"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase);
                foreach (Match match in matches)
                {
                    if (match.Groups.Count > 1)
                    {
                        var rawPath = match.Groups[1].Value.Replace(@"\\", @"\");
                        if (Directory.Exists(rawPath) && !libraries.Contains(rawPath))
                        {
                            libraries.Add(rawPath);
                        }
                    }
                }
            }

            foreach (var lib in libraries)
            {
                var candidate = Path.Combine(lib, "steamapps", "common", "Mount & Blade II Bannerlord");
                if (IsValidGameDir(candidate))
                {
                    return candidate;
                }
            }
        }
        catch { }

        return null;
    }

    private static string? DetectFromRegistry()
    {
        // 1. Direct Steam App ID 261550
        var steamAppKeys = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 261550",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 261550"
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

        // 2. GOG Galaxy (ID 1703662253)
        try
        {
            using var gogKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games\1703662253") ??
                               Registry.LocalMachine.OpenSubKey(@"SOFTWARE\GOG.com\Games\1703662253");
            var gogPath = gogKey?.GetValue("path")?.ToString();
            if (!string.IsNullOrEmpty(gogPath) && IsValidGameDir(gogPath)) return gogPath;
        }
        catch { }

        // 3. Iterate Uninstall registry for DisplayName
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

            var grandParent = Path.GetFullPath(Path.Combine(cur, @"..\.."));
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
