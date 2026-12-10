namespace PepperX.Warden.Core.SharedState
{
    using System;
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

    /// <summary>
    /// The shared state store on the nodes (D11, W14.4): the reserved container (default <c>wx-system-state</c>),
    /// reached directly over RESP with <c>PEPPERX.SELECT</c>. One pipelined connection for commands, reopened after a
    /// failure (DNS may give another node; with a node list, the next node is used); one connection per subscription. Also the <c>sharedstate</c> readiness
    /// check, which stays ready and reports <see cref="ReadinessCheckResult.Degraded"/> while the store is
    /// unreachable, because callers fall back to per-replica state. Thread-safe.
    /// </summary>
    public sealed class RespSharedStore : ISharedStore, IReadinessCheck, IDisposable
    {
        /// <summary>
        /// Key prefix for everything Warden stores.
        /// </summary>
        public const string KeyPrefix = "wx:";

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
        private readonly SemaphoreSlim _Lock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Stopping = new CancellationTokenSource();
        private RespConnection? _Connection = null;
        private NodeEndpoint? _ConnectedTo = null;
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
            _Connection?.Dispose();
            _Connection = null;
            _Stopping.Dispose();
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
                try
                {
                    await _Lock.WaitAsync(limit.Token).ConfigureAwait(false);
                    entered = true;
                    if (_Connection == null)
                    {
                        node = _Nodes.Current;
                        _Connection = await RespConnection.ConnectAsync(node.Host, node.Port, _Container, limit.Token).ConfigureAwait(false);
                        _ConnectedTo = node;
                    }
                    List<CommandReply> replies = await _Connection.SendAsync(commands, limit.Token).ConfigureAwait(false);
                    foreach (CommandReply reply in replies)
                    {
                        if (reply.IsError) throw new SharedStoreException("The node answered " + RespConnection.Text(reply));
                    }

                    _Available = true;
                    return replies;
                }
                catch (Exception e) when (e is SocketException || e is IOException || e is OperationCanceledException || e is SharedStoreException)
                {
                    if (token.IsCancellationRequested) throw;
                    _Connection?.Dispose();
                    _Connection = null;
                    _Available = false;

                    // A node that answered with an error is reachable; any other failure moves to the next node.
                    if (!(e is SharedStoreException)) _Nodes.Failed(_ConnectedTo ?? node);
                    _ConnectedTo = null;
                    if (e is SharedStoreException) throw;
                    throw new SharedStoreException("The shared state store is unreachable: " + e.Message, e);
                }
                finally
                {
                    if (entered) _Lock.Release();
                }
            }
        }
    }
}
