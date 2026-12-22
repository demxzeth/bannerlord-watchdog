================================================================================
  WATCHDOG CRASH TESTER (OPTIONAL TEST MOD — INTENTIONALLY BROKEN)
================================================================================

WHAT IS THIS MOD FOR?
---------------------
WatchdogCrashTester is an optional, intentionally broken Bannerlord SubModule
designed ONLY for testing and verifying Bannerlord Watchdog.

It lets you safely trigger 5 realistic crash and error types on demand to
confirm that Bannerlord Watchdog catches exceptions, identifies the culprit mod,
detects broken XML assets, unwraps Harmony patches, and generates HTML/JSON
crash reports.

DO NOT leave this mod enabled during normal gameplay!


HOW TO INSTALL (OPTIONAL)
-------------------------
1. Copy the "WatchdogCrashTester" folder into your Bannerlord Modules directory:

     <Bannerlord Root>\Modules\WatchdogCrashTester

   Make sure the path looks like:
     ...\Mount & Blade II Bannerlord\Modules\WatchdogCrashTester\SubModule.xml

2. Launch BannerlordWatchdog.exe first.
3. Open the Bannerlord Launcher and enable BOTH:
     [x] Bannerlord Watchdog - Diagnostics & Crash Analyzer
     [x] Watchdog Crash Tester (INTENTIONALLY BROKEN)
4. Click Play and wait until you reach the Main Menu.


HOW TO TRIGGER THE 5 TEST ERRORS
--------------------------------
Option A — In-game Hotkeys (default, test_mode.txt = 0):
  [F6]  Error #1: NullReferenceException directly inside the mod assembly
                  -> Tests direct culprit detection (95% confidence) & 1-click disable.

  [F7]  Error #2: Broken XML file (XmlException on ModuleData\broken_items.xml)
                  -> Tests XML SourceUri & AssetLoader tail-log culprit detection
                     even when zero mod frames appear in the call stack.

  [F8]  Error #3: UnobservedTaskException on a background Task (NON-FATAL)
                  -> Game stays alive! Tests live [AsyncTask] error logging and
                     confirms fatal crash interception remains armed afterward.

  [F9]  Error #4: Harmony Prefix patch crash (or IndexOutOfRangeException fallback)
                  -> Tests Harmony v2 wrapper unwrapping & Harmony patches table.

  [F10] Error #5: Fatal nested DivideByZeroException wrapped in InvalidOperationException
                  -> Tests full fatal crash interception, inner exception capture,
                     and the console recovery menu.

Option B — Auto-Crash on Main Menu:
  Open "Modules\WatchdogCrashTester\test_mode.txt" and change the first line
  from "0" to 1, 2, 3, 4, or 5. The selected error will fire automatically as
  soon as the game reaches the Main Menu.


HOW TO REMOVE AFTER TESTING
---------------------------
Either disable "Watchdog Crash Tester" in the Bannerlord Launcher (or press [2]
in the Watchdog crash recovery menu to test 1-click disabling!), or delete:

  <Bannerlord Root>\Modules\WatchdogCrashTester
================================================================================
