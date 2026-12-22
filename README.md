# Bannerlord Watchdog

**Bannerlord Watchdog** is a real-time process monitor, crash interceptor, and culprit mod analyzer for **Mount & Blade II: Bannerlord** (v1.2.x – v1.3.x / v1.5.x+).

<p align="center">
  <img src="assets/watchdog-startup.gif" alt="Bannerlord Watchdog Startup" width="840" />
</p>

It combines two lightweight components communicating over a Windows Named Pipe (`BannerlordWatchdogPipe_v1`):

1. **External Sentinel CLI (`BannerlordWatchdog.exe`, .NET 8)** — watches the game process from outside, streams live engine & mod telemetry, detects main-thread deadlocks/freezes (with automatic `.dmp` snapshots), parses native C++ crashes & `rgl_log_*.txt`, generates standalone HTML/JSON crash reports, and offers a 1-click recovery menu.
2. **In-Game SubModule (`BannerlordWatchdog`, .NET Standard 2.0 / BLSE compatible)** — runs inside Bannerlord's CLR, tracks every lifecycle phase, intercepts unhandled exceptions and unobserved async tasks, unwraps **Harmony v2** patches across the full call stack, correlates broken `.xml` assets via `AssetLoader` tail logs, and maps crashing DLLs back to their canonical `SubModule.xml` module IDs.

---

## Key Features

- **Multi-Layer Culprit Detection**
  - **Direct stack attribution:** maps non-official assemblies directly to their `SubModule.xml` `<Id>` and `<Name>` (works for both `Modules/` and Steam Workshop mods).
  - **Harmony v2 inspection:** unwraps dynamic `*_Patch` wrappers via `Harmony.GetOriginalMethod`, reads `owner`, `priority`, and `index` across every stack frame, and identifies crashing Transpilers, Prefixes, and Postfixes.
  - **Broken XML & asset correlation:** extracts `XmlException.SourceUri` and correlates the last `AssetLoader` (`opening <path>`) ring-buffer entries to pinpoint the exact mod and malformed `.xml` file even when zero mod frames appear in the stack trace.
  - **Early native/config crash diagnostics:** validates `LauncherData.xml` and reads the latest `rgl_log_*.txt` from `C:\ProgramData\Mount and Blade II Bannerlord\logs` when the game dies before CLR initializes.
- **Interactive Recovery Menu**
  - `[1]` Open the interactive dark-mode HTML crash report in your default browser.
  - `[2]` Disable the culprit mod in `LauncherData.xml` (with confirmation prompt).
  - `[3]` Open the culprit mod folder in File Explorer (supports Steam Workshop folders).
  - `[4]` Restart Bannerlord directly with active monitoring.
  - `[5]` Open the `reports/` folder.
- **Standalone HTML & JSON Reports**
  - Calibrated 20-segment confidence meter, frame-by-frame Call Stack Inspector (`Frames` / `Raw` toggle), Harmony patches table, deduplicated **User mods** vs **Official & runtime** filter, searchable Engine & XML tail logs, and 1-click **Copy Markdown** for Discord / Nexus Mods bug reports.
- **Freeze Detection & Live MiniDump**
  - Tracks main-thread heartbeat (`Phase`, `RAM`, `Thread ID` in the window title) and automatically captures a live MiniDump (`.dmp`) if the game freezes for over 20 seconds.
- **Zero-Configuration Auto-Detection**
  - Automatically locates Bannerlord across all Steam `libraryfolders.vdf` libraries, Windows Uninstall Registry (`Steam App 261550`), GOG Galaxy, running game processes, or fixed drives.

---

## Quick Start (Release Archive)

1. Download and extract the release archive anywhere (or drop it into your Bannerlord root folder).
2. Copy `Modules\BannerlordWatchdog` into your game's `Modules\` folder:
   ```text
   <Bannerlord Root>\Modules\BannerlordWatchdog
   ```
   *(If you skip this step, `BannerlordWatchdog.exe` will auto-deploy the module on first launch.)*
3. Enable **Bannerlord Watchdog** in the Bannerlord Launcher.
4. Run **`BannerlordWatchdog.exe`** — it starts immediately in Background Watcher mode and attaches automatically when you launch the game through Steam, BLSE, or the Launcher.

### Command-Line Options

```text
BannerlordWatchdog.exe [options]

  --watch,  -w       Run in background Watcher mode (default)
  --launch, -l       Launch Bannerlord directly with active monitoring
  --path <path>      Specify custom path to Mount & Blade II Bannerlord
  --deploy, -d       Force deploy module files into game Modules/ directory
  --help,   -h       Show help message
```

---

## Project Structure

```text
bannerlord-watchdog/
├── Bannerlord.Watchdog.sln
├── Directory.Build.props                  # Auto-detects local Bannerlord installation for TaleWorlds DLL refs
├── assets/
│   └── watchdog-startup.gif               # Terminal startup preview
├── src/
│   ├── Bannerlord.Watchdog.Shared/        # Shared DTOs & Named Pipe IPC client/server (netstandard2.0;net8.0)
│   ├── Bannerlord.Watchdog.SubModule/     # In-game telemetry, Harmony & XML crash interceptor (netstandard2.0)
│   └── Bannerlord.Watchdog.Cli/           # Standalone Windows sentinel CLI & HTML report generator (net8.0-windows)
├── tests/
│   └── WatchdogCrashTester/               # Optional intentionally broken test SubModule (5 crash scenarios)
└── scripts/
    ├── build.bat                          # One-click Windows build
    ├── build.ps1                          # Full Release build & packaging into dist/
    └── deploy-to-game.ps1                 # Copies SubModule directly into game Modules/
```

---

## Building from Source

Requirements: **.NET 8 SDK** and a local Bannerlord installation (for compiling against `TaleWorlds.*.dll`).

```powershell
# Build solution and package CLI + SubModule into dist/
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1

# Deploy SubModule directly into your detected Bannerlord Modules/ directory
powershell -ExecutionPolicy Bypass -File .\scripts\deploy-to-game.ps1
```

---

## Optional Crash Tester (`WatchdogCrashTester`)

An optional, intentionally broken SubModule is included in `tests/WatchdogCrashTester` (and inside `Optional_CrashTester/` in the release archive) so you can verify that Watchdog catches all 5 error classes in-game:

| Hotkey | `test_mode.txt` | Scenario |
|---|---|---|
| `F6` | `1` | Direct `NullReferenceException` in mod assembly |
| `F7` | `2` | Malformed XML (`XmlException` on `ModuleData/broken_items.xml`) |
| `F8` | `3` | Non-fatal `UnobservedTaskException` (game stays alive; fatal hook stays active) |
| `F9` | `4` | Live Harmony Prefix patch crash (`IndexOutOfRangeException`) |
| `F10` | `5` | Nested fatal `DivideByZeroException` wrapped in `InvalidOperationException` |

See `tests/WatchdogCrashTester/README.txt` for installation and removal instructions.
