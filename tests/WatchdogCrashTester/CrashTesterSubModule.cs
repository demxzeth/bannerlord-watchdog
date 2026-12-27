using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using TaleWorlds.Core;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace WatchdogCrashTester;

/// <summary>
/// Intentionally broken test SubModule for verifying Bannerlord Watchdog detection.
/// Contains 5 distinct crash/error scenarios triggerable via hotkeys (F6-F10) or test_mode.txt.
/// </summary>
public class CrashTesterSubModule : MBSubModuleBase
{
    private string _moduleDir = string.Empty;
    private bool _menuAnnounced;
    private bool _autoTriggered;
    private float _cooldown;

    protected override void OnSubModuleLoad()
    {
        base.OnSubModuleLoad();

        try
        {
            var asmDir = Path.GetDirectoryName(typeof(CrashTesterSubModule).Assembly.Location) ?? string.Empty;
            _moduleDir = Path.GetFullPath(Path.Combine(asmDir, "..", ".."));
        }
        catch { }

        Debug.Print("[WatchdogCrashTester] Loaded! Ready to test 5 crash scenarios (F6-F10 or test_mode.txt).");
    }

    protected override void OnBeforeInitialModuleScreenSetAsRoot()
    {
        base.OnBeforeInitialModuleScreenSetAsRoot();

        if (!_menuAnnounced)
        {
            _menuAnnounced = true;
            var msg = "WatchdogCrashTester ready: [F6] NullRef | [F7] Broken XML | [F8] Async Task | [F9] Harmony/Index | [F10] Fatal Thread";
            Debug.Print($"[WatchdogCrashTester] {msg}");
            try
            {
                InformationManager.DisplayMessage(new InformationMessage(msg, Colors.Yellow));
            }
            catch { }
        }

        if (!_autoTriggered)
        {
            _autoTriggered = true;
            var mode = ReadTestMode();
            if (mode >= 1 && mode <= 5)
            {
                Debug.Print($"[WatchdogCrashTester] Auto-triggering error #{mode} from test_mode.txt...");
                TriggerError(mode);
            }
        }
    }

    protected override void OnApplicationTick(float dt)
    {
        base.OnApplicationTick(dt);

        if (_cooldown > 0f)
        {
            _cooldown -= dt;
            return;
        }

        if (Input.IsKeyPressed(InputKey.F6))
        {
            _cooldown = 1.0f;
            TriggerError(1);
        }
        else if (Input.IsKeyPressed(InputKey.F7))
        {
            _cooldown = 1.0f;
            TriggerError(2);
        }
        else if (Input.IsKeyPressed(InputKey.F8))
        {
            _cooldown = 1.0f;
            TriggerError(3);
        }
        else if (Input.IsKeyPressed(InputKey.F9))
        {
            _cooldown = 1.0f;
            TriggerError(4);
        }
        else if (Input.IsKeyPressed(InputKey.F10))
        {
            _cooldown = 1.0f;
            TriggerError(5);
        }
    }

    private int ReadTestMode()
    {
        try
        {
            if (string.IsNullOrEmpty(_moduleDir)) return 0;
            var path = Path.Combine(_moduleDir, "test_mode.txt");
            if (!File.Exists(path)) return 0;
            var firstLine = File.ReadAllText(path).Trim().Split('\r', '\n')[0].Trim();
            return int.TryParse(firstLine, out int mode) ? mode : 0;
        }
        catch
        {
            return 0;
        }
    }

    private void TriggerError(int errorNumber)
    {
        switch (errorNumber)
        {
            case 1:
                Error1_NullReferenceCrash();
                break;
            case 2:
                Error2_BrokenXmlCrash();
                break;
            case 3:
                Error3_UnobservedAsyncTaskError();
                break;
            case 4:
                Error4_HarmonyOrIndexOutOfRangeCrash();
                break;
            case 5:
                Error5_FatalBackgroundThreadCrash();
                break;
        }
    }

    // ERROR #1: Classic NullReferenceException directly inside this mod's assembly (crashes game on unhandled throw)
    private static void Error1_NullReferenceCrash()
    {
        Debug.Print("[WatchdogCrashTester] Triggering Error #1: NullReferenceException...");
        string? uninitializedHeroName = null;
        // Throws real NullReferenceException on an unhandled background thread so Bannerlord's catch-all won't swallow it
        var t = new Thread(() =>
        {
            _ = uninitializedHeroName!.Length;
        })
        {
            Name = "CrashTest_NullRef",
            IsBackground = false
        };
        t.Start();
    }

    // ERROR #2: Broken XML file load (logs "opening <path>" like the real engine, then throws XmlException)
    private void Error2_BrokenXmlCrash()
    {
        var xmlPath = Path.Combine(_moduleDir, "ModuleData", "broken_items.xml");
        Debug.Print($"opening {xmlPath}");
        Debug.Print("[WatchdogCrashTester] Triggering Error #2: XmlException on malformed ModuleData/broken_items.xml...");

        var t = new Thread(() =>
        {
            var doc = new XmlDocument();
            doc.Load(xmlPath); // Malformed XML -> throws real XmlException
        })
        {
            Name = "CrashTest_BrokenXml",
            IsBackground = false
        };
        t.Start();
    }

