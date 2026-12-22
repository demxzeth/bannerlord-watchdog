using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.Shared.Utils;

namespace Bannerlord.Watchdog.Shared.Ipc;

public class NamedPipeLogServer : IDisposable
{
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Thread? _serverThread;
    private NamedPipeServerStream? _currentServerStream;
    private bool _isDisposed;

    public event Action<LogMessageDto>? LogReceived;
    public event Action<HeartbeatDto>? HeartbeatReceived;
    public event Action<CrashReportDto>? CrashReportReceived;
    public event Action? ClientConnected;
    public event Action? ClientDisconnected;
    public event Action<string>? StatusChanged;

    public bool IsConnected { get; private set; }

    public NamedPipeLogServer(string pipeName = IpcConstants.PipeName)
    {
        _pipeName = pipeName;
    }

    public void Start()
    {
        if (_serverThread != null) return;
        _cts = new CancellationTokenSource();
        _serverThread = new Thread(ServerThreadMain)
        {
            Name = "BannerlordWatchdogServerThread",
            IsBackground = true
        };
        _serverThread.Start();
        StatusChanged?.Invoke($"[IPC Server] Named Pipe server listening on '\\\\.\\pipe\\{_pipeName}'");
    }

    private void ServerThreadMain()
    {
        var token = _cts?.Token ?? CancellationToken.None;

        while (!token.IsCancellationRequested && !_isDisposed)
        {
            NamedPipeServerStream? pipeServer = null;
            try
            {
                pipeServer = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.None,
                    65536,
                    65536);

                _currentServerStream = pipeServer;
                pipeServer.WaitForConnection();

                IsConnected = true;
                try { ClientConnected?.Invoke(); } catch { }

                using (var reader = new StreamReader(pipeServer, Encoding.UTF8))
                {
                    while (!token.IsCancellationRequested && pipeServer.IsConnected)
                    {
                        var line = reader.ReadLine();
                        if (line == null) break;

                        ProcessIncomingMessage(line);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_isDisposed)
                {
                    StatusChanged?.Invoke($"[IPC Server Error] {ex.Message}");
                }
            }
            finally
            {
                if (IsConnected)
                {
                    IsConnected = false;
                    try { ClientDisconnected?.Invoke(); } catch { }
                }

                _currentServerStream = null;
                try { pipeServer?.Dispose(); } catch { }
            }

            Thread.Sleep(300);
        }
    }

    private void ProcessIncomingMessage(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;

        try
        {
            var jobj = JObject.Parse(json);
            var type = jobj["msgType"]?.ToString();
            var payload = jobj["payload"];
            if (type != null && payload != null)
            {
                var payloadJson = payload.ToString();
                switch (type)
                {
                    case "log":
                        var log = JsonHelper.Deserialize<LogMessageDto>(payloadJson);
                        if (log != null)
                        {
                            try { LogReceived?.Invoke(log); } catch { }
                        }
                        break;
                    case "heartbeat":
                        var hb = JsonHelper.Deserialize<HeartbeatDto>(payloadJson);
                        if (hb != null)
                        {
                            try { HeartbeatReceived?.Invoke(hb); } catch { }
                        }
                        break;
                    case "crash":
                        var crash = JsonHelper.Deserialize<CrashReportDto>(payloadJson);
                        if (crash != null)
                        {
                            try { CrashReportReceived?.Invoke(crash); } catch { }
                        }
                        break;
                }
            }
        }
        catch (Exception)
        {
            // Ignore malformed packets
        }
    }

    public void Stop()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _cts?.Cancel();
        IsConnected = false;
        try { _currentServerStream?.Dispose(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}
