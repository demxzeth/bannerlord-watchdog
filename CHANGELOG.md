# Changelog

All notable changes to **Bannerlord Watchdog** are documented in this file.

## [2.1.0] — 2026-12-27

### Added
- **SteamOS / Steam Deck & Linux (Proton) support**
  - Switched `Bannerlord.Watchdog.Cli` target framework to cross-platform `net8.0` with proper `OperatingSystem.IsWindows()` guards.
  - Cross-platform auto-detection in `BannerlordDetector`: scans native Steam paths, Flatpak Steam (`~/.var/app/com.valvesoftware.Steam`), and Steam Deck SD card (`/run/media/mmcblk0p1`), plus Proton prefix `compatdata/261550/pfx` for `LauncherData.xml` and engine logs.
  - Added Linux `/proc/<pid>/cmdline` process detection in `ProcessWatchdog`.
  - Enabled native ANSI TrueColor output on Linux/SteamOS (respects `NO_COLOR` and `TERM=dumb`).
  - Added `xdg-open` support for opening HTML reports, mod folders, reports directory, and launching Bannerlord via `steam://rungameid/261550`.
  - Added `scripts/build-steamos.sh` (native `linux-x64` build & packaging) and `scripts/run-steamos.sh` (native runner + `--proton` mode for live Windows Named Pipe IPC inside Proton prefix `261550`).

### Fixed (Code Audit)
- **SubModule & Shared**
  - `ModAssemblyMapper`: skip dynamic assemblies (`asm.IsDynamic`), unify official module IDs (`SandBox`, `StoryMode`, `CustomBattle`, `BirthAndDeath`, `NavalDLC`), normalize path separators, deduplicate Harmony patches, add `Postfix`/`Finalizer` fallback, resolve canonical `SubModule.xml` `<Id>`/`<Name>` from patch assembly paths, and widen `AssetLoader` correlation window with timestamp recency checks.
  - `HarmonyCulpritDetector`: thread-safe lazy initialization retry until `GetPatchInfo` resolves; added `GetPatchDetailsForMethod`.
  - `GlobalExceptionHandler`: volatile crash phase tracking and short `report.Id` suffix in emergency JSON filenames.
  - `WatchdogSubModule`: clean disposal and state reset in `OnSubModuleUnloaded`.
  - `NamedPipeLogClient`: thread-safe UTF-8 writer (no BOM), `TryPeek`/`TryDequeue` delivery semantics, `volatile _isDisposed`, and graceful `Join(1500)` shutdown.
  - `NamedPipeLogServer`: asynchronous pipe accept (`PipeOptions.Asynchronous` + `WaitForConnectionAsync`), eliminated double JSON parsing, cleaner shutdown thread join, reduced polling delay to 50 ms.
- **CLI**
  - `ProcessWatchdog`: implemented `IDisposable`, added `_stateLock` & `_lastHandledCrashPid`, moved `ReplaceTrackedProcess(null)` before the recovery menu, suppressed live logs while the menu is open, guarded process accessors against `Win32Exception`, added emergency report fallback loading (`WatchdogReports/crash_*.json`), wrapped game launch in `try/catch`, and switched log tailing to 64 KB `Seek`-based reading with a 25-line ring queue.
  - `ModManager`: added path traversal / rooted path guard in `GetModDirectory`, one-time `.watchdog.bak` backup, and atomic `.tmp` replacement when updating `LauncherData.xml`.
  - `MiniDumpWriter`: guarded Windows-only P/Invoke calls with a safe cross-platform stub.
  - `JsonReportGenerator`: sanitized `report.Id` (`SanitizeIdSegment`) and guarded against `null`/short IDs.
  - `HtmlReportGenerator`: sanitized `report.Id`, added null guards for collections, fixed Markdown copy newlines (`\\n` bug), added `document.execCommand('copy')` fallback for `file://` URLs, supported localized stack trace prefixes (`at `, `в `, `bei `, `à `, `en `, `in `, `em `), avoided double `ShortenPath` on multi-DLL mods while keeping full tooltip paths, aligned tab badge counts, and normalized `/` vs `\`.
  - `InteractiveRecoveryMenu`: handle EOF (`Console.ReadLine() == null`) cleanly in main menu and disable-mod confirmation prompt.
  - `Program`: guarded `Console.ReadKey()` with `!Console.IsInputRedirected`, switched `DeploySubModule` to an explicit DLL allowlist (`Bannerlord.Watchdog.SubModule.dll`, `Bannerlord.Watchdog.Shared.dll`), wrapped `watchdog` in `using`, and removed the duplicate `--help` branch.
- **Test Mod (`WatchdogCrashTester`)**
  - Dynamic parameter array sizing when invoking `Harmony.Patch(...)` via reflection.

### Notes
- **SteamOS IPC note:** Native Linux `NamedPipeServerStream` and Proton's `wineserver` Named Pipes cannot connect directly. For live in-game telemetry over IPC on SteamOS/Linux, run `BannerlordWatchdog.exe` inside Bannerlord's Proton prefix using `./scripts/run-steamos.sh --proton`. Running the native Linux binary still monitors the process, parses Proton `rgl_log_*.txt`, manages `LauncherData.xml`, and opens reports via `xdg-open`.

---

## [2.0.0] — 2026-12-22

### Added
- Initial public release of **Bannerlord Watchdog** (`BannerlordWatchdog.exe` + `BannerlordWatchdog` SubModule).
- Multi-layer culprit detection: direct stack attribution, Harmony v2 wrapper unwrapping, `XmlException.SourceUri` + `AssetLoader` correlation, and early native/config diagnostics.
- Interactive recovery menu (`[0–5]`) and standalone dark-mode HTML/JSON crash reports with Copy Markdown support.
- Freeze detection (>20s) with automatic MiniDump capture on Windows.
- Monochrome ASCII wolf startup animation.
- Optional `WatchdogCrashTester` SubModule with 5 verified scenarios (`F6`–`F10`).

---

## Installation Guide

### Windows

#### From Release Archive
1. Download and extract the release archive anywhere (or directly into your Bannerlord folder).
2. Copy `Modules\BannerlordWatchdog` into:
   ```text
   <Bannerlord Root>\Modules\BannerlordWatchdog
   ```
   *(If skipped, `BannerlordWatchdog.exe` auto-deploys the module on first run.)*
3. Open the Bannerlord Launcher and enable **Bannerlord Watchdog**.
4. Run `BannerlordWatchdog.exe` (starts in Background Watcher mode by default and attaches automatically when you launch via Steam, BLSE, or the Launcher).

#### Building from Source (Windows)
Requirements: **.NET 8 SDK** and a local Bannerlord installation.
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
powershell -ExecutionPolicy Bypass -File .\scripts\deploy-to-game.ps1
```

