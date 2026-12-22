using System;

namespace Bannerlord.Watchdog.Shared.Models;

public class HeartbeatDto
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public int ManagedThreadId { get; set; }
    public GamePhase Phase { get; set; }
    public long WorkingSetBytes { get; set; }
    public float? Fps { get; set; }
    public long TicksCount { get; set; }
}
