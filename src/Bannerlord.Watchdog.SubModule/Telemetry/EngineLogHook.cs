using System;
using System.Reflection;
using Bannerlord.Watchdog.Shared.Ipc;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.SubModule.CrashInterception;

namespace Bannerlord.Watchdog.SubModule.Telemetry;

public class EngineLogHook
{
    private readonly NamedPipeLogClient _pipeClient;
    private readonly TailLogBuffer _logBuffer;
    private Action<string, ulong>? _printHandler;
    private EventInfo? _onPrintEvent;

    public EngineLogHook(NamedPipeLogClient pipeClient, TailLogBuffer logBuffer)
    {
        _pipeClient = pipeClient;
        _logBuffer = logBuffer;
    }

    public void Install()
    {
        if (_printHandler != null) return;

        try
        {
            // Safely hook TaleWorlds.Library.Debug.OnPrint
            var debugType = Type.GetType("TaleWorlds.Library.Debug, TaleWorlds.Library");
            if (debugType != null)
            {
                _onPrintEvent = debugType.GetEvent("OnPrint", BindingFlags.Public | BindingFlags.Static);
                if (_onPrintEvent != null)
                {
                    _printHandler = OnEnginePrint;
                    _onPrintEvent.AddEventHandler(null, _printHandler);
                }
            }
        }
        catch
        {
            // Ignore reflection errors on non-essential engine hook
        }
    }

    public void Uninstall()
    {
        try
        {
            if (_onPrintEvent != null && _printHandler != null)
            {
                _onPrintEvent.RemoveEventHandler(null, _printHandler);
            }
        }
        catch { }
        finally
        {
            _printHandler = null;
            _onPrintEvent = null;
        }
    }

    private void OnEnginePrint(string message, ulong filter)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var trimmed = message.TrimEnd('\r', '\n');
        var level = DetermineLogLevel(trimmed);

        // Always keep file-opening lines (e.g. "opening ...\items.xml") in the ring buffer
        // so XML parsing crashes capture the exact offending file, without spamming console.
        bool isAssetOpen = trimmed.StartsWith("opening ", StringComparison.OrdinalIgnoreCase);

        if (isAssetOpen)
        {
            _logBuffer.Add(new LogMessageDto
            {
                Timestamp = DateTime.UtcNow,
                Level = LogLevel.Debug,
                Source = "AssetLoader",
                Message = trimmed,
                Phase = GlobalExceptionHandler.CurrentPhase
            });
            return;
        }

        // Unofficial modules banner is informational, not an error
        if (trimmed.StartsWith("Unofficial modules are used:", StringComparison.OrdinalIgnoreCase))
        {
            LogDirect(LogLevel.Info, "Engine", trimmed);
            return;
        }

        // Forward warnings, errors, crashes, and Watchdog messages to live console
        if (level >= LogLevel.Warning || trimmed.IndexOf("Watchdog", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            LogDirect(level, "Engine", trimmed);
        }
        else
        {
            // Store other info lines in tail buffer for crash context
            _logBuffer.Add(new LogMessageDto
            {
                Timestamp = DateTime.UtcNow,
                Level = level,
                Source = "Engine",
                Message = trimmed,
                Phase = GlobalExceptionHandler.CurrentPhase
            });
        }
    }

    public void LogDirect(LogLevel level, string source, string message, string? stackTrace = null)
    {
        var dto = new LogMessageDto
        {
            Timestamp = DateTime.UtcNow,
            Level = level,
            Source = source,
            Message = message,
            StackTrace = stackTrace,
            Phase = GlobalExceptionHandler.CurrentPhase
        };

        _logBuffer.Add(dto);
        _pipeClient.SendLog(dto);
    }

    private static LogLevel DetermineLogLevel(string line)
    {
        // Avoid false positives when a mod folder/name contains "crash" (e.g. CrashDoctor)
        if (line.StartsWith("opening ", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Unofficial modules are used:", StringComparison.OrdinalIgnoreCase))
        {
            return LogLevel.Info;
        }

        if (line.IndexOf("exception", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("fatal", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("assertion failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("error:", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("[error]", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("rgl error", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("failed to load", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("xml error", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return LogLevel.Error;
        }

        if (line.IndexOf("warn:", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("warning", StringComparison.OrdinalIgnoreCase) >= 0 ||
            line.IndexOf("[warn]", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return LogLevel.Warning;
        }

        return LogLevel.Info;
    }
}
