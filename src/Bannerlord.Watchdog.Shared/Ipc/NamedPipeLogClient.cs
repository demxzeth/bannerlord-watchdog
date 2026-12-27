using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using Bannerlord.Watchdog.Shared.Models;
using Bannerlord.Watchdog.Shared.Utils;

namespace Bannerlord.Watchdog.Shared.Ipc;

public class NamedPipeLogClient : IDisposable
{
    private readonly string _pipeName;
    private readonly ConcurrentQueue<string> _sendQueue = new ConcurrentQueue<string>();
    private readonly AutoResetEvent _enqueueEvent = new AutoResetEvent(false);
    private readonly object _writeLock = new object();
    private CancellationTokenSource? _cts;
    private Thread? _workerThread;
    private NamedPipeClientStream? _pipeClient;
    private StreamWriter? _writer;
    private volatile bool _isDisposed;

    public bool IsConnected
    {
        get
        {
            lock (_writeLock)
            {
                return _pipeClient != null && _pipeClient.IsConnected;
            }
        }
    }

    public NamedPipeLogClient(string pipeName = IpcConstants.PipeName)
    {
        _pipeName = pipeName;
    }

    public void Start()
    {
        if (_workerThread != null || _isDisposed) return;
        _cts = new CancellationTokenSource();
        _workerThread = new Thread(WorkerThreadMain)
        {
            Name = "BannerlordWatchdogIpcClient",
            IsBackground = true
        };
        _workerThread.Start();
    }

    public void SendLog(LogMessageDto log)
    {
        Enqueue("log", log);
    }

    public void SendHeartbeat(HeartbeatDto heartbeat)
    {
        Enqueue("heartbeat", heartbeat);
    }

    public void SendCrashReport(CrashReportDto report)
    {
        var json = JsonHelper.Serialize(new
        {
            msgType = "crash",
            payload = report
        });

        // Bounded lock wait to avoid deadlocking a crashing game thread if pipe buffer is blocked
        bool lockTaken = false;
        try
        {
            Monitor.TryEnter(_writeLock, 1500, ref lockTaken);
            if (lockTaken && _writer != null && _pipeClient != null && _pipeClient.IsConnected)
            {
                _writer.WriteLine(json);
                _writer.Flush();
                return;
            }
        }
        catch
        {
            // Fallback to queue if synchronous write fails
        }
        finally
        {
            if (lockTaken) Monitor.Exit(_writeLock);
        }

        _sendQueue.Enqueue(json);
        try
        {
            if (!_isDisposed) _enqueueEvent.Set();
        }
        catch { }
    }

    private void Enqueue<T>(string msgType, T payload)
    {
        if (_isDisposed) return;

        if (_sendQueue.Count > 1000)
        {
            _sendQueue.TryDequeue(out _);
        }

        var json = JsonHelper.Serialize(new
        {
            msgType,
            payload
        });

        _sendQueue.Enqueue(json);
        try
        {
            if (!_isDisposed) _enqueueEvent.Set();
        }
        catch { }
    }

    private void WorkerThreadMain()
    {
        var token = _cts?.Token ?? CancellationToken.None;
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        while (!token.IsCancellationRequested && !_isDisposed)
        {
            try
            {
                bool needsConnect;
                lock (_writeLock)
                {
                    needsConnect = _pipeClient == null || !_pipeClient.IsConnected;
                }

                if (needsConnect)
                {
                    CleanupConnection();
                    if (token.IsCancellationRequested || _isDisposed) break;

                    var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    client.Connect(1000);

                    if (token.IsCancellationRequested || _isDisposed)
                    {
                        try { client.Dispose(); } catch { }
                        break;
                    }

                    var writer = new StreamWriter(client, utf8NoBom, 65536) { AutoFlush = true };
                    lock (_writeLock)
                    {
                        if (_isDisposed)
                        {
                            try { writer.Dispose(); } catch { }
                            try { client.Dispose(); } catch { }
                            break;
                        }
                        _pipeClient = client;
                        _writer = writer;
                    }
                }

                if (_sendQueue.IsEmpty)
                {
                    if (_isDisposed || token.IsCancellationRequested) break;
                    _enqueueEvent.WaitOne(500);
                }

                while (!token.IsCancellationRequested && !_isDisposed && _sendQueue.TryPeek(out var message))
                {
                    bool sent = false;
                    lock (_writeLock)
                    {
                        if (_writer == null || _pipeClient == null || !_pipeClient.IsConnected) break;
                        _writer.WriteLine(message);
                        sent = true;
                    }

                    if (sent)
                    {
                        _sendQueue.TryDequeue(out _);
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (TimeoutException)
            {
                CleanupConnection();
                if (token.IsCancellationRequested || _isDisposed) break;
                Thread.Sleep(500);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception)
            {
                CleanupConnection();
                if (token.IsCancellationRequested || _isDisposed) break;
                Thread.Sleep(500);
            }
        }

        CleanupConnection();
    }

    private void CleanupConnection()
    {
        lock (_writeLock)
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;

            try { _pipeClient?.Dispose(); } catch { }
            _pipeClient = null;
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        try { _cts?.Cancel(); } catch { }
        try { _enqueueEvent.Set(); } catch { }
        CleanupConnection();

        try
        {
            if (_workerThread != null && _workerThread.IsAlive && _workerThread != Thread.CurrentThread)
            {
                _workerThread.Join(1500);
            }
        }
        catch { }

        try { _enqueueEvent.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
    }
}
