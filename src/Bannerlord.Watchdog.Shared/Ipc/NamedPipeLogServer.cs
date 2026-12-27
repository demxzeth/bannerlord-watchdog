using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Bannerlord.Watchdog.Shared.Models;

namespace Bannerlord.Watchdog.Shared.Ipc;

public class NamedPipeLogServer : IDisposable
{
    private static readonly JsonSerializer PayloadSerializer = JsonSerializer.Create(new JsonSerializerSettings
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        NullValueHandling = NullValueHandling.Ignore,
        Converters = { new StringEnumConverter() }
    });

    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Thread? _serverThread;
    private NamedPipeServerStream? _currentServerStream;
    private volatile bool _isDisposed;
    private volatile bool _isConnected;

    public event Action<LogMessageDto>? LogReceived;
    public event Action<HeartbeatDto>? HeartbeatReceived;
    public event Action<CrashReportDto>? CrashReportReceived;
    public event Action? ClientConnected;
    public event Action? ClientDisconnected;
    public event Action<string>? StatusChanged;

    public bool IsConnected => _isConnected;

    public NamedPipeLogServer(string pipeName = IpcConstants.PipeName)
    {
        _pipeName = pipeName;
    }

    public void Start()
    {
        if (_serverThread != null || _isDisposed) return;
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
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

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
                    PipeOptions.Asynchronous,
                    65536,
                    65536);

                _currentServerStream = pipeServer;
                pipeServer.WaitForConnectionAsync(token).GetAwaiter().GetResult();

                _isConnected = true;
                try { ClientConnected?.Invoke(); } catch { }

                using (var reader = new StreamReader(pipeServer, utf8NoBom))
                {
                    while (!token.IsCancellationRequested && pipeServer.IsConnected)
                    {
                        var readTask = reader.ReadLineAsync();
                        var line = readTask.GetAwaiter().GetResult();
                        if (line == null) break;

                        ProcessIncomingMessage(line);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                if (_isDisposed || token.IsCancellationRequested) break;
            }
            catch (Exception ex)
            {
                if (!_isDisposed && !token.IsCancellationRequested)
                {
                    StatusChanged?.Invoke($"[IPC Server Error] {ex.Message}");
                }
            }
            finally
            {
                if (_isConnected)
                {
                    _isConnected = false;
                    try { ClientDisconnected?.Invoke(); } catch { }
                }

                _currentServerStream = null;
                try { pipeServer?.Dispose(); } catch { }
            }

            if (!token.IsCancellationRequested && !_isDisposed)
            {
                Thread.Sleep(50);
            }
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
            if (type == null || payload == null) return;

            switch (type)
            {
                case "log":
                    var log = payload.ToObject<LogMessageDto>(PayloadSerializer);
                    if (log != null)
                    {
                        try { LogReceived?.Invoke(log); } catch { }
                    }
                    break;
                case "heartbeat":
                    var hb = payload.ToObject<HeartbeatDto>(PayloadSerializer);
                    if (hb != null)
                    {
                        try { HeartbeatReceived?.Invoke(hb); } catch { }
                    }
                    break;
                case "crash":
                    var crash = payload.ToObject<CrashReportDto>(PayloadSerializer);
                    if (crash != null)
                    {
                        try { CrashReportReceived?.Invoke(crash); } catch { }
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed packets
        }
    }

    public void Stop()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        try { _cts?.Cancel(); } catch { }
        _isConnected = false;
        try { _currentServerStream?.Dispose(); } catch { }

        try
        {
            if (_serverThread != null && _serverThread.IsAlive && _serverThread != Thread.CurrentThread)
            {
                _serverThread.Join(1500);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        try { _cts?.Dispose(); } catch { }
    }
}
