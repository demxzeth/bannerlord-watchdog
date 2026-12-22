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

## Optional Crash Tester (`WatchdogCrashTester`) & Verified Test Results

An optional, intentionally broken SubModule is included in `tests/WatchdogCrashTester` (and inside `Optional_CrashTester/` in the release archive) to verify all 5 crash and error detection pipelines against live Bannerlord (`v1.5.7.125802`).

<p align="center">
  <img src="assets/crash-report-preview.png" alt="Bannerlord Watchdog HTML Crash Report" width="840" />
</p>

| Hotkey | `test_mode.txt` | Scenario | Culprit Resolution Pipeline | Confidence |
|---|---|---|---|---|
| `F6` | `1` | Direct `NullReferenceException` in mod assembly | Stack frame assembly → `SubModule.xml` `<Id>` / `<Name>` | `95%` |
| `F7` | `2` | Malformed XML (`XmlException` on `broken_items.xml`) | `XmlException.SourceUri` + `AssetLoader` tail log (`opening ...`) → `SubModule.xml` | `90–95%` |
| `F8` | `3` | Non-fatal `UnobservedTaskException` on background `Task` | Live `[AsyncTask]` IPC log + stack trace; game stays alive & fatal hook remains armed | Live log |
| `F9` | `4` | Live Harmony v2 Prefix patch crash (`IndexOutOfRangeException`) | Mod frame attribution + `Harmony.GetOriginalMethod` wrapper unwrap across all frames | `95%` |
| `F10` | `5` | Nested fatal `DivideByZeroException` inside `InvalidOperationException` | `UnhandledException` + `InnerException` capture + emergency JSON & HTML report | `95%` |

### Detailed Test Breakdown

<details>
<summary><strong>Test 1 (F6) — Direct NullReferenceException in Mod Assembly</strong></summary>

- **Trigger:** Unhandled dereference of a `null` string inside `WatchdogCrashTester.CrashTesterSubModule.Error1_NullReferenceCrash()` on a dedicated thread.
- **Recorded by Watchdog:**
  ```text
  ALERT [CRASH INTERCEPTED] System.NullReferenceException -> Culprit: Watchdog Crash Tester (INTENTIONALLY BROKEN)
  Exception  : System.NullReferenceException
  Message    : Object reference not set to an instance of an object.
  Game Phase : MainMenu | Game: v1.5.7.125802 | Memory: 4019 MB
  Culprit    : Watchdog Crash Tester (INTENTIONALLY BROKEN) (Confidence: 95%)
  ```
- **Where the culprit was found:** Frame `#0` of the managed call stack (`WatchdogCrashTester.CrashTesterSubModule.<>c__DisplayClass9_0.<Error1_NullReferenceCrash>b__0`). `ModAssemblyMapper` walked up from `WatchdogCrashTester.dll` to `SubModule.xml`, resolved `<Id value="WatchdogCrashTester" />`, and wired option `[2]` to disable it in `LauncherData.xml`.

</details>

<details>
<summary><strong>Test 2 (F7) — Malformed XML Asset (Zero Mod Frames on Stack)</strong></summary>

- **Trigger:** `XmlDocument.Load()` parsing an intentionally broken `ModuleData\broken_items.xml` (unclosed `<Weapon>` tag, line 8 pos 5), preceded by the standard engine log `opening <path>`. Because the JIT inlined the call, the stack contained only `System.Xml.*` and `System.Threading.*` — matching real Bannerlord `MBObjectManager` XML crashes.
- **Recorded by Watchdog:**
  - `TailLogBuffer` buffered `[Debug] [AssetLoader] opening Y:\...\Modules\WatchdogCrashTester\ModuleData\broken_items.xml` without false-positive filtering.
  - `GlobalExceptionHandler` captured `System.Xml.XmlException: Name cannot begin with the '<' character, hexadecimal value 0x3C. Line 8, position 5.`
