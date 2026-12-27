using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Bannerlord.Watchdog.Cli.Ui;
using Bannerlord.Watchdog.Shared.Ipc;

namespace Bannerlord.Watchdog.Cli;

public static class Program
{
    public static async Task Main(string[] args)
    {
        bool isHelp = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--help", StringComparison.OrdinalIgnoreCase) || args[i].Equals("-h", StringComparison.OrdinalIgnoreCase))
            {
                isHelp = true;
                break;
            }
        }

        ConsoleRenderer.PrintBanner(animate: !isHelp);
        if (isHelp)
        {
            PrintHelp();
            return;
        }

        string? explicitPath = null;
        bool launchDirectly = false;
        bool doDeploy = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--launch", StringComparison.OrdinalIgnoreCase) || args[i].Equals("-l", StringComparison.OrdinalIgnoreCase))
            {
                launchDirectly = true;
            }
            else if (args[i].Equals("--watch", StringComparison.OrdinalIgnoreCase) || args[i].Equals("-w", StringComparison.OrdinalIgnoreCase))
            {
                launchDirectly = false;
            }
            else if (args[i].Equals("--deploy", StringComparison.OrdinalIgnoreCase) || args[i].Equals("-d", StringComparison.OrdinalIgnoreCase))
            {
                doDeploy = true;
            }
            else if (args[i].Equals("--path", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                explicitPath = args[++i];
            }
        }

        if (OperatingSystem.IsLinux())
        {
            var distro = BannerlordDetector.IsSteamOs() ? "SteamOS (Steam Deck / Proton)" : "Linux (Proton)";
            ConsoleRenderer.PrintStatus($"Platform: {distro}", ConsoleColor.Cyan);
        }

        ConsoleRenderer.PrintStatus("Scanning for Mount & Blade II: Bannerlord installation...", ConsoleColor.Cyan);
        var gameInfo = BannerlordDetector.DetectGame(explicitPath);

        if (gameInfo == null)
        {
            ConsoleRenderer.PrintStatus("[ERROR] Could not automatically locate Bannerlord game directory.", ConsoleColor.Red);
            Console.WriteLine("Specify the path manually using: --path \"<path to game folder>\"");
            if (!Console.IsInputRedirected)
            {
                Console.WriteLine("Press any key to exit...");
                Console.ReadKey();
            }
            return;
        }

        ConsoleRenderer.PrintStatus($"Found game: {gameInfo.RootDir}", ConsoleColor.Green);
        ConsoleRenderer.PrintStatus($"Executable: {Path.GetFileName(gameInfo.ExePath)}", ConsoleColor.Green);
        if (gameInfo.IsProton)
        {
            ConsoleRenderer.PrintStatus($"Proton prefix: {gameInfo.ProtonCompatDataDir}", ConsoleColor.Cyan);
            if (!OperatingSystem.IsWindows())
            {
                ConsoleRenderer.PrintStatus("[NOTE] On SteamOS/Linux, live in-game Named Pipe IPC requires running BannerlordWatchdog.exe inside the same Proton prefix (see scripts/run-steamos.sh).", ConsoleColor.Yellow);
            }
        }
        if (gameInfo.HasBlse)
        {
            ConsoleRenderer.PrintStatus($"BLSE detected: {gameInfo.BlseExePath}", ConsoleColor.Magenta);
        }

        // Check if Watchdog SubModule is installed in Modules/
        var watchdogModulePath = Path.Combine(gameInfo.ModulesDir, "BannerlordWatchdog");
        if (!Directory.Exists(watchdogModulePath) || doDeploy)
        {
            ConsoleRenderer.PrintStatus($"[Deploy] Installing in-game module to {watchdogModulePath}...", ConsoleColor.Yellow);
            DeploySubModule(gameInfo);
        }

        // Start Named Pipe Server
        using var pipeServer = new NamedPipeLogServer();
        pipeServer.Start();

        using var watchdog = new ProcessWatchdog(gameInfo, pipeServer);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (s, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
            ConsoleRenderer.PrintStatus("Shutting down monitor...", ConsoleColor.Yellow);
        };

        try
        {
            await watchdog.RunAsync(launchDirectly, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Graceful exit
        }

        ConsoleRenderer.PrintStatus("Watchdog monitor stopped.", ConsoleColor.Cyan);
    }

    private static void DeploySubModule(GameInstallationInfo gameInfo)
    {
        try
        {
            var targetDir = Path.Combine(gameInfo.ModulesDir, "BannerlordWatchdog");
            var targetBinDir = Path.Combine(targetDir, "bin", "Win64_Shipping_Client");
            Directory.CreateDirectory(targetBinDir);

            var sourceDirs = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ModulePackage"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Bannerlord.Watchdog.SubModule", "bin", "Debug", "netstandard2.0"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory)
            };

            string? foundDir = null;
            foreach (var s in sourceDirs)
            {
                if (File.Exists(Path.Combine(s, "Bannerlord.Watchdog.SubModule.dll")))
                {
                    foundDir = s;
                    break;
                }
            }

            if (foundDir != null)
            {
                var xmlSource = Path.Combine(foundDir, "SubModule.xml");
                if (File.Exists(xmlSource))
                {
                    File.Copy(xmlSource, Path.Combine(targetDir, "SubModule.xml"), true);
                }

                var allowedDlls = new[]
                {
                    "Bannerlord.Watchdog.SubModule.dll",
                    "Bannerlord.Watchdog.Shared.dll"
                };

                foreach (var dllName in allowedDlls)
                {
                    var source = Path.Combine(foundDir, dllName);
                    if (File.Exists(source))
                    {
                        var dest = Path.Combine(targetBinDir, dllName);
                        File.Copy(source, dest, true);
                    }
                }

                ConsoleRenderer.PrintStatus($"[OK] Module successfully deployed to: {targetDir}", ConsoleColor.Green);
            }
            else
            {
                ConsoleRenderer.PrintStatus("[WARNING] SubModule binaries not found near .exe. Run scripts/build.bat for a full build.", ConsoleColor.Yellow);
            }
        }
        catch (Exception ex)
        {
            ConsoleRenderer.PrintStatus($"[Deploy Error] {ex.Message}", ConsoleColor.Red);
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(@"
Usage: BannerlordWatchdog.exe [options]

Options:
  --watch,  -w       Run in background Watcher mode (default)
  --launch, -l       Launch Bannerlord directly with active monitoring
  --path <path>      Specify custom path to Mount & Blade II Bannerlord
  --deploy, -d       Force deploy module files into game Modules/ directory
  --help,   -h       Show this help message
");
    }
}
