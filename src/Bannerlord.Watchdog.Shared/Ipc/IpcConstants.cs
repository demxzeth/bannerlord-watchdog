namespace Bannerlord.Watchdog.Shared.Ipc;

public static class IpcConstants
{
    public const string PipeName = "BannerlordWatchdogPipe_v1";
    public const int ConnectTimeoutMs = 3000;
    public const int HeartbeatIntervalMs = 1500;
    public const int FreezeThresholdMs = 8000;
}
