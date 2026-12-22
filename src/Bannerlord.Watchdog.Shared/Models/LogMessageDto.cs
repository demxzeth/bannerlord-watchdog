using System;

namespace Bannerlord.Watchdog.Shared.Models;

public enum LogLevel
{
    Trace = 0,
    Debug = 1,
    Info = 2,
    Warning = 3,
    Error = 4,
    Crash = 5
}

public class LogMessageDto
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public LogLevel Level { get; set; } = LogLevel.Info;
    public string Source { get; set; } = "Game";
    public string Message { get; set; } = string.Empty;
    public string? StackTrace { get; set; }
    public GamePhase Phase { get; set; } = GamePhase.Unknown;
}
