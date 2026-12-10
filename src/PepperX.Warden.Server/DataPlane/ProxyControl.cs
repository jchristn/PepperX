namespace PepperX.Warden.Server.DataPlane
{
    using System;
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
    /// Proxy status and node drain (W14.5). A node is one address of <c>Backend.NodeHostname</c>, or, with a static list
    /// (<c>Backend.Nodes</c>), one listed node named by its <c>Name</c>. Draining it drains its instance of the REST
    /// origin (with a list, its own REST origin, <c>node-rest@{name}</c>), and every other surface's instance of that
    /// node follows (they take their health from REST, paired by address or by name). A drain is recorded in Warden's database as a <c>node-drain:</c> lease row
    /// so every replica applies it: at once on this replica, on the others when the shared store's <c>wx.proxy</c>
    /// channel tells them or on their next maintenance tick (10 seconds). Each replica drains its instance with one
    /// deadline (Switchboard 7.2 <c>OriginDrainOptions</c>, SB-7): the drain start plus <c>Shutdown.DrainTimeoutMs</c>,
    /// at which Switchboard moves learned pins, closes TCP sessions, and closes WebSockets on the node (intercepted ones
    /// with 1001), so clients reconnect to another node. Replicas are listed from the heartbeat lease each one renews
    /// (<c>instance:</c> rows). Also a readiness check that reports degraded while a node that is not drained is
    /// unhealthy, or while no node is in rotation. Thread-safe.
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
        /// Name prefix of the lease that publishes a replica's version, renewed with its heartbeat. The name is the
        /// prefix, the hash of the holder ID, a colon, and the version (see <see cref="VersionLeaseName"/>), so every
        /// replica can list every other replica's version from the shared database.
        /// </summary>
        public const string VersionLeasePrefix = "instance-version:";

        /// <summary>
        /// The shared store channel that tells replicas to apply drain changes at once.
        /// </summary>
        public const string Channel = "wx.proxy";

        /// <summary>
        /// The WebSocket close code Switchboard sends at the drain deadline (going away).
        /// </summary>
        public const int WebSocketCloseCode = 1001;

        /// <summary>
        /// How long after its heartbeat expires a replica is still listed (as not alive) before its rows are removed.
        /// A replica renews its heartbeat every 10 seconds for 30 seconds, so one that stops without shutting down
        /// (killed, or its container recreated under a new host name) is listed as expired 30 seconds after its last
        /// heartbeat and leaves the list 60 seconds after that. One that shuts down gracefully leaves at once.
        /// </summary>
        public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Whether this replica starts a data plane. While it is expected but not running yet (the management API
        /// starts first), the check reports not ready, so readiness never answers <c>200</c> before the data plane
        /// listens. Default false.
        /// </summary>
        public bool DataPlaneExpected
        {
            get
            {
                return Volatile.Read(ref _DataPlaneExpected);
            }
            set
            {
                Volatile.Write(ref _DataPlaneExpected, value);
            }
        }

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

        private readonly DatabaseDriverBase _Database;
        private readonly Func<SwitchboardHost?> _Host;
        private readonly Func<WardenSettings> _Settings;
        private readonly ReadinessService _Readiness;
        private readonly ISharedStore? _Store;
        private readonly LoggingModule _Logging;
        private readonly IDisposable? _Subscription;
        private readonly SemaphoreSlim _SyncGate = new SemaphoreSlim(1, 1);
        private int _Disposed = 0;
        private bool _DataPlaneExpected = false;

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
        /// The lease name that publishes a replica's version: <see cref="VersionLeasePrefix"/>, a short hash of the
        /// holder ID, a colon, and the version, keeping only letters, digits, and <c>.+-</c> and cut to fit the
        /// 64-character lease name.
        /// </summary>
        /// <param name="holderId">Holder ID.</param>
        /// <param name="version">Version, such as <c>0.2.0</c>.</param>
        /// <returns>The lease name.</returns>
        public static string VersionLeaseName(string holderId, string version)
        {
            ArgumentException.ThrowIfNullOrEmpty(holderId);
            ArgumentException.ThrowIfNullOrEmpty(version);
            StringBuilder name = new StringBuilder(VersionLeasePrefix + Hash(holderId) + ":");
            foreach (char c in version)
            {
                if (name.Length >= 64) break;
                if (Char.IsAsciiLetterOrDigit(c) || c == '.' || c == '+' || c == '-') name.Append(c);
            }

            return name.ToString();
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
        /// The node a node ID names under the running settings. With <c>Backend.NodeHostname</c>, its address (see
        /// <see cref="NodeAddress"/>). With <c>Backend.Nodes</c>, a node name, or an origin identifier such as
        /// <c>node-rest@node-1</c>: the name after <c>@</c>, which need not be in the list any more (a drained node
        /// removed from the list is still listed, so its drain can be ended).
        /// </summary>
        /// <param name="nodeId">Node ID.</param>
        /// <returns>The node's key (an address or a name), or null when the ID names no node.</returns>
        public string? NodeKey(string? nodeId)
        {
            if (!_Settings().Backend.HasNodeList()) return NodeAddress(nodeId);
            if (String.IsNullOrWhiteSpace(nodeId)) return null;
            string value = nodeId.Trim();
            int at = value.LastIndexOf('@');
            if (at >= 0) value = value.Substring(at + 1);
            return BackendNode.IsValidName(value) ? value : null;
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
            string? key = NodeKey(nodeId);
            if (key == null) return null;
            foreach (ProxyNode node in await ListNodesAsync(token).ConfigureAwait(false))
            {
                if (String.Equals(node.Id, key, StringComparison.Ordinal)) return node;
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
        /// Apply the recorded drains to this replica's data plane: drain recorded nodes with the deadline left from the
        /// recorded start, and end the drains of nodes no longer recorded (which cancels Switchboard's pending closes).
        /// Run on each maintenance tick and on each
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
                    if (!String.Equals(DataPlaneIds.SurfaceOriginOf(status.Identifier), DataPlaneIds.RestOrigin, StringComparison.Ordinal)) continue;
                    foreach (OriginDrainStatus instance in DrainInstances(status))
                    {
                        string? key = instance.Address != null ? NodeAddress(instance.Address) : NodeKey(instance.Identifier);
                        if (key == null) continue;
                        Lease? drain;
                        bool wanted = drains.TryGetValue(key, out drain);
                        try
                        {
                            if (wanted && !instance.DrainedDirectly) await daemon.Origins.DrainAsync(instance.Identifier, DrainOptions(drain!.CreatedUtc), token).ConfigureAwait(false);
                            else if (!wanted && instance.DrainedDirectly) await daemon.Origins.UndrainAsync(instance.Identifier, token).ConfigureAwait(false);
                        }
                        catch (KeyNotFoundException)
                        {
                        }
                    }
                }

            }
            finally
            {
                _SyncGate.Release();
            }
        }

        /// <summary>
        /// The Warden replicas: every heartbeat row, alive or expired within <see cref="StaleAfter"/>, with the version
        /// each publishes and the singleton leases each holds. A replica's heartbeat, version, and shutdown rows
        /// expired longer ago are removed. <see cref="WardenInstance.Self"/> marks the replica that answered.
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
                if (!IsReplicaRow(lease.Name) || lease.ExpiresUtc >= now - StaleAfter) continue;
                await _Database.Leases.ReleaseAsync(lease.Name, lease.Holder, token).ConfigureAwait(false);
            }

            foreach (Lease lease in leases)
            {
                if (!lease.Name.StartsWith(InstanceLeasePrefix, StringComparison.Ordinal)) continue;
                if (lease.ExpiresUtc < now - StaleAfter) continue;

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
                if (lease.Name.StartsWith(InstanceLeasePrefix, StringComparison.Ordinal) || lease.Name.StartsWith(DrainLeasePrefix, StringComparison.Ordinal)) continue;
                WardenInstance? holder;
                if (!instances.TryGetValue(lease.Holder, out holder)) continue;
                if (lease.Name.StartsWith(VersionLeasePrefix, StringComparison.Ordinal))
                {
                    // Read even after it expires, so a replica listed as expired still shows the version it ran.
                    if (holder.Version == null) holder.Version = VersionOf(lease.Name);
                    continue;
                }

                if (lease.ExpiresUtc <= now) continue;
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
            if (daemon == null)
            {
                if (DataPlaneExpected) return Task.FromResult(new ReadinessCheckResult(Name, false, "data plane not started yet"));
                return Task.FromResult(new ReadinessCheckResult(Name, true, "data plane not running"));
            }

            List<ProxyNode> nodes = BuildNodes(daemon, null);
            int inRotation = 0;
            List<string> down = new List<string>();
            foreach (ProxyNode node in nodes)
            {
                if (!node.Present || node.Draining) continue;
                if (node.Healthy) inRotation++;
                else down.Add(node.Id);
            }

            // A drained node is out of rotation on purpose; a node that fails its health check is lost capacity, so the
            // replica stays ready (another node serves) but reports degraded.
            string detail = inRotation + " of " + nodes.Count + " node(s) in rotation";
            if (down.Count > 0) detail += "; unhealthy: " + String.Join(", ", down);
            ReadinessCheckResult result = new ReadinessCheckResult(Name, true, detail);
            result.Degraded = inRotation == 0 || down.Count > 0;
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            _Subscription?.Dispose();
        }

        private async Task<Dictionary<string, Lease>> ReadDrainsAsync(CancellationToken token)
        {
            Dictionary<string, Lease> drains = new Dictionary<string, Lease>(StringComparer.Ordinal);
            foreach (Lease lease in await _Database.Leases.ListAsync(DrainLeasePrefix, token).ConfigureAwait(false))
            {
                string? key = NodeKey(lease.Name.Substring(DrainLeasePrefix.Length));
                if (key != null) drains[key] = lease;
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
                string? address = NodeKey(handle.OriginId);
                if (address == null) continue;
                long count;
                webSockets.TryGetValue(address, out count);
                webSockets[address] = count + 1;
            }

            Dictionary<string, string> hosts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (BackendNode listed in _Settings().Backend.Nodes) hosts[listed.Name] = listed.Hostname;
            foreach (OriginStatus status in daemon.Origins.List())
            {
                string? surfaceOrigin = DataPlaneIds.SurfaceOriginOf(status.Identifier);
                if (surfaceOrigin == null) continue;
                bool isRest = String.Equals(surfaceOrigin, DataPlaneIds.RestOrigin, StringComparison.Ordinal);
                foreach (OriginServerHealthStatus health in HealthInstances(status))
                {
                    string? key = health.Address != null ? NodeAddress(health.Address) : NodeKey(health.Identifier);
                    if (key == null) continue;
                    ProxyNode node = NodeFor(nodes, key);
                    node.Present = true;
                    string? host;
                    if (hosts.TryGetValue(key, out host)) node.Hostname = host;
                    OriginDrainStatus? drain = FindDrain(status.Drain, health.Identifier);
                    ProxyNodeSurface surface = new ProxyNodeSurface();
                    surface.Origin = surfaceOrigin;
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

        private static List<OriginServerHealthStatus> HealthInstances(OriginStatus status)
        {
            // An origin expanded from DNS lists its instances; a listed node's origin (node-rest@name) is one instance.
            if (status.Health.Instances != null) return status.Health.Instances;
            List<OriginServerHealthStatus> single = new List<OriginServerHealthStatus>();
            if (status.Identifier.IndexOf('@') > 0) single.Add(status.Health);
            return single;
        }

        private static List<OriginDrainStatus> DrainInstances(OriginStatus status)
        {
            if (status.Drain.Instances != null) return status.Drain.Instances;
            List<OriginDrainStatus> single = new List<OriginDrainStatus>();
            if (status.Identifier.IndexOf('@') > 0) single.Add(status.Drain);
            return single;
        }

        private static OriginDrainStatus? FindDrain(OriginDrainStatus drain, string instanceId)
        {
            if (String.Equals(drain.Identifier, instanceId, StringComparison.Ordinal)) return drain;
            if (drain.Instances == null) return null;
            foreach (OriginDrainStatus instance in drain.Instances)
            {
                if (String.Equals(instance.Identifier, instanceId, StringComparison.Ordinal)) return instance;
            }

            return null;
        }

        /// <summary>
        /// The drain options for a drain recorded at <paramref name="startedUtc"/>: the time left until the start plus
        /// <c>Shutdown.DrainTimeoutMs</c> (0 once it has passed), closing WebSockets with <see cref="WebSocketCloseCode"/>.
        /// A replica that applies the drain later gets the same absolute deadline.
        /// </summary>
        /// <param name="startedUtc">When the drain was recorded.</param>
        /// <returns>The options.</returns>
        public OriginDrainOptions DrainOptions(DateTime startedUtc)
        {
            DateTime deadline = startedUtc.AddMilliseconds(_Settings().Shutdown.DrainTimeoutMs);
            double left = (deadline - DateTime.UtcNow).TotalMilliseconds;
            OriginDrainOptions options = new OriginDrainOptions();
            options.DeadlineMs = (int)Math.Clamp(Math.Ceiling(left), 0, OriginDrainOptions.MaxDeadlineMs);
            options.CloseWebSockets = true;
            options.WebSocketCloseCode = WebSocketCloseCode;
            return options;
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

        private static bool IsReplicaRow(string name)
        {
            return name.StartsWith(InstanceLeasePrefix, StringComparison.Ordinal)
                || name.StartsWith(VersionLeasePrefix, StringComparison.Ordinal)
                || name.StartsWith(DrainingLeasePrefix, StringComparison.Ordinal);
        }

        private static string? VersionOf(string versionLeaseName)
        {
            int colon = versionLeaseName.IndexOf(':', VersionLeasePrefix.Length);
            if (colon < 0 || colon == versionLeaseName.Length - 1) return null;
            return versionLeaseName.Substring(colon + 1);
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
