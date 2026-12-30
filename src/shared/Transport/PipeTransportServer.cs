using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RvtMcp.ToolCatalog;

namespace RvtMcp.Plugin
{
    public class PipeTransportServer : ITransportServer
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeHandle handle, IntPtr overlapped);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetNamedPipeClientComputerNameW(SafePipeHandle pipe, StringBuilder clientComputerName, uint clientComputerNameLength);

        private const int ErrorPipeLocal = 229;

        private readonly string _discoveryDirectory;
        private readonly Action<string> _log;
        private readonly string _pipeNameOverride;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly object _clientGate = new object();
        private readonly object _lifetimeGate = new object();
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private bool _started, _fullyStopped;
        private Thread _listenThread;
        private volatile bool _running;
        private int _stopped;
        private Action<string, TaskCompletionSource<string>> _onRequest;
        private string _pipeName;
        private volatile bool _clientConnected;
        private NamedPipeServerStream _activeClient;
        private DiscoveryPublisher _publisher;

        public PipeTransportServer(string discoveryDirectory = null, Action<string> log = null, string pipeName = null)
        {
            _discoveryDirectory = discoveryDirectory;
            _log = log;
            _pipeNameOverride = pipeName;
        }

        public bool IsRunning => _running;
        public bool IsClientConnected => _clientConnected;
        public DateTime? LastCommandTime { get; private set; }
        public string ConnectionInfo => $"Pipe:{_pipeName}";
        public event Action ClientDisconnected;

        public void Start(Action<string, TaskCompletionSource<string>> onRequest)
        {
            if (onRequest == null) throw new ArgumentNullException(nameof(onRequest));
            lock (_lifetimeGate)
            {
                if (_started || _stopped != 0) throw new InvalidOperationException("A transport instance has one lifetime; create a new instance to restart.");
                _started = true;
                _onRequest = onRequest;
                _pipeName = _pipeNameOverride ?? $"RvtMcp-{Process.GetCurrentProcess().Id}";
                try
                {
                    _activeClient = CreatePipe(_pipeName); // Reserve the name before advertising readiness.
                    _publisher = AuthToken.GenerateAndPersistPipe(_pipeName, _discoveryDirectory);
                    _running = true;
                    _listenThread = new Thread(ListenLoop) { IsBackground = true, Name = "RvtMcp.PipeTransportServer" };
                    _listenThread.Start();
                    Log($"Listening on pipe {_pipeName} (auth: enabled)");
                }
                catch
                {
                    _running = false; _stopped = 1; _fullyStopped = true;
                    try { _activeClient?.Dispose(); } catch { }
                    try { _publisher?.Dispose(); } catch { }
                    throw;
                }
            }
        }

        public void Stop()
        {
            lock (_lifetimeGate)
            {
                if (_fullyStopped) return;
                _stopped = 1;
                _running = false;
                _stop.Set();
                _cancel.Cancel();
                // CancelIoEx first: DisconnectNamedPipe (called by Dispose) blocks while a
                // synchronous ReadFile is pending on the pipe.
                lock (_clientGate)
                {
                    try { if (_activeClient != null) CancelIoEx(_activeClient.SafePipeHandle, IntPtr.Zero); }
                    catch { }
                    try { _activeClient?.Dispose(); } catch { }
                }

                if (_listenThread != null && Thread.CurrentThread != _listenThread)
                    if (!_listenThread.Join(2000)) throw new TimeoutException("Pipe listener has not stopped; restart was refused.");

                try { _publisher?.Dispose(); } catch { }
                _publisher = null;
                _clientConnected = false;
                _fullyStopped = true;
                Log("Stopped");
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private void ListenLoop()
        {
            var backoffMs = 100;
            var pipe = _activeClient;
            try
            {
                while (_running)
                {
                    var hadClient = false;
                    try
                    {
                        // Keep the name reserved across clients; Stop cancels the actual wait.
                        pipe.WaitForConnectionAsync(_cancel.Token).GetAwaiter().GetResult();

                        if (!_running)
                            break;

                        HandleClient(pipe);
                        hadClient = _clientConnected;
                        if (hadClient) backoffMs = 100; // Reset only after authenticated traffic.
                    }
                    catch (Exception) when (!_running)
                    {
                        // Clean shutdown
                        break;
                    }
                    catch (Exception ex)
                    {
                        Log($"Listener failed ({ex.HResult:X8}): {ex.Message}");
                        // A writer failure may have closed this handle. Rebind only after it is released.
                        try { pipe.Dispose(); } catch { }
                        if (_stop.WaitOne(backoffMs))
                            break;
                        backoffMs = Math.Min(backoffMs * 2, 2000);
                        pipe = CreatePipe(_pipeName);
                        lock (_clientGate) { _activeClient = pipe; }
                    }
                    finally
                    {
                        hadClient = hadClient || _clientConnected;
                        try { pipe?.Disconnect(); } catch { }
                        if (hadClient)
                        {
                            Log("Client disconnected");
                            try { ClientDisconnected?.Invoke(); } catch { }
                        }
                        _clientConnected = false;
                    }
                }
            }
            catch (Exception ex) { Log($"Listener stopped after failure ({ex.HResult:X8}): {ex.Message}"); }
            finally
            {
                _running = false; _clientConnected = false;
                try { pipe?.Dispose(); } catch { }
                try { _publisher?.Dispose(); } catch { }
            }
        }

        // Asynchronous (overlapped) so the transport writer thread can write while the listener thread
        // waits in Read. A synchronous handle serializes the two and deadlocks the handshake.
        // CurrentUserOnly restricts the pipe DACL to the current Windows user (preventing other local
        // users from opening the pipe for read-only DoS) and FirstPipeInstance prevents pipe squatting.
        internal static NamedPipeServerStream CreatePipe(string pipeName) => new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
#if NET
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance
#else
            PipeOptions.Asynchronous
#endif
        );

        internal static bool IsLocalPipeClient(SafePipeHandle handle)
        {
            if (handle == null || handle.IsInvalid || handle.IsClosed) return false;
            var name = new StringBuilder(256);
            if (!GetNamedPipeClientComputerNameW(handle, name, (uint)name.Capacity))
                return Marshal.GetLastWin32Error() == ErrorPipeLocal;
            return false;
        }

        private void HandleClient(NamedPipeServerStream pipe)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !IsLocalPipeClient(pipe.SafePipeHandle))
            {
                Log("Rejected remote pipe client");
                return;
            }

            lock (_clientGate) { _activeClient = pipe; }
            var conn = ToolCatalogStore.BeginConnection();
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, true, 1024, leaveOpen: true);
                using var writer = new TransportResponseWriter(
                    new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true },
                    () =>
                    {
                        try { CancelIoEx(pipe.SafePipeHandle, IntPtr.Zero); } catch { }
                        try { pipe.Dispose(); } catch { }
                    },
                    // DisconnectNamedPipe discards unread bytes. Wait on the writer thread only,
                    // within Dispose's drain deadline, so the peer can read the terminal frame first.
                    () => { if (_running && pipe.IsConnected) pipe.WaitForPipeDrain(); });
                int authenticated = 0;
                int closingIdle = 0;
                using var idleGuard = new Timer(_ =>
                {
                    var limit = Volatile.Read(ref authenticated) == 0 ? PreAuthIdleLimit : IdleLimit;
                    if (!writer.IsIdleFor(limit)) return;
                    if (Interlocked.Exchange(ref closingIdle, 1) != 0) return;
                    Log(Volatile.Read(ref authenticated) == 0 ? "Closing unauthenticated idle client" : "Closing idle client");
                    try { CancelIoEx(pipe.SafePipeHandle, IntPtr.Zero); } catch { }
                    try { pipe.Disconnect(); } catch { }
                }, null, IdleCheckPeriod, IdleCheckPeriod);

                var requestTimestamps = new System.Collections.Generic.Queue<DateTime>();
                const int RateLimitMax = 20;
                var RateLimitWindow = TimeSpan.FromSeconds(10);

                while (_running && pipe.IsConnected)
                {
                    string line;
                    try
                    {
                        line = ReadLineBounded(reader, MaxLineBytes, out bool overflow);
                        if (overflow)
                        {
                            Log("Dropped oversized request (>1 MiB)");
                            try
                            {
                                writer.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new
                                {
                                    success = false,
                                    error = "Request exceeded 1 MiB size limit."
                                }));
                            }
                            catch { }
                            break;
                        }
                        if (line == null) break; // Client disconnected
                    }
                    catch (IOException)
                    {
                        if (_running && Volatile.Read(ref closingIdle) == 0) Log("Client read ended");
                        break;
                    }
                    catch
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line)) continue;

                    // Parse request
                    Newtonsoft.Json.Linq.JObject request;
                    try
                    {
                        request = Newtonsoft.Json.Linq.JObject.Parse(line);
                    }
                    catch
                    {
                        Log("Dropped connection after non-JSON frame");
                        break;
                    }

                    string token = request.Value<string>("token");
                    if (!AuthToken.Verify(token))
                    {
                        var denied = Newtonsoft.Json.JsonConvert.SerializeObject(new
                        {
                            id = request.Value<string>("id"),
                            success = false,
                            error = "Unauthorized: invalid or missing token."
                        });
                        Log("Auth rejected");
                        try { writer.WriteLine(denied); } catch { }
                        break; // drop the connection on auth failure
                    }
                    Volatile.Write(ref authenticated, 1);
                    if (!_clientConnected) { _clientConnected = true; Log("Client connected"); }
                    writer.Touch();

                    string id = request.Value<string>("id");
                    string command = request.Value<string>("command");
                    string paramsJson = request["params"]?.ToString() ?? "{}";

                    // Internal server -> plugin handshake messages are consumed here,
                    // after token auth and before rate limiting or the Revit callback.
                    // They must never enter history, usage, toast, or ExternalEvent.
                    if (string.Equals(command, "set_tool_catalog", StringComparison.Ordinal))
                    {
                        var catalogResult = ToolCatalogStore.AcceptJson(paramsJson, conn);
                        var catalogResponse = new Newtonsoft.Json.Linq.JObject
                        {
                            ["id"] = id,
                            ["success"] = catalogResult.IsValid
                        };
                        if (!catalogResult.IsValid)
                            catalogResponse["error"] = catalogResult.Error;
                        try { writer.WriteLine(catalogResponse.ToString(Newtonsoft.Json.Formatting.None)); } catch { break; }
                        continue;
                    }


                    var now = DateTime.UtcNow;
                    while (requestTimestamps.Count > 0 && (now - requestTimestamps.Peek()) > RateLimitWindow)
                        requestTimestamps.Dequeue();
                    if (requestTimestamps.Count >= RateLimitMax)
                    {
                        Log("Rate limit exceeded, dropping connection");
                        try
                        {
                            writer.WriteLine(Newtonsoft.Json.JsonConvert.SerializeObject(new
                            {
                                id,
                                success = false,
                                error = "Rate limit: 20 requests / 10 seconds per connection."
                            }));
                        }
                        catch { }
                        break;
                    }
                    requestTimestamps.Enqueue(now);

                    LastCommandTime = DateTime.Now;
                    writer.Dispatch(request, line, _onRequest);
                }
            }
            finally
            {
                ToolCatalogStore.Clear(conn);
            }
        }

        private const int MaxLineBytes = 1024 * 1024; // 1 MiB
        internal TimeSpan IdleLimit { get; set; } = TimeSpan.FromSeconds(120);
        internal TimeSpan PreAuthIdleLimit { get; set; } = TimeSpan.FromSeconds(15);
        internal TimeSpan IdleCheckPeriod { get; set; } = TimeSpan.FromSeconds(2);

        private static string ReadLineBounded(StreamReader reader, int maxBytes, out bool overflow)
            => BoundedLineReader.ReadLine(reader, maxBytes, out overflow);

        private void Log(string message)
        {
            if (_log != null) { try { _log(message); } catch { } return; }
            FileLog(message);
        }

        private static void FileLog(string message)
        {
            DiagnosticLog.Write("PipeTransport", message, AuthToken.RevitVersion);
        }
    }
}
