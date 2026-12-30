using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RvtMcp.ToolCatalog;

namespace RvtMcp.Plugin
{
    public class TcpTransportServer : ITransportServer
    {
        private readonly string _discoveryDirectory;
        private readonly Action<string> _log;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly object _clientGate = new object();
        private readonly object _lifetimeGate = new object();
        private bool _started, _fullyStopped;
        private TcpListener _listener;
        private Thread _listenThread;
        private volatile bool _running;
        private int _stopped;
        private Action<string, TaskCompletionSource<string>> _onRequest;
        private int _port;
        private volatile bool _clientConnected;
        private TcpClient _activeClient;
        private DiscoveryPublisher _publisher;

        public TcpTransportServer(string discoveryDirectory = null, Action<string> log = null)
        {
            _discoveryDirectory = discoveryDirectory;
            _log = log;
        }

        public bool IsRunning => _running;
        public int Port => _port;
        public bool IsClientConnected => _clientConnected;
        public DateTime? LastCommandTime { get; private set; }
        public string ConnectionInfo => $"TCP:{_port}";
        public event Action ClientDisconnected;

        public void Start(Action<string, TaskCompletionSource<string>> onRequest)
        {
            if (onRequest == null) throw new ArgumentNullException(nameof(onRequest));
            lock (_lifetimeGate)
            {
                if (_started || _stopped != 0) throw new InvalidOperationException("A transport instance has one lifetime; create a new instance to restart.");
                _started = true;
                _onRequest = onRequest;
                try
                {

                    // S7 fail-closed default: bind loopback only unless BIMWRIGHT_ALLOW_LAN_BIND is
                    // explicitly opted in. Token auth stays active in either mode (see AuthToken).
                    bool allowLan = IsLanBindAllowed();
                    var bindAddress = allowLan ? IPAddress.Any : IPAddress.Loopback;

                    _listener = new TcpListener(bindAddress, 0);
                    _listener.Start();
                    _port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                    _publisher = AuthToken.GenerateAndPersist(_port, _discoveryDirectory);
                    if (allowLan)
                    {
                        const string warn = "[RvtMcp] \u26A0 LAN bind enabled. Token auth active but network exposed.";
                        try { Console.Error.WriteLine(warn); } catch { }
                        Log($"Listening on 0.0.0.0:{_port} (LAN bind, auth: enabled)");
                    }
                    else
                    {
                        Log($"Listening on 127.0.0.1:{_port} (auth: enabled)");
                    }

                    _running = true;
                    _listenThread = new Thread(ListenLoop) { IsBackground = true, Name = "RvtMcp.TcpTransportServer" };
                    _listenThread.Start();
                }
                catch
                {
                    _running = false; _stopped = 1; _fullyStopped = true;
                    try { _listener?.Stop(); } catch { }
                    try { _publisher?.Dispose(); } catch { }
                    throw;
                }
            }
        }

        internal static bool IsLanBindAllowed()
        {
            var value = Environment.GetEnvironmentVariable("BIMWRIGHT_ALLOW_LAN_BIND");
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();
            return value == "1"
                || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);
        }

        public void Stop()
        {
            lock (_lifetimeGate)
            {
                if (_fullyStopped) return;
                _stopped = 1;
                _running = false;
                _stop.Set();
                lock (_clientGate) { try { _activeClient?.Close(); } catch { } }
                try { _listener?.Stop(); } catch { }

                if (_listenThread != null && Thread.CurrentThread != _listenThread)
                    if (!_listenThread.Join(2000)) throw new TimeoutException("TCP listener has not stopped; restart was refused.");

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
            while (_running)
            {
                TcpClient client = null;
                var hadClient = false;
                try
                {
                    client = _listener.AcceptTcpClient();
                    HandleClient(client);
                    hadClient = _clientConnected;
                    if (hadClient) backoffMs = 100;
                }
                catch (SocketException) when (!_running)
                {
                    // Clean shutdown
                    break;
                }
                catch (Exception ex)
                {
                    Log($"Listener failed ({ex.HResult:X8}): {ex.Message}");
                    if (_stop.WaitOne(backoffMs))
                        break;
                    backoffMs = Math.Min(backoffMs * 2, 2000);
                }
                finally
                {
                    hadClient = hadClient || _clientConnected;
                    try { client?.Close(); } catch { }
                    if (hadClient)
                    {
                        Log("Client disconnected");
                        try { ClientDisconnected?.Invoke(); } catch { }
                    }
                    _clientConnected = false;
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            // No socket read timeout: it would also fire while a request is running or waiting for the user.
            // Idle release is enforced below instead, and only when nothing is in flight.
            client.ReceiveTimeout = 0;
            lock (_clientGate) { _activeClient = client; }
            var conn = ToolCatalogStore.BeginConnection();
            try
            {
                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.UTF8);
                using var writer = new TransportResponseWriter(
                    new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true },
                    () => { try { client.Close(); } catch { } });
                int authenticated = 0;
                int closingIdle = 0;
                using var idleGuard = new Timer(_ =>
                {
                    var limit = Volatile.Read(ref authenticated) == 0 ? PreAuthIdleLimit : IdleLimit;
                    if (!writer.IsIdleFor(limit)) return;
                    if (Interlocked.Exchange(ref closingIdle, 1) != 0) return;
                    Log(Volatile.Read(ref authenticated) == 0 ? "Closing unauthenticated idle client" : "Closing idle client");
                    try { client.Close(); } catch { }
                }, null, IdleCheckPeriod, IdleCheckPeriod);

                var requestTimestamps = new System.Collections.Generic.Queue<DateTime>();
                const int RateLimitMax = 20;
                var RateLimitWindow = TimeSpan.FromSeconds(10);

                while (_running && client.Connected)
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
                lock (_clientGate) { _activeClient = null; }
                ToolCatalogStore.Clear(conn);
            }
        }

        private const int MaxLineBytes = 1024 * 1024; // 1 MiB
        // A truly idle gateway is released so another one can connect; a connection with a request in flight is never closed.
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
            DiagnosticLog.Write("TcpTransport", message, AuthToken.RevitVersion);
        }
    }
}
