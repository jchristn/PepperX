namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.SharedState;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Proxy status and node drain (W14.5). A node is one address of <c>Backend.NodeHostname</c>; draining it drains
    /// its instance of the REST origin, and every other surface's instance at that address follows (they take their
    /// health from REST, paired by address). A drain is recorded in Warden's database as a <c>node-drain:</c> lease row
    /// so every replica applies it: at once on this replica, on the others when the shared store's <c>wx.proxy</c>
    /// channel tells them or on their next maintenance tick (10 seconds). An origin drain does not close intercepted
    /// WebSocket connections, so at the drain deadline (the drain start plus <c>Shutdown.DrainTimeoutMs</c>) each replica
    /// closes its own with 1001 and clients reconnect to another node; TCP sessions are closed by Switchboard after the
    /// same time (the TCP endpoints' <c>DrainTimeoutMs</c>). Replicas are listed from the heartbeat lease each one renews
    /// (<c>instance:</c> rows). Also a readiness check that reports degraded while no node is in rotation. Thread-safe.
    /// </summary>
    public sealed class ProxyControl : IReadinessCheck, IDisposable
    {
        /// <summary>
        /// Name prefix of the lease rows that record node drains.
        /// </summary>
        public const string DrainLeasePrefix = "node-drain:";

        /// <summary>
        /// Holder of every node drain row.
        /// </summary>
        public const string DrainHolder = "warden-drain";

        /// <summary>
        /// Name prefix of each replica's heartbeat lease.
        /// </summary>
        public const string InstanceLeasePrefix = "instance:";

        /// <summary>
        /// Name prefix of the lease a replica takes when it starts shutting down.
        /// </summary>
        public const string DrainingLeasePrefix = "instance-draining:";

        /// <summary>
        /// The shared store channel that tells replicas to apply drain changes at once.
        /// </summary>
        public const string Channel = "wx.proxy";

        /// <summary>
        /// The WebSocket close code used at the drain deadline (going away).
        /// </summary>
        public const int WebSocketCloseCode = 1001;

        /// <summary>
        /// How long after its heartbeat expires a replica is still listed (as not alive) before its row is removed.
        /// </summary>
        public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

        /// <inheritdoc />
        public string Name
        {
            get
            {
                return "proxy";
            }
        }

        /// <summary>
        /// This replica's instance ID (its lease holder ID).
        /// </summary>
        public string InstanceId { get; }

        private const string _Header = "[ProxyControl] ";
        private static readonly DateTime _DrainExpiry = new DateTime(2100, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly string[] _NodeOrigins = new string[]
        {
            DataPlaneIds.RestOrigin, DataPlaneIds.S3Origin, DataPlaneIds.WebsocketOrigin, DataPlaneIds.McpHttpOrigin, DataPlaneIds.McpTcpOrigin, DataPlaneIds.RespOrigin
        };

        private readonly DatabaseDriverBase _Database;
        private readonly Func<SwitchboardHost?> _Host;
        private readonly Func<WardenSettings> _Settings;
        private readonly ReadinessService _Readiness;
        private readonly ISharedStore? _Store;
        private readonly LoggingModule _Logging;
        private readonly IDisposable? _Subscription;
        private readonly SemaphoreSlim _SyncGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _Closes = new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        private int _Disposed = 0;

        /// <summary>
        /// Instantiate and, with a shared store, subscribe to <see cref="Channel"/>.
        /// </summary>
        /// <param name="database">Warden's database.</param>
        /// <param name="instanceId">This replica's lease holder ID.</param>
        /// <param name="host">Returns the data plane, or null while it is not running.</param>
        /// <param name="settings">Returns the live settings.</param>
        /// <param name="readiness">This replica's readiness (for its own draining state).</param>
        /// <param name="store">The shared store, or null.</param>
        /// <param name="logging">Logging.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ProxyControl(DatabaseDriverBase database, string instanceId, Func<SwitchboardHost?> host, Func<WardenSettings> settings, ReadinessService readiness, ISharedStore? store, LoggingModule logging)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            ArgumentException.ThrowIfNullOrEmpty(instanceId);
            InstanceId = instanceId;
            _Host = host ?? throw new ArgumentNullException(nameof(host));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _Store = store;
            if (store != null) _Subscription = store.Subscribe(Channel, OnMessage, OnReconnect);
        }

        /// <summary>
        /// The heartbeat lease name of a replica: a short hash of its holder ID, since lease names are at most 64
        /// characters.
        /// </summary>
        /// <param name="holderId">Holder ID.</param>
        /// <returns>The lease name.</returns>
        public static string InstanceLeaseName(string holderId)
        {
            ArgumentException.ThrowIfNullOrEmpty(holderId);
            return InstanceLeasePrefix + Hash(holderId);
        }

        /// <summary>
        /// The node address a node ID names: an address, or an instance identifier such as <c>node-rest@10.0.0.7</c>.
        /// </summary>
        /// <param name="nodeId">Node ID.</param>
        /// <returns>The address in canonical form, or null when it is not an IP address.</returns>
        public static string? NodeAddress(string? nodeId)
        {
            if (String.IsNullOrWhiteSpace(nodeId)) return null;
            string value = nodeId.Trim();
            int at = value.LastIndexOf('@');
            if (at >= 0) value = value.Substring(at + 1);
            IPAddress? address;
            if (!IPAddress.TryParse(value, out address) || address == null) return null;
            return address.ToString();
        }

        /// <summary>
        /// The nodes this replica sees, with the drains recorded in the database (including drained nodes that no
        /// longer resolve), ordered by address.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The nodes. Never null; empty while the data plane is not running.</returns>
        public async Task<List<ProxyNode>> ListNodesAsync(CancellationToken token = default)
        {
            Dictionary<string, Lease> drains = await ReadDrainsAsync(token).ConfigureAwait(false);
            return BuildNodes(_Host()?.Daemon, drains);
        }

        /// <summary>
        /// One node.
        /// </summary>
        /// <param name="nodeId">Node ID (address or instance identifier).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The node, or null when no such node is seen or recorded.</returns>
        public async Task<ProxyNode?> ReadNodeAsync(string nodeId, CancellationToken token = default)
        {
            string? address = NodeAddress(nodeId);
            if (address == null) return null;
            foreach (ProxyNode node in await ListNodesAsync(token).ConfigureAwait(false))
            {
                if (String.Equals(node.Id, address, StringComparison.Ordinal)) return node;
            }

            return null;
        }

        /// <summary>
        /// Drain a node on every replica: record it, apply it here, and tell the other replicas.
        /// </summary>
        /// <param name="nodeId">Node ID (address or instance identifier).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The node after the change, or null when no such node is seen or recorded.</returns>
        /// <exception cref="InvalidOperationException">The data plane is not running.</exception>
        public async Task<ProxyNode?> DrainAsync(string nodeId, CancellationToken token = default)
        {
            if (_Host()?.Daemon == null) throw new InvalidOperationException("The data plane is not running.");
            ProxyNode? node = await ReadNodeAsync(nodeId, token).ConfigureAwait(false);
            if (node == null) return null;
            DateTime now = DateTime.UtcNow;
            bool recorded = await _Database.Leases.TryAcquireAsync(DrainLeasePrefix + node.Id, DrainHolder, now, _DrainExpiry, token).ConfigureAwait(false);
            if (!recorded) throw new InvalidOperationException("The drain of " + node.Id + " could not be recorded.");
            _Logging.Info(_Header + "node " + node.Id + " draining");
            await SyncAsync(token).ConfigureAwait(false);
            await PublishAsync(token).ConfigureAwait(false);
            return await ReadNodeAsync(node.Id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// End a node's drain on every replica. A node that is recorded but no longer resolves has its record removed.
        /// </summary>
        /// <param name="nodeId">Node ID (address or instance identifier).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The node after the change, or null when no such node is seen or recorded; a removed record that no
        /// longer resolves is returned as it was, with <see cref="ProxyNode.Draining"/> false.</returns>
        /// <exception cref="InvalidOperationException">The data plane is not running.</exception>
        public async Task<ProxyNode?> UndrainAsync(string nodeId, CancellationToken token = default)
        {
            if (_Host()?.Daemon == null) throw new InvalidOperationException("The data plane is not running.");
            ProxyNode? node = await ReadNodeAsync(nodeId, token).ConfigureAwait(false);
            if (node == null) return null;
            await _Database.Leases.ReleaseAsync(DrainLeasePrefix + node.Id, DrainHolder, token).ConfigureAwait(false);
            _Logging.Info(_Header + "node " + node.Id + " drain ended");
            await SyncAsync(token).ConfigureAwait(false);
            await PublishAsync(token).ConfigureAwait(false);
            ProxyNode? after = await ReadNodeAsync(node.Id, token).ConfigureAwait(false);
            if (after != null) return after;
            node.Draining = false;
            node.DrainRequested = false;
            node.DrainStartedUtc = null;
            node.DrainDeadlineUtc = null;
            return node;
        }

        /// <summary>
        /// Apply the recorded drains to this replica's data plane: drain recorded nodes, end the drains of nodes no
        /// longer recorded, and schedule the WebSocket closes. Run on each maintenance tick and on each
        /// <see cref="Channel"/> message. Never throws for a node that is gone.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task SyncAsync(CancellationToken token = default)
        {
            await _SyncGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                Dictionary<string, Lease> drains = await ReadDrainsAsync(token).ConfigureAwait(false);
                SwitchboardDaemon? daemon = _Host()?.Daemon;
                if (daemon == null) return;

                foreach (OriginStatus status in daemon.Origins.List())
                {
                    if (!String.Equals(status.Identifier, DataPlaneIds.RestOrigin, StringComparison.Ordinal) || status.Drain.Instances == null) continue;
                    foreach (OriginDrainStatus instance in status.Drain.Instances)
                    {
                        string? address = instance.Address != null ? NodeAddress(instance.Address) : NodeAddress(instance.Identifier);
                        if (address == null) continue;
                        bool wanted = drains.ContainsKey(address);
                        try
                        {
                            if (wanted && !instance.DrainedDirectly) await daemon.Origins.DrainAsync(instance.Identifier, token).ConfigureAwait(false);
                            else if (!wanted && instance.DrainedDirectly) await daemon.Origins.UndrainAsync(instance.Identifier, token).ConfigureAwait(false);
                        }
                        catch (KeyNotFoundException)
                        {
                        }
                    }
                }

                int timeoutMs = _Settings().Shutdown.DrainTimeoutMs;
                foreach (KeyValuePair<string, Lease> drain in drains)
                {
                    ScheduleClose(drain.Key, drain.Value.CreatedUtc.AddMilliseconds(timeoutMs));
                }

                foreach (string address in new List<string>(_Closes.Keys))
                {
                    if (drains.ContainsKey(address)) continue;
                    CancellationTokenSource? cts;
                    if (_Closes.TryRemove(address, out cts))
                    {
                        cts.Cancel();
                        cts.Dispose();
                    }
                }
            }
            finally
            {
                _SyncGate.Release();
            }
        }

        /// <summary>
        /// Close this replica's intercepted WebSocket connections to a node with 1001.
        /// </summary>
        /// <param name="address">Node address.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of connections closed.</returns>
        public async Task<int> CloseWebSocketsAsync(string address, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(address);
            SwitchboardDaemon? daemon = _Host()?.Daemon;
            if (daemon == null) return 0;
            List<Task> closes = new List<Task>();
            foreach (IWebSocketConnectionHandle handle in daemon.GetWebSocketConnections(null!))
            {
                if (!handle.IsOpen || !SameAddress(handle.OriginId, address)) continue;
                closes.Add(CloseOneAsync(handle, token));
            }

            await Task.WhenAll(closes).ConfigureAwait(false);
            if (closes.Count > 0) _Logging.Info(_Header + "closed " + closes.Count + " WebSocket connection(s) to draining node " + address);
            return closes.Count;
        }

        /// <summary>
        /// The Warden replicas: every heartbeat row, alive or expired within <see cref="StaleAfter"/>, with the
        /// singleton leases each holds. Rows expired longer ago are removed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The replicas, ordered by ID. Never null; always includes this replica.</returns>
        public async Task<List<WardenInstance>> ListInstancesAsync(CancellationToken token = default)
        {
            List<Lease> leases = await _Database.Leases.ListAsync(String.Empty, token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            SortedDictionary<string, WardenInstance> instances = new SortedDictionary<string, WardenInstance>(StringComparer.Ordinal);
            foreach (Lease lease in leases)
            {
                if (!lease.Name.StartsWith(InstanceLeasePrefix, StringComparison.Ordinal)) continue;
                if (lease.ExpiresUtc < now - StaleAfter)
                {
                    await _Database.Leases.ReleaseAsync(lease.Name, lease.Holder, token).ConfigureAwait(false);
                    continue;
                }

                WardenInstance instance = new WardenInstance();
                instance.Id = lease.Holder;
                instance.Hostname = HostOf(lease.Holder);
                instance.Alive = lease.ExpiresUtc > now;
                instance.StartedUtc = lease.CreatedUtc;
                instance.LastHeartbeatUtc = lease.LastUpdateUtc;
                instance.ExpiresUtc = lease.ExpiresUtc;
                instances[lease.Holder] = instance;
            }

            WardenInstance? self;
            if (!instances.TryGetValue(InstanceId, out self))
            {
                self = new WardenInstance();
                self.Id = InstanceId;
                self.Hostname = HostOf(InstanceId);
                instances[InstanceId] = self;
            }

            self.Self = true;
            self.Alive = true;
            self.Version = PepperX.Warden.Core.Constants.ProductVersion;
            self.Draining = _Readiness.Draining;

            foreach (Lease lease in leases)
            {
                if (lease.ExpiresUtc <= now) continue;
                if (lease.Name.StartsWith(InstanceLeasePrefix, StringComparison.Ordinal) || lease.Name.StartsWith(DrainLeasePrefix, StringComparison.Ordinal)) continue;
                WardenInstance? holder;
                if (!instances.TryGetValue(lease.Holder, out holder)) continue;
                if (lease.Name.StartsWith(DrainingLeasePrefix, StringComparison.Ordinal)) holder.Draining = true;
                else holder.Leases.Add(lease.Name);
            }

            return new List<WardenInstance>(instances.Values);
        }

        /// <summary>
        /// Record that this replica is shutting down, so other replicas list it as draining until it stops. Never
        /// throws.
        /// </summary>
        /// <param name="lifetime">How long the record lasts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task MarkDrainingAsync(TimeSpan lifetime, CancellationToken token = default)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                await _Database.Leases.TryAcquireAsync(DrainingLeasePrefix + Hash(InstanceId), InstanceId, now, now + lifetime, token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _Logging.Debug(_Header + "could not record this replica's drain: " + e.Message);
            }
        }

        /// <inheritdoc />
        public Task<ReadinessCheckResult> CheckAsync(CancellationToken token)
        {
            SwitchboardDaemon? daemon = _Host()?.Daemon;
            if (daemon == null) return Task.FromResult(new ReadinessCheckResult(Name, true, "data plane not running"));
            List<ProxyNode> nodes = BuildNodes(daemon, null);
            int inRotation = 0;
            foreach (ProxyNode node in nodes)
            {
                if (node.Present && node.Healthy && !node.Draining) inRotation++;
            }

            ReadinessCheckResult result = new ReadinessCheckResult(Name, true, inRotation + " of " + nodes.Count + " node(s) in rotation");
            result.Degraded = inRotation == 0;
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            _Subscription?.Dispose();
            foreach (string address in new List<string>(_Closes.Keys))
            {
                CancellationTokenSource? cts;
                if (_Closes.TryRemove(address, out cts))
                {
                    cts.Cancel();
                    cts.Dispose();
                }
            }
        }

        private async Task<Dictionary<string, Lease>> ReadDrainsAsync(CancellationToken token)
        {
            Dictionary<string, Lease> drains = new Dictionary<string, Lease>(StringComparer.Ordinal);
            foreach (Lease lease in await _Database.Leases.ListAsync(DrainLeasePrefix, token).ConfigureAwait(false))
            {
                string? address = NodeAddress(lease.Name.Substring(DrainLeasePrefix.Length));
                if (address != null) drains[address] = lease;
            }

            return drains;
        }

        private List<ProxyNode> BuildNodes(SwitchboardDaemon? daemon, Dictionary<string, Lease>? drains)
        {
            SortedDictionary<string, ProxyNode> nodes = new SortedDictionary<string, ProxyNode>(StringComparer.Ordinal);
            if (daemon == null) return new List<ProxyNode>();
            Dictionary<string, long> webSockets = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (IWebSocketConnectionHandle handle in daemon.GetWebSocketConnections(null!))
            {
                if (!handle.IsOpen) continue;
                string? address = NodeAddress(handle.OriginId);
                if (address == null) continue;
                long count;
                webSockets.TryGetValue(address, out count);
                webSockets[address] = count + 1;
            }

            foreach (OriginStatus status in daemon.Origins.List())
            {
                if (Array.IndexOf(_NodeOrigins, status.Identifier) < 0 || status.Health.Instances == null) continue;
                bool isRest = String.Equals(status.Identifier, DataPlaneIds.RestOrigin, StringComparison.Ordinal);
                foreach (OriginServerHealthStatus health in status.Health.Instances)
                {
                    string? address = health.Address != null ? NodeAddress(health.Address) : NodeAddress(health.Identifier);
                    if (address == null) continue;
                    ProxyNode node = NodeFor(nodes, address);
                    node.Present = true;
                    OriginDrainStatus? drain = FindDrain(status.Drain, health.Identifier);
                    ProxyNodeSurface surface = new ProxyNodeSurface();
                    surface.Origin = status.Identifier;
                    surface.Instance = health.Identifier;
                    surface.Port = health.Port;
                    surface.Healthy = health.IsHealthy;
                    surface.Draining = health.Draining;
                    surface.InFlightRequests = drain != null ? drain.InFlightRequests : 0;
                    surface.TcpConnections = drain != null ? drain.TcpConnections : health.TcpConnections;
                    node.Surfaces.Add(surface);
                    node.InFlightRequests += surface.InFlightRequests;
                    node.TcpConnections += surface.TcpConnections;
                    if (isRest)
                    {
                        node.Port = health.Port;
                        node.Healthy = health.IsHealthy;
                        node.Draining = health.Draining;
                        node.DrainStartedUtc = health.DrainStartedUtc;
                        node.LastCheckUtc = health.LastCheckUtc;
                        node.LastError = health.LastError;
                    }
                }
            }

            if (drains != null)
            {
                int timeoutMs = _Settings().Shutdown.DrainTimeoutMs;
                foreach (KeyValuePair<string, Lease> drain in drains)
                {
                    ProxyNode node = NodeFor(nodes, drain.Key);
                    node.DrainRequested = true;
                    if (!node.Present) node.Draining = true;
                    if (!node.DrainStartedUtc.HasValue) node.DrainStartedUtc = drain.Value.CreatedUtc;
                    node.DrainDeadlineUtc = drain.Value.CreatedUtc.AddMilliseconds(timeoutMs);
                }
            }

            int restPort = _Settings().Backend.RestPort;
            foreach (ProxyNode node in nodes.Values)
            {
                if (node.Port == 0) node.Port = restPort;
                long count;
                if (webSockets.TryGetValue(node.Id, out count)) node.WebSocketConnections = count;
                node.Idle = node.InFlightRequests == 0 && node.TcpConnections == 0 && node.WebSocketConnections == 0;
                node.ReportedBy = InstanceId;
            }

            return new List<ProxyNode>(nodes.Values);
        }

        private static ProxyNode NodeFor(SortedDictionary<string, ProxyNode> nodes, string address)
        {
            ProxyNode? node;
            if (nodes.TryGetValue(address, out node)) return node;
            node = new ProxyNode();
            node.Id = address;
            node.Hostname = address;
            nodes[address] = node;
            return node;
        }

        private static OriginDrainStatus? FindDrain(OriginDrainStatus drain, string instanceId)
        {
            if (drain.Instances == null) return null;
            foreach (OriginDrainStatus instance in drain.Instances)
            {
                if (String.Equals(instance.Identifier, instanceId, StringComparison.Ordinal)) return instance;
            }

            return null;
        }

        private static bool SameAddress(string? originId, string address)
        {
            string? other = NodeAddress(originId);
            return other != null && String.Equals(other, address, StringComparison.Ordinal);
        }

        private void ScheduleClose(string address, DateTime deadlineUtc)
        {
            if (Volatile.Read(ref _Disposed) == 1 || _Closes.ContainsKey(address)) return;
            CancellationTokenSource cts = new CancellationTokenSource();
            if (!_Closes.TryAdd(address, cts))
            {
                cts.Dispose();
                return;
            }

            CancellationToken token = cts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    TimeSpan wait = deadlineUtc - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, token).ConfigureAwait(false);
                    await CloseWebSocketsAsync(address, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception e)
                {
                    _Logging.Warn(_Header + "closing WebSocket connections to " + address + " failed: " + e.Message);
                }
            }, CancellationToken.None);
        }

        private async Task CloseOneAsync(IWebSocketConnectionHandle handle, CancellationToken token)
        {
            try
            {
                await handle.CloseAsync(WebSocketCloseCode, "node draining", token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _Logging.Debug(_Header + "WebSocket " + handle.ConnectionId + " close failed: " + e.Message);
            }
        }

        private async Task PublishAsync(CancellationToken token)
        {
            ISharedStore? store = _Store;
            if (store == null) return;
            try
            {
                await store.PublishAsync(Channel, InstanceId, token).ConfigureAwait(false);
            }
            catch (SharedStoreException e)
            {
                _Logging.Debug(_Header + "drain change not published (replicas apply it on their next tick): " + e.Message);
            }
        }

        private void OnMessage(string message)
        {
            if (String.Equals(message, InstanceId, StringComparison.Ordinal)) return;
            Resync();
        }

        private void OnReconnect()
        {
            Resync();
        }

        private void Resync()
        {
            if (Volatile.Read(ref _Disposed) == 1) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await SyncAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    _Logging.Warn(_Header + "drain sync failed: " + e.Message);
                }
            }, CancellationToken.None);
        }

        private static string HostOf(string holderId)
        {
            int dash = holderId.LastIndexOf('-');
            return dash > 0 ? holderId.Substring(0, dash) : holderId;
        }

        private static string Hash(string value)
        {
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return Convert.ToHexString(digest, 0, 8).ToLowerInvariant();
        }
    }
}
