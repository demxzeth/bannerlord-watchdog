using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Bannerlord.Watchdog.Shared.Ipc;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.SubModule.CrashInterception;
using Bannerlord.Watchdog.SubModule.Telemetry;

namespace Bannerlord.Watchdog.SubModule;

public class WatchdogSubModule : MBSubModuleBase
{
    private static readonly object InitLock = new();
    private static NamedPipeLogClient? _pipeClient;
    private static TailLogBuffer? _logBuffer;
    private static GlobalExceptionHandler? _exceptionHandler;
    private static EngineLogHook? _logHook;
    private static HeartbeatEmitter? _heartbeat;
    private static bool _initialized;

    /// <summary>
    /// Shared core initialization used by both standard SubModule loading and early BLSE hook.
    /// Guarantees single instances of IPC client, exception handler, and log hook.
    /// </summary>
    internal static void InitializeCore(GamePhase initialPhase, string sourceTag)
    {
        lock (InitLock)
        {
            if (_initialized) return;
            _initialized = true;

            GlobalExceptionHandler.CurrentPhase = initialPhase;

            _pipeClient = new NamedPipeLogClient();
            _pipeClient.Start();

            _logBuffer = new TailLogBuffer(150);
            _exceptionHandler = new GlobalExceptionHandler(_pipeClient, _logBuffer);
            _exceptionHandler.Register();

            _logHook = new EngineLogHook(_pipeClient, _logBuffer);
            _logHook.Install();

            _heartbeat = new HeartbeatEmitter(_pipeClient);

            _logHook.LogDirect(LogLevel.Info, sourceTag, "Bannerlord Watchdog SubModule initialized successfully.");
            _logHook.LogDirect(LogLevel.Info, sourceTag, $"CLR Runtime: {Environment.Version}, OS: {Environment.OSVersion}");
        }
    }

    protected override void OnSubModuleLoad()
    {
        base.OnSubModuleLoad();

        try
        {
            InitializeCore(GamePhase.SubModulesLoading, "Watchdog");
            GlobalExceptionHandler.CurrentPhase = GamePhase.SubModulesLoaded;
        }
        catch { }
    }

    protected override void OnBeforeInitialModuleScreenSetAsRoot()
    {
        base.OnBeforeInitialModuleScreenSetAsRoot();
        GlobalExceptionHandler.CurrentPhase = GamePhase.MainMenu;
        _logHook?.LogDirect(LogLevel.Info, "Watchdog", "Game reached Main Menu (InitialModuleScreen).");
    }

    protected override void OnGameStart(Game game, IGameStarter gameStarterObject)
    {
        base.OnGameStart(game, gameStarterObject);
        GlobalExceptionHandler.CurrentPhase = GamePhase.CampaignLoading;
        _logHook?.LogDirect(LogLevel.Info, "Watchdog", $"Game starting mode: {game.GameType?.GetType().Name ?? "Unknown"}");
    }

    public override void OnAfterGameInitializationFinished(Game game, object starterObject)
    {
        base.OnAfterGameInitializationFinished(game, starterObject);
        GlobalExceptionHandler.CurrentPhase = GamePhase.CampaignMap;
        _logHook?.LogDirect(LogLevel.Info, "Watchdog", "Game initialization finished. On campaign map/world state.");
    }

    public override void OnMissionBehaviorInitialize(Mission mission)
    {
        base.OnMissionBehaviorInitialize(mission);
        GlobalExceptionHandler.CurrentPhase = GamePhase.MissionBattle;
        _logHook?.LogDirect(LogLevel.Info, "Watchdog", $"Mission/Battle initialized: {mission.SceneName}");
    }

    public override bool DoLoading(Game game)
    {
        GlobalExceptionHandler.CurrentPhase = GamePhase.Loading;
        return base.DoLoading(game);
    }

    protected override void OnApplicationTick(float dt)
    {
        base.OnApplicationTick(dt);
        _heartbeat?.OnTick();
    }

    protected override void OnSubModuleUnloaded()
    {
        GlobalExceptionHandler.CurrentPhase = GamePhase.Exiting;
        _logHook?.LogDirect(LogLevel.Info, "Watchdog", "Bannerlord Watchdog SubModule unloading...");

        _logHook?.Uninstall();
        _exceptionHandler?.Unregister();
        _pipeClient?.Dispose();
        _pipeClient = null;
        _initialized = false;
        base.OnSubModuleUnloaded();
    }
}