- **Where the culprit was found:** Two-layer fallback in `ModAssemblyMapper`: (1) `XmlException.SourceUri` resolved the local XML path directly to `SubModule.xml` (`95%` confidence), and (2) `TailLogBuffer` correlated the most recent `AssetLoader` `opening ...` entry outside official modules (`90%` confidence) for cases where Bannerlord loads XML via `StringReader`.

</details>

<details>
<summary><strong>Test 3 (F8) — Non-Fatal UnobservedTaskException (×3 Consecutive Runs)</strong></summary>

- **Trigger:** Background `Task.Run()` throwing `InvalidOperationException("Simulated background mod task failure")`, followed by forced `GC.Collect()` + `GC.WaitForPendingFinalizers()` three times in a row.
- **Recorded by Watchdog:**
  ```text
  [16:45:16.360] ERROR [AsyncTask] Unobserved task exception (InvalidOperationException): Simulated background mod task failure (WatchdogCrashTester Error #3).
    at WatchdogCrashTester.CrashTesterSubModule.<>c.<SpawnFailingTask>b__12_0()
    at System.Threading.Tasks.Task`1.InnerInvoke()
    at System.Threading.Tasks.Task.Execute()
  ```
- **Where the culprit was found:** Intercepted via `TaskScheduler.UnobservedTaskException` and streamed live to the CLI console without setting `_handlingFatalCrash`, proving the game stays alive and subsequent fatal crashes (`F9`) are still intercepted cleanly.

</details>

<details>
<summary><strong>Test 4 (F9) — Live Harmony v2 Prefix Patch Crash</strong></summary>

- **Trigger:** Dynamic Harmony Prefix (`WatchdogCrashTester.HarmonyPatcher`) patched onto `Error4Target.CalculateDamage`, throwing `IndexOutOfRangeException` immediately after 3× `F8` async errors.
- **Recorded by Watchdog:**
  ```text
  Culprit   : Watchdog Crash Tester (INTENTIONALLY BROKEN) (95% confidence)
  Exception : System.IndexOutOfRangeException
  Message   : Broken Harmony Prefix patch exploded for baseDamage=100 (WatchdogCrashTester Error #4).
  Phase     : MainMenu | Game: v1.5.7.125802 | Memory: 6022 MB
  Reason    : Exception thrown directly from third-party mod [Watchdog Crash Tester (INTENTIONALLY BROKEN)] (assembly WatchdogCrashTester) in method WatchdogCrashTester.Error4Target.BrokenPrefix
  ```
- **Where the culprit was found:** Direct frame attribution on `Error4Target.BrokenPrefix` plus full-stack Harmony inspection (`Harmony.GetOriginalMethod` unwrapping dynamic `*_Patch` methods and reading Harmony 2.x `FieldInfo` fields `owner`, `priority`, `index`).

</details>

<details>
<summary><strong>Test 5 (F10) — Fatal Nested DivideByZeroException</strong></summary>

- **Trigger:** `DivideByZeroException` caught and rethrown as `InvalidOperationException("WatchdogCrashTester Error #5: Fatal calculation overflow!", inner)` on an unhandled background thread.
- **Recorded by Watchdog:**
  ```text
  ALERT [CRASH INTERCEPTED] System.InvalidOperationException -> Culprit: Watchdog Crash Tester (INTENTIONALLY BROKEN)
  Exception  : System.InvalidOperationException
  Message    : WatchdogCrashTester Error #5: Fatal calculation overflow!
  Game Phase : MainMenu | Game: v1.5.7.125802 | Memory: 4058 MB
  Culprit    : [Watchdog Crash Tester (INTENTIONALLY BROKEN)] (Confidence: 95%)
  ```
- **Where the culprit was found:** Top mod frame `WatchdogCrashTester.CrashTesterSubModule+<>c.<Error5_FatalBackgroundThreadCrash>b__15_0`, with full inner exception metadata saved to disk first (`Documents\Mount and Blade II Bannerlord\WatchdogReports`), streamed over Named Pipe, and rendered into HTML + JSON reports with the console recovery menu (`[0-5]`).

</details>

See `tests/WatchdogCrashTester/README.txt` for installation and removal instructions.
