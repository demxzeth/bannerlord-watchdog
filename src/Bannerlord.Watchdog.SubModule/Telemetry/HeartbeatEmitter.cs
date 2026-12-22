using System;
using System.Diagnostics;
using Bannerlord.Watchdog.Shared.Ipc;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.SubModule.CrashInterception;

namespace Bannerlord.Watchdog.SubModule.Telemetry;

public class HeartbeatEmitter
{
    private readonly NamedPipeLogClient _pipeClient;
    private long _ticksCount;
    private DateTime _lastSent = DateTime.UtcNow;

    public HeartbeatEmitter(NamedPipeLogClient pipeClient)
    {
        _pipeClient = pipeClient;
    }

    public void OnTick()
    {
        _ticksCount++;
        var now = DateTime.UtcNow;

        if ((now - _lastSent).TotalMilliseconds >= IpcConstants.HeartbeatIntervalMs)
        {
            _lastSent = now;
            long memory = 0;
            try
            {
                using var proc = Process.GetCurrentProcess();
                memory = proc.WorkingSet64;
            }
            catch { }

            _pipeClient.SendHeartbeat(new HeartbeatDto
            {
                Timestamp = now,
                ManagedThreadId = Environment.CurrentManagedThreadId,
                Phase = GlobalExceptionHandler.CurrentPhase,
                WorkingSetBytes = memory,
                TicksCount = _ticksCount
            });
        }
    }
}
