using System;
using System.Diagnostics;
using System.IO;
using Bannerlord.Watchdog.Cli.Reporting;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.Cli.Ui;

public static class InteractiveRecoveryMenu
{
    public static void ShowCrashPrompt(
        CrashReportDto report,
        GameInstallationInfo gameInfo,
        ModManager modManager,
        Action onRestartGame)
    {
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine();
        Console.WriteLine("┌──────────────────────────────────────────────────────────────────────────────────────┐");
        Console.WriteLine("│                            CRASH DETECTED & ANALYZED                                 │");
        Console.WriteLine("└──────────────────────────────────────────────────────────────────────────────────────┘");
        Console.ResetColor();

        Console.ForegroundColor = ConsoleColor.Gray;
        Console.WriteLine($"  Exception  : {report.ExceptionType}");
        Console.WriteLine($"  Message    : {report.Message}");
        Console.WriteLine($"  Game Phase : {report.PhaseAtCrash}");

        if (!string.IsNullOrEmpty(report.CulpritModId))
        {
            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine($"\n  Culprit    : [{report.CulpritModName ?? report.CulpritModId}] (Confidence: {(int)(report.CulpritConfidence * 100)}%)");
            Console.ForegroundColor = ConsoleColor.Gray;
            Console.WriteLine($"  Reason     : {report.CulpritReason}");
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Gray;
            Console.WriteLine("\n  Note       : No specific third-party mod pinpointed (possible native engine, config, or XML error).");
        }

        var outputDir = "reports";
        var htmlPath = HtmlReportGenerator.Generate(report, outputDir);
        var jsonPath = JsonReportGenerator.Save(report, outputDir);

        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"\n  HTML report : {Path.GetFullPath(htmlPath)}");
        Console.WriteLine($"  JSON dump   : {Path.GetFullPath(jsonPath)}");
        Console.ResetColor();

        bool exitMenu = false;
        while (!exitMenu)
        {
            const int innerWidth = 75;
            const string headerTitle = " RECOVERY ACTIONS ";
            int leftRule = (innerWidth - headerTitle.Length) / 2;
            int rightRule = innerWidth - headerTitle.Length - leftRule;

            string BoxLine(string text)
            {
                if (text.Length > innerWidth - 2)
                    text = text.Substring(0, innerWidth - 5) + "...";
                return "  │ " + text.PadRight(innerWidth - 2) + " │";
            }

            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"\n  ┌{new string('─', leftRule)}{headerTitle}{new string('─', rightRule)}┐");
            Console.ForegroundColor = ConsoleColor.Gray;
            Console.WriteLine(BoxLine("[1] Open interactive HTML crash report in browser"));
            if (!string.IsNullOrEmpty(report.CulpritModId))
            {
                Console.WriteLine(BoxLine($"[2] Disable culprit mod [{report.CulpritModId}] in LauncherData.xml"));
                Console.WriteLine(BoxLine("[3] Open culprit mod folder in File Explorer"));
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine(BoxLine("[2] Disable culprit mod in LauncherData.xml (N/A - Core/Engine error)"));
                Console.WriteLine(BoxLine("[3] Open culprit mod folder in File Explorer (N/A - Core/Engine error)"));
                Console.ForegroundColor = ConsoleColor.Gray;
            }
            Console.WriteLine(BoxLine("[4] Restart Bannerlord with monitoring"));
            Console.WriteLine(BoxLine("[5] Open crash reports folder in File Explorer"));
            Console.WriteLine(BoxLine("[0] Continue waiting for next game launch"));
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"  └{new string('─', innerWidth)}┘");
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write("\n  Select action [0-5]: ");
            Console.ResetColor();

            var rawInput = Console.ReadLine();
            if (rawInput == null)
            {
                Console.WriteLine("\n  [INFO] Input stream closed (EOF); exiting recovery menu.");
                break;
            }

            var key = rawInput.Trim();
            switch (key)
            {
                case "1":
                    OpenHtmlReport(htmlPath);
                    break;
                case "2":
                    if (!string.IsNullOrEmpty(report.CulpritModId))
                    {
                        Console.ForegroundColor = ConsoleColor.White;
                        Console.Write($"  Confirm disabling [{report.CulpritModId}] in LauncherData.xml? [y/N]: ");
                        Console.ResetColor();
                        var confirmRaw = Console.ReadLine();
                        if (confirmRaw == null)
                        {
                            Console.WriteLine("\n  [CANCELLED] Input stream closed (EOF); LauncherData.xml left unchanged.");
                            return;
                        }

                        var confirm = confirmRaw.Trim();
                        if (string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(confirm, "yes", StringComparison.OrdinalIgnoreCase))
                        {
                            var ok = modManager.DisableModInLauncherData(report.CulpritModId);
                            if (ok)
                            {
                                Console.ForegroundColor = ConsoleColor.White;
                                Console.WriteLine($"  [OK] Mod [{report.CulpritModId}] disabled in LauncherData.xml.");
                            }
                            else
                            {
                                Console.ForegroundColor = ConsoleColor.Gray;
                                Console.WriteLine("  [WARN] Could not update LauncherData.xml (mod ID not found or file locked).");
                            }
                            Console.ResetColor();
                        }
                        else
                        {
                            Console.ForegroundColor = ConsoleColor.DarkGray;
                            Console.WriteLine("  [CANCELLED] LauncherData.xml left unchanged.");
                            Console.ResetColor();
                        }
                    }
                    else
                    {
                        Console.WriteLine("  [INFO] No third-party culprit mod identified to disable.");
                    }
                    break;
                case "3":
                    if (!string.IsNullOrEmpty(report.CulpritModId))
                    {
                        if (!modManager.OpenModFolderInExplorer(report.CulpritModId))
                        {
                            Console.ForegroundColor = ConsoleColor.Gray;
                            Console.WriteLine($"  [WARN] Could not locate folder for mod [{report.CulpritModId}].");
                            Console.ResetColor();
                        }
                    }
                    else
                    {
                        Console.WriteLine("  [INFO] No third-party culprit mod folder to open.");
                    }
                    break;
                case "4":
                    Console.WriteLine("\n  [Restart] Launching Bannerlord...");
                    onRestartGame();
                    exitMenu = true;
                    break;
                case "5":
                    try
                    {
                        var fullOutputDir = Path.GetFullPath(outputDir);
                        Directory.CreateDirectory(fullOutputDir);
                        OpenWithSystemDefault(fullOutputDir, isFolder: true);
                        Console.WriteLine($"  [Reports] Opened reports folder: {fullOutputDir}");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"  [Error] Could not open reports folder: {ex.Message}");
                    }
                    break;
                case "0":
                    exitMenu = true;
                    break;
                default:
                    Console.WriteLine("  Unknown option. Please choose [0-5].");
                    break;
            }
        }
    }

    private static void OpenHtmlReport(string path)
    {
        try
        {
            OpenWithSystemDefault(Path.GetFullPath(path), isFolder: false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  [Browser Error] {ex.Message}");
        }
    }

    private static void OpenWithSystemDefault(string fullPath, bool isFolder)
    {
        if (OperatingSystem.IsWindows())
        {
            if (isFolder)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{fullPath}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = fullPath,
                    UseShellExecute = true
                });
            }
        }
        else
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "xdg-open",
                ArgumentList = { fullPath },
                UseShellExecute = false
            });
        }
    }
}