---

### SteamOS / Steam Deck

#### 1. Install the In-Game SubModule
Copy `Modules/BannerlordWatchdog` from the release archive into Bannerlord's `Modules/` folder:
```text
~/.local/share/Steam/steamapps/common/Mount & Blade II Bannerlord/Modules/BannerlordWatchdog
```
*(or `/run/media/mmcblk0p1/steamapps/common/Mount & Blade II Bannerlord/Modules/BannerlordWatchdog` if installed on the SD card; Flatpak Steam uses `~/.var/app/com.valvesoftware.Steam/.local/share/Steam/...`.)*

Enable **Bannerlord Watchdog** in the Bannerlord Launcher.

#### 2. Choose Your Run Mode

- **Mode A — Live In-Game Telemetry (Recommended via Proton):**
  Runs `BannerlordWatchdog.exe` inside Bannerlord's Proton prefix (`AppID 261550`) so the Named Pipe IPC (`BannerlordWatchdogPipe_v1`) connects directly to the game.
  ```bash
  chmod +x ./scripts/run-steamos.sh
  ./scripts/run-steamos.sh --proton /path/to/BannerlordWatchdog.exe
  ```

- **Mode B — Native Linux CLI Monitor:**
  Monitors the Bannerlord process via `/proc`, reads Proton `rgl_log_*.txt`, manages `LauncherData.xml` inside `compatdata/261550/pfx`, and opens HTML reports with `xdg-open`.
  ```bash
  # Build native linux-x64 binary (requires .NET 8 SDK)
  chmod +x ./scripts/build-steamos.sh ./scripts/run-steamos.sh
  ./scripts/build-steamos.sh

  # Run native monitor
  ./dist-linux/run-steamos.sh
  ```

> **Note:** On SteamOS, live MiniDump (`.dmp`) capture is disabled because it relies on Windows `dbghelp.dll`.

---

### Linux (Desktop + Proton)

1. Install the **.NET 8 SDK** if building from source:
   ```bash
   # Official install script
   curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0
   ```
2. Copy `Modules/BannerlordWatchdog` into your Steam library's `Mount & Blade II Bannerlord/Modules/` directory and enable **Bannerlord Watchdog** in the launcher.
3. Build or run using the same helper scripts as SteamOS:
   - **With live Named Pipe IPC (inside Proton prefix `261550`):**
     ```bash
     ./scripts/run-steamos.sh --proton /path/to/BannerlordWatchdog.exe
     ```
   - **As a native Linux process:**
     ```bash
     ./scripts/build-steamos.sh
     ./dist-linux/run-steamos.sh
     ```

---

### Command-Line Options

```text
BannerlordWatchdog [options]

  --watch,  -w       Run in background Watcher mode (default)
  --launch, -l       Launch Bannerlord directly with active monitoring
  --path <path>      Specify custom path to Mount & Blade II Bannerlord
  --deploy, -d       Force deploy module files into game Modules/ directory
  --help,   -h       Show help message
```