    // ERROR #3: Non-fatal UnobservedTaskException (verifies Watchdog logs async errors WITHOUT breaking fatal crash catching)
    private static void Error3_UnobservedAsyncTaskError()
    {
        Debug.Print("[WatchdogCrashTester] Triggering Error #3: UnobservedTaskException (non-fatal async error)...");
        try
        {
            InformationManager.DisplayMessage(new InformationMessage("Error #3 fired (Async Task). Check Watchdog console, then test F6-F10!", Colors.Cyan));
        }
        catch { }

        SpawnFailingTask();
        Task.Run(async () =>
        {
            await Task.Delay(150);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        });
    }

    private static void SpawnFailingTask()
    {
        _ = Task.Run(() =>
        {
            throw new InvalidOperationException("Simulated background mod task failure (WatchdogCrashTester Error #3).");
        });
    }

    // ERROR #4: Real Harmony Prefix patch crash (if Harmony is loaded) or IndexOutOfRangeException fallback
    private static void Error4_HarmonyOrIndexOutOfRangeCrash()
    {
        Debug.Print("[WatchdogCrashTester] Triggering Error #4: Harmony Prefix crash / IndexOutOfRangeException...");

        var harmonyType = FindHarmonyType();
        if (harmonyType != null)
        {
            try
            {
                var ctor = harmonyType.GetConstructor(new[] { typeof(string) });
                var harmonyInstance = ctor?.Invoke(new object[] { "WatchdogCrashTester.HarmonyPatcher" });
                var patchMethod = harmonyType.GetMethod("Patch", BindingFlags.Public | BindingFlags.Instance);
                var harmonyMethodType = harmonyType.Assembly.GetType("HarmonyLib.HarmonyMethod");

                var target = typeof(Error4Target).GetMethod(nameof(Error4Target.CalculateDamage), BindingFlags.Public | BindingFlags.Static);
                var prefix = typeof(Error4Target).GetMethod(nameof(Error4Target.BrokenPrefix), BindingFlags.Public | BindingFlags.Static);

                if (harmonyInstance != null && patchMethod != null && harmonyMethodType != null && target != null && prefix != null)
                {
                    var hmPrefix = Activator.CreateInstance(harmonyMethodType, prefix);
                    var paramCount = patchMethod.GetParameters().Length;
                    var args = new object?[paramCount];
                    if (paramCount > 0) args[0] = target;
                    if (paramCount > 1) args[1] = hmPrefix;
                    patchMethod.Invoke(harmonyInstance, args);

                    var t = new Thread(() =>
                    {
                        Error4Target.CalculateDamage(100);
                    })
                    {
                        Name = "CrashTest_HarmonyPrefix",
                        IsBackground = false
                    };
                    t.Start();
                    return;
                }
            }
            catch (Exception ex)
            {
                Debug.Print($"[WatchdogCrashTester] Harmony reflection failed ({ex.Message}), falling back to IndexOutOfRangeException.");
            }
        }

        // Fallback if Harmony is disabled in launcher
        var fallbackThread = new Thread(() =>
        {
            int[] troops = new int[3];
            _ = troops[99]; // Real IndexOutOfRangeException
        })
        {
            Name = "CrashTest_IndexOutOfRange",
            IsBackground = false
        };
        fallbackThread.Start();
    }

    private static Type? FindHarmonyType()
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.GetName().Name?.IndexOf("Harmony", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var t = asm.GetType("HarmonyLib.Harmony");
                if (t != null) return t;
            }
        }
        return null;
    }

    // ERROR #5: Fatal nested DivideByZeroException wrapped in InvalidOperationException (tests InnerException + full termination)
    private static void Error5_FatalBackgroundThreadCrash()
    {
        Debug.Print("[WatchdogCrashTester] Triggering Error #5: Fatal DivideByZeroException on background thread...");
        var t = new Thread(() =>
        {
            try
            {
                int divisor = 0;
                _ = 42 / divisor;
            }
            catch (DivideByZeroException inner)
            {
                throw new InvalidOperationException("WatchdogCrashTester Error #5: Fatal calculation overflow!", inner);
            }
        })
        {
            Name = "CrashTest_FatalThread",
            IsBackground = false
        };
        t.Start();
    }
}

public static class Error4Target
{
    public static int CalculateDamage(int baseDamage)
    {
        return baseDamage * 2;
    }

    public static bool BrokenPrefix(int baseDamage)
    {
        throw new IndexOutOfRangeException($"Broken Harmony Prefix patch exploded for baseDamage={baseDamage} (WatchdogCrashTester Error #4).");
    }
}
