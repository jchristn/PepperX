namespace PepperX.Warden.Core.SharedState
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// The shared state store on the nodes (D11, W14.4): the reserved container (default <c>wx-system-state</c>),
    /// reached directly over RESP with <c>PEPPERX.SELECT</c>. Commands use a pool of up to
    /// <see cref="MaxConnections"/> connections, so concurrent callers (every request authenticated with a key checks
    /// its rate limits here) do not queue behind one round trip; a failure closes every idle connection and, unless the
    /// node answered with an error, moves to the next node (DNS may give another node; with a node list, the next node
    /// is used). One connection per subscription. Also the <c>sharedstate</c> readiness
    /// check, which stays ready and reports <see cref="ReadinessCheckResult.Degraded"/> while the store is
    /// unreachable, because callers fall back to per-replica state. Thread-safe.
    /// </summary>
    public sealed class RespSharedStore : ISharedStore, IReadinessCheck, IDisposable
    {
        /// <summary>
        /// Key prefix for everything Warden stores.
        /// </summary>
        public const string KeyPrefix = "wx:";

        /// <summary>
        /// Most command connections open at once.
        /// </summary>
        public const int MaxConnections = 16;

        /// <inheritdoc />
        public string Name
        {
            get
            {
                return "sharedstate";
            }
        }

        /// <inheritdoc />
        public bool Available
        {
            get
            {
                return _Available;
            }
        }

        private readonly NodeEndpointList _Nodes;
        private readonly string _Container;
        private readonly TimeSpan _Timeout;
        private static readonly TimeSpan _ProbeTimeout = TimeSpan.FromMilliseconds(500);
        private readonly SemaphoreSlim _Slots = new SemaphoreSlim(MaxConnections, MaxConnections);
        private readonly ConcurrentBag<RespConnection> _Idle = new ConcurrentBag<RespConnection>();
        private readonly CancellationTokenSource _Stopping = new CancellationTokenSource();
        private volatile bool _Available = true;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate. Connects lazily.
        /// </summary>
        /// <param name="host">Node host name (resolved at each connection).</param>
        /// <param name="port">Node RESP port.</param>
        /// <param name="container">Reserved container.</param>
        /// <param name="timeout">Per-operation timeout, or null for 2 s.</param>
        public RespSharedStore(string host, int port, string container, TimeSpan? timeout = null)
            : this(NodeEndpointList.Single(host, port), container, timeout)
        {
        }

        /// <summary>
        /// Instantiate over a list of nodes (<c>Backend.Nodes</c>). Connects lazily to
        /// <see cref="NodeEndpointList.Current"/>; a connection that fails moves the store, and every subscription, to
        /// the next node.
        /// </summary>
        /// <param name="nodes">The nodes' RESP endpoints.</param>
        /// <param name="container">Reserved container.</param>
        /// <param name="timeout">Per-operation timeout, or null for 2 s.</param>
        /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is null.</exception>
        public RespSharedStore(NodeEndpointList nodes, string container, TimeSpan? timeout = null)
        {
            ArgumentNullException.ThrowIfNull(nodes);
            ArgumentException.ThrowIfNullOrEmpty(container);
            _Nodes = nodes;
            _Container = container;
            _Timeout = timeout ?? TimeSpan.FromSeconds(2);
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string key, TimeSpan window, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            List<CommandReply> replies = await RunAsync(new List<string[]>
            {
                new string[] { "SET", KeyPrefix + key, "0", "PX", Milliseconds(window), "NX" },
                new string[] { "INCR", KeyPrefix + key }
            }, token).ConfigureAwait(false);
            return replies[1].Integer;
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string key, long amount, TimeSpan window, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            List<CommandReply> replies = await RunAsync(new List<string[]>
            {
                new string[] { "SET", KeyPrefix + key, "0", "PX", Milliseconds(window), "NX" },
                new string[] { "INCRBY", KeyPrefix + key, amount.ToString(CultureInfo.InvariantCulture) }
            }, token).ConfigureAwait(false);
            return replies[1].Integer;
        }

        /// <inheritdoc />
        public async Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            List<CommandReply> replies = await RunAsync(new List<string[]> { new string[] { "GET", KeyPrefix + key } }, token).ConfigureAwait(false);
            return RespConnection.Text(replies[0]);
        }

        /// <inheritdoc />
        public async Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(value);
            await RunAsync(new List<string[]> { new string[] { "SET", KeyPrefix + key, value, "PX", Milliseconds(timeToLive) } }, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(value);
            List<CommandReply> replies = await RunAsync(new List<string[]> { new string[] { "SET", KeyPrefix + key, value, "PX", Milliseconds(timeToLive), "NX" } }, token).ConfigureAwait(false);
            return !replies[0].IsNull;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            List<CommandReply> replies = await RunAsync(new List<string[]> { new string[] { "DEL", KeyPrefix + key } }, token).ConfigureAwait(false);
            return replies[0].Integer > 0;
        }

        /// <inheritdoc />
        public async Task<bool> PingAsync(CancellationToken token = default)
        {
            try
            {
                await RunAsync(new List<string[]> { new string[] { "PING" } }, token, _ProbeTimeout).ConfigureAwait(false);
                return true;
            }
            catch (SharedStoreException)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<SharedCounter> ReadCounterAsync(string key, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            List<CommandReply> replies = await RunAsync(new List<string[]>
            {
                new string[] { "GET", KeyPrefix + key },
                new string[] { "PTTL", KeyPrefix + key }
            }, token).ConfigureAwait(false);
            SharedCounter counter = new SharedCounter();
            string? text = RespConnection.Text(replies[0]);
            long count;
            if (text != null && Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) counter.Count = count;
            if (replies[1].Integer > 0) counter.TimeToLive = TimeSpan.FromMilliseconds(replies[1].Integer);
            return counter;
        }

        /// <inheritdoc />
        public async Task PublishAsync(string channel, string message, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(channel);
            ArgumentNullException.ThrowIfNull(message);
            await RunAsync(new List<string[]> { new string[] { "PUBLISH", channel, message } }, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public IDisposable Subscribe(string channel, Action<string> onMessage, Action? onReconnect = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(channel);
            ArgumentNullException.ThrowIfNull(onMessage);
            RespSubscription subscription = new RespSubscription(_Nodes, channel, onMessage, onReconnect, _Stopping.Token);
            subscription.Start();
            return subscription;
        }

        /// <inheritdoc />
        public async Task<ReadinessCheckResult> CheckAsync(CancellationToken token)
        {
            try
            {
                await RunAsync(new List<string[]> { new string[] { "PING" } }, token, _ProbeTimeout).ConfigureAwait(false);
                return new ReadinessCheckResult(Name, true, "reachable");
            }
            catch (SharedStoreException e)
            {
                ReadinessCheckResult result = new ReadinessCheckResult(Name, true, "degraded: per-replica fallback (" + e.Message + ")");
                result.Degraded = true;
                return result;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Stopping.Cancel();
            CloseIdle();
            _Stopping.Dispose();
        }

        private static string Operation(List<string[]> commands)
        {
            // The last command names the operation: SET NX then INCR or INCRBY is an increment, GET then PTTL a
            // counter read, a lone SET a write, and DEL a delete.
            string name = commands.Count > 0 && commands[commands.Count - 1].Length > 0 ? commands[commands.Count - 1][0] : "none";
            switch (name)
            {
                case "INCR": return "incr";
                case "INCRBY": return "incr";
                case "PTTL": return "get";
                case "GET": return "get";
                case "SET": return "set";
                case "DEL": return "delete";
                case "PUBLISH": return "publish";
                case "PING": return "ping";
                default: return "other";
            }
        }

        private static string Milliseconds(TimeSpan span)
        {
            return Math.Max(1, (long)span.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
        }

        private Task<List<CommandReply>> RunAsync(List<string[]> commands, CancellationToken token)
        {
            return RunAsync(commands, token, _Timeout);
        }

        private async Task<List<CommandReply>> RunAsync(List<string[]> commands, CancellationToken token, TimeSpan timeout)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token, _Stopping.Token))
            {
                limit.CancelAfter(timeout);
                bool entered = false;
                NodeEndpoint node = _Nodes.Current;
                RespConnection? connection = null;
                try
                {
                    await _Slots.WaitAsync(limit.Token).ConfigureAwait(false);
                    entered = true;
                    if (!_Idle.TryTake(out connection))
                    {
                        node = _Nodes.Current;
                        connection = await RespConnection.ConnectAsync(node.Host, node.Port, _Container, limit.Token).ConfigureAwait(false);
                    }

                    List<CommandReply> replies = await connection.SendAsync(commands, limit.Token).ConfigureAwait(false);
                    foreach (CommandReply reply in replies)
                    {
                        if (reply.IsError) throw new SharedStoreException("The node answered " + RespConnection.Text(reply));
                    }

                    // Back to the pool only after a complete exchange, so a connection never holds a stray reply.
                    if (_Disposed) connection.Dispose();
                    else _Idle.Add(connection);
                    connection = null;
                    _Available = true;
                    WardenTelemetry.RecordSharedStateCall(Operation(commands), "success");
                    return replies;
                }
                catch (Exception e) when (e is SocketException || e is IOException || e is OperationCanceledException || e is SharedStoreException)
                {
                    connection?.Dispose();
                    connection = null;
                    if (token.IsCancellationRequested) throw;
                    CloseIdle();
                    _Available = false;
                    WardenTelemetry.RecordSharedStateCall(Operation(commands), "error");

                    // A node that answered with an error is reachable; any other failure moves to the next node.
                    if (!(e is SharedStoreException)) _Nodes.Failed(node);
                    if (e is SharedStoreException) throw;
                    throw new SharedStoreException("The shared state store is unreachable: " + e.Message, e);
                }
                finally
                {
                    connection?.Dispose();
                    if (entered) _Slots.Release();
                }
            }
        }

        private void CloseIdle()
        {
            RespConnection? idle;
            while (_Idle.TryTake(out idle)) idle.Dispose();
        }
    }
}
