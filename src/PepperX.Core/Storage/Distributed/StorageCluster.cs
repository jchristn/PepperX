namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Security;
    using PepperX.StorageNode.Core.Services;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Core.Volumes;
    using SyslogLogging;

    /// <summary>
    /// The storage nodes as this controller sees them. It finds them, asks each how it is, agrees with the other controllers on which
    /// are down, and keeps the current <see cref="Topology"/>. It also hosts the in-process storage node when there are no others.
    /// </summary>
    public sealed class StorageCluster : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// Settings.
        /// </summary>
        public DistributedStorageSettings Settings { get; }

        /// <summary>
        /// Identifier of this controller.
        /// </summary>
        public string ControllerId { get; }

        /// <summary>
        /// The current view.
        /// </summary>
        public StorageTopology Topology
        {
            get
            {
                return _Topology ?? throw new InvalidOperationException("The storage cluster is not started.");
            }
        }

        /// <summary>
        /// The storage node inside this process, or null.
        /// </summary>
        public StorageNodeService? InProcessNode { get; private set; } = null;

        /// <summary>
        /// Called with the answer of a storage node that found damage. Null: nobody listens.
        /// </summary>
        public Func<StorageNodeStatus, CancellationToken, Task>? OnFindings { get; set; } = null;

        /// <summary>
        /// Settings that every separate storage node gets. Null: each keeps those of its own settings file.
        /// </summary>
        public StorageNodeRuntimeSettings? SettingsForAll { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly TimeSpan _ProbeTimeout = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan _ReconnectDelay = TimeSpan.FromSeconds(2);
        private readonly string _Header = "[StorageCluster] ";
        internal IMetadataDatabaseDriver Db => _Db;

        private readonly IMetadataDatabaseDriver _Db;
        private readonly IStorageClusterMethods _Methods;
        private readonly LoggingModule? _Logging;
        private readonly HttpClient _Http;
        private readonly List<IStorageNodeClient> _Direct;
        private readonly ConcurrentDictionary<string, StorageNodeLink> _Links = new ConcurrentDictionary<string, StorageNodeLink>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _ProbeErrors = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, StorageNodeRuntimeSettings> _NodeSettings = new ConcurrentDictionary<string, StorageNodeRuntimeSettings>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, string> _SettingsErrors = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _Refreshing = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly List<Task> _Loops = new List<Task>();
        private StorageTopology? _Topology = null;
        private int _IsDisposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the cluster.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="controllerId">Identifier of this controller.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <param name="direct">Storage nodes to use in place of the ones that the settings name. For tests.</param>
        public StorageCluster(IMetadataDatabaseDriver db, DistributedStorageSettings settings, string controllerId, LoggingModule? logging = null, IEnumerable<IStorageNodeClient>? direct = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Methods = db.StorageCluster ?? throw new ArgumentException("The database does not keep storage nodes.", nameof(db));
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            ControllerId = controllerId ?? throw new ArgumentNullException(nameof(controllerId));
            _Logging = logging;
            _Direct = direct == null ? new List<IStorageNodeClient>() : direct.ToList();
            _Http = HttpStorageNodeClient.CreateHttpClient(CreateHandler(settings.CaCertificateFile));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Host the in-process storage node if there is one, find the others, and begin to watch them. A storage node that does not
        /// answer is no error.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="InvalidOperationException">The settings do not fit what the database knows.</exception>
        public async Task StartAsync(CancellationToken token = default)
        {
            StorageClusterState state = await _Methods.ReadStateAsync(token).ConfigureAwait(false);
            if (_Direct.Count == 0 && Settings.Seeds.Count == 0) await HostInProcessAsync(state, token).ConfigureAwait(false);
            else _Logging?.Info(_Header + "Storage: separate storage nodes from " + (_Direct.Count + Settings.Seeds.Count) + " seeds");

            if (state.Policies.Count == 0)
            {
                // One storage node can hold one copy. With more, three copies survive the loss of any two.
                int copies = _Direct.Count == 1 && Settings.Seeds.Count == 0 ? 1 : 3;
                await _Methods.CreatePolicyAsync(new ProtectionPolicy
                {
                    Id = Constants.DefaultProtectionPolicyId,
                    Name = "default",
                    Copies = copies,
                    MinWriteShards = copies / 2 + 1,
                    IsDefault = true
                }, token).ConfigureAwait(false);
            }
            await ProbeAsync(token).ConfigureAwait(false);
            _Loops.Add(Task.Run(() => ProbeLoopAsync(_Stop.Token)));
            _Loops.Add(Task.Run(() => ListenLoopAsync(_Stop.Token)));
        }

        /// <summary>
        /// Ask every storage node how it is, record the answers, and load the view again.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ProbeAsync(CancellationToken token = default)
        {
            StorageClusterState state = await _Methods.ReadStateAsync(token).ConfigureAwait(false);
            List<StorageProbeTarget> targets = await FindTargetsAsync(state, token).ConfigureAwait(false);
            StorageProbeResult[] results = await Task.WhenAll(targets.ConvertAll(target => ProbeOneAsync(target, token))).ConfigureAwait(false);

            HashSet<string> answered = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, string> errors = new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, StorageNodeErrorEnum> codes = new Dictionary<string, StorageNodeErrorEnum>(StringComparer.Ordinal);
            foreach (StorageProbeResult result in results)
            {
                if (result.Status == null)
                {
                    if (result.Target.StorageNodeId != null && errors.TryAdd(result.Target.StorageNodeId, result.Error ?? "It does not answer.")) codes[result.Target.StorageNodeId] = result.Code;
                    if (_ProbeErrors.TryAdd(result.Target.Address, result.Error ?? String.Empty)) _Logging?.Warn(_Header + "no storage node at " + result.Target.Address + ": " + result.Error);
                    continue;
                }
                string id = result.Status.StorageNodeId;
                if (!answered.Add(id)) continue;
                if (!CanSpeakWith(result.Status.ProtocolVersion))
                {
                    answered.Remove(id);
                    codes[id] = StorageNodeErrorEnum.ProtocolMismatch;
                    errors[id] = "It speaks protocol " + result.Status.ProtocolVersion + " and this controller " + StorageNodeConstants.ProtocolVersion + ". Upgrade the older one; they may differ by one minor version.";
                    if (!state.StorageNodes.Exists(row => row.Record.Id == id)) _Logging?.Warn(_Header + "storage node " + id + " at " + result.Target.Address + " is not used. " + errors[id]);
                    continue;
                }
                if (_ProbeErrors.TryRemove(result.Target.Address, out _)) _Logging?.Info(_Header + "storage node " + id + " at " + result.Target.Address + " answers");
                bool accepted = await _Methods.ReportAsync(new StorageNodeReport
                {
                    ControllerId = ControllerId,
                    Address = result.Target.Address,
                    HostHeader = result.Target.HostHeader,
                    IsInProcess = result.Target.Direct is InProcessStorageNodeClient,
                    Status = result.Status
                }, token).ConfigureAwait(false);
                if (!accepted)
                {
                    if (_ProbeErrors.TryAdd(id, "retired")) _Logging?.Warn(_Header + "storage node " + id + " at " + result.Target.Address + " was retired and is not used. Empty its volumes and start it again to add it as a new one.");
                    continue;
                }
                Connect(id, result.Target);
                _NodeSettings[id] = result.Status.Settings;
            }
            await SendSettingsAsync(token).ConfigureAwait(false);

            foreach (StorageNodeRow row in state.StorageNodes)
            {
                if (row.AdminState == "Retired" || answered.Contains(row.Record.Id)) continue;
                await _Methods.ReportFailureAsync(row.Record.Id, ControllerId, errors.GetValueOrDefault(row.Record.Id) ?? "It ran inside a controller, and no longer does. Start pepperx-storage on its volumes, and add it to Seeds.", codes.GetValueOrDefault(row.Record.Id, StorageNodeErrorEnum.Unavailable), token).ConfigureAwait(false);
            }

            List<StorageNodeTransition> transitions = await _Methods.AgreeAsync(TimeSpan.FromSeconds(Settings.StorageNodeSuspectAfterSeconds), TimeSpan.FromSeconds(Settings.StorageNodeDownAfterSeconds),
                TimeSpan.FromSeconds(3 * Settings.StorageNodeHealthIntervalSeconds + 10), token).ConfigureAwait(false);
            foreach (StorageNodeTransition transition in transitions)
            {
                string text = _Header + "storage node " + transition.StorageNodeId + " (" + transition.Hostname + ") was " + transition.OldHealth + " and is now " + transition.NewHealth;
                if (transition.NewHealth == "Healthy") _Logging?.Info(text);
                else _Logging?.Warn(text);
            }

            bool isNew = results.Any(result => result.Status != null && !state.StorageNodes.Exists(row => row.Record.Id == result.Status.StorageNodeId));
            if (transitions.Count > 0 || isNew) await _Methods.NotifyAsync(token).ConfigureAwait(false);
            await RefreshAsync(token).ConfigureAwait(false);

            if (OnFindings == null) return;
            foreach (StorageProbeResult result in results)
            {
                if (result.Status != null && result.Status.Findings.Count > 0) await OnFindings(result.Status, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Give <see cref="SettingsForAll"/> to every separate storage node that answered and has other settings.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. A storage node that does not take them is no error, and is asked again with the next look at it.</returns>
        public async Task SendSettingsAsync(CancellationToken token = default)
        {
            StorageNodeRuntimeSettings? wanted = SettingsForAll;
            if (wanted == null) return;
            List<Task> sends = new List<Task>();
            foreach (KeyValuePair<string, StorageNodeLink> link in _Links)
            {
                if (!link.Value.IsInProcess && _NodeSettings.TryGetValue(link.Key, out StorageNodeRuntimeSettings? current) && wanted.Changes(current)) sends.Add(SendSettingsToAsync(link.Key, link.Value.Client, wanted, token));
            }
            await Task.WhenAll(sends).ConfigureAwait(false);
        }

        /// <summary>
        /// Which storage nodes have <see cref="SettingsForAll"/>.
        /// </summary>
        /// <returns>One state for each separate storage node. Empty when there is nothing to give them.</returns>
        public List<StorageNodeSettingsState> ListSettingsStates()
        {
            List<StorageNodeSettingsState> states = new List<StorageNodeSettingsState>();
            StorageNodeRuntimeSettings? wanted = SettingsForAll;
            if (wanted == null) return states;
            foreach (TopologyNode entry in Topology.StorageNodes.Values)
            {
                StorageNodeRecord node = entry.Row.Record;
                if (node.IsInProcess || entry.Row.AdminState == "Retired") continue;
                string? error = _SettingsErrors.GetValueOrDefault(node.Id);
                bool isApplied = _NodeSettings.TryGetValue(node.Id, out StorageNodeRuntimeSettings? current) && !wanted.Changes(current);
                states.Add(new StorageNodeSettingsState
                {
                    StorageNodeId = node.Id,
                    Hostname = node.Hostname,
                    State = entry.Row.Health == "Down" ? ControllerSettingsStateEnum.Offline : isApplied ? ControllerSettingsStateEnum.Applied : error != null ? ControllerSettingsStateEnum.Failed : ControllerSettingsStateEnum.Pending,
                    Error = isApplied || entry.Row.Health == "Down" ? null : error
                });
            }
            return states;
        }

        /// <summary>
        /// Load the view from the database.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RefreshAsync(CancellationToken token = default)
        {
            await _Refreshing.WaitAsync(token).ConfigureAwait(false);
            try
            {
                StorageClusterState state = await _Methods.ReadStateAsync(token).ConfigureAwait(false);
                TimeSpan repairDelay = TimeSpan.FromSeconds(Settings.RepairDelaySeconds);
                foreach (StorageNodeRow row in state.StorageNodes)
                {
                    // Another controller may have met it first.
                    if (row.AdminState != "Retired" && !row.Record.IsInProcess && !_Links.ContainsKey(row.Record.Id) && Settings.Seeds.Count > 0)
                        Connect(row.Record.Id, new StorageProbeTarget(row.Record.Address, row.HostHeader, row.Record.Id, null));
                    if (row.DownSinceUtc.HasValue) row.Record.RepairStartsUtc = row.DownSinceUtc.Value + repairDelay;
                }
                _Topology = new StorageTopology(state, _Links);
            }
            finally
            {
                _Refreshing.Release();
            }
        }

        /// <summary>
        /// Load the view again, here and on every other controller, after a change.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ChangedAsync(CancellationToken token = default)
        {
            await _Methods.NotifyAsync(token).ConfigureAwait(false);
            await RefreshAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _IsDisposed, 1) != 0) return;
            await _Stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(_Loops).ConfigureAwait(false);
            if (InProcessNode != null) await InProcessNode.DisposeAsync().ConfigureAwait(false);
            _Http.Dispose();
            _Stop.Dispose();
            _Refreshing.Dispose();
        }

        #endregion

        #region Private-Methods

        private static SocketsHttpHandler CreateHandler(string? caCertificateFile)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler();
            if (String.IsNullOrEmpty(caCertificateFile)) return handler;
            X509Certificate2Collection roots = new X509Certificate2Collection();
            try
            {
                roots.ImportFromPemFile(caCertificateFile);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is CryptographicException)
            {
                throw new InvalidOperationException("Storage.Distributed.CaCertificateFile '" + caCertificateFile + "' cannot be read: " + e.Message, e);
            }
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
            {
                if (errors == SslPolicyErrors.None) return true;
                if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate == null) return false;
                using (X509Chain own = new X509Chain())
                {
                    own.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    own.ChainPolicy.CustomTrustStore.AddRange(roots);
                    own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    if (chain != null)
                    {
                        foreach (X509ChainElement element in chain.ChainElements) own.ChainPolicy.ExtraStore.Add(element.Certificate);
                    }
                    return own.Build(new X509Certificate2(certificate));
                }
            };
            return handler;
        }

        private static VolumeLabel? ReadLabel(string path)
        {
            try
            {
                return DiskShardVolume.ReadLabel(Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Opening the volume says what is wrong with it.
                return null;
            }
        }

        private static bool CanSpeakWith(string version)
        {
            Version own = Version.Parse(StorageNodeConstants.ProtocolVersion);
            return Version.TryParse(version, out Version? other) && other.Major == own.Major && Math.Abs(other.Minor - own.Minor) <= 1;
        }

        private async Task HostInProcessAsync(StorageClusterState state, CancellationToken token)
        {
            List<StorageNodeRow> known = state.StorageNodes.FindAll(row => row.AdminState != "Retired");
            List<StorageNodeRow> separate = known.FindAll(row => !row.Record.IsInProcess);
            if (separate.Count > 0)
                throw new InvalidOperationException("Storage.Distributed.Seeds is empty, but this database has " + separate.Count + " separate storage nodes. Set Seeds (PEPPERX_STORAGE_SEEDS) to their host names.");

            InProcessStorageNodeSettings settings = Settings.InProcessStorageNode;
            List<VolumeLabel> labels = settings.Volumes.ConvertAll(volume => ReadLabel(volume.Path)).OfType<VolumeLabel>().ToList();
            string? ownId = settings.StorageNodeId ?? labels.FirstOrDefault()?.StorageNodeId;
            foreach (StorageNodeRow row in known)
            {
                if (row.Record.Id == ownId) continue;
                bool hasLabel = labels.Count > 0 || settings.Volumes.Exists(volume => volume.Initialize);
                long extents = hasLabel ? 0 : await _Methods.CountExtentsAsync(StorageDriverTypeEnum.Distributed, token).ConfigureAwait(false);
                if (extents == 0 && row.Record.LastSeenUtc > DateTime.UtcNow.AddSeconds(-Settings.StorageNodeSuspectAfterSeconds))
                    throw new InvalidOperationException("This controller would host its storage node in-process, but in-process storage node '" + row.Record.Id + "' of another controller is also running on this database. "
                        + "More than one controller needs separate storage nodes: start pepperx-storage and set Storage.Distributed.Seeds (PEPPERX_STORAGE_SEEDS) on every controller.");
                // A volume whose disk is not mounted looks like a new one, and starting on it would hide every extent.
                if (extents > 0)
                    throw new InvalidOperationException("The volume at " + settings.Volumes[0].Path + " has no label, but this database has " + extents + " extents on in-process storage node '" + row.Record.Id
                        + "'. Mount its disk, or set Initialize to true for this path to start with an empty volume. If another controller runs with that storage node, both need separate storage nodes: "
                        + "start pepperx-storage and set Storage.Distributed.Seeds (PEPPERX_STORAGE_SEEDS) on every controller.");
            }

            StorageNodeSettings node = new StorageNodeSettings
            {
                StorageNodeId = settings.StorageNodeId,
                Backend = StorageBackendEnum.Disk,
                Volumes = settings.Volumes,
                FailureDomain = settings.FailureDomain,
                Scrub = settings.Scrub,
                SmallWriteJournal = settings.SmallWriteJournal
            };
            InProcessNode = new StorageNodeService(node, _Logging);
            _Direct.Add(new InProcessStorageNodeClient(InProcessNode));
            _Logging?.Info(_Header + "Storage: in-process storage node " + InProcessNode.StorageNodeId + ", " + settings.Volumes.Count + " volume(s)");
        }

        private async Task<List<StorageProbeTarget>> FindTargetsAsync(StorageClusterState state, CancellationToken token)
        {
            List<StorageProbeTarget> targets = _Direct.ConvertAll(client => new StorageProbeTarget(client.Address, null, _Links.FirstOrDefault(link => ReferenceEquals(link.Value.Client, client)).Key, client));
            HashSet<string> addresses = new HashSet<string>(StringComparer.Ordinal);
            foreach (string text in Settings.Seeds)
            {
                StorageSeed seed = StorageSeed.Parse(text);
                foreach (StorageProbeTarget target in await ResolveAsync(seed, token).ConfigureAwait(false))
                {
                    StorageNodeRow? row = state.StorageNodes.Find(candidate => candidate.Record.Address == target.Address && candidate.AdminState != "Retired");
                    if (addresses.Add(target.Address)) targets.Add(new StorageProbeTarget(target.Address, target.HostHeader, row?.Record.Id, null));
                }
            }
            // A name that no longer resolves says nothing about the storage node behind it.
            foreach (StorageNodeRow row in state.StorageNodes)
            {
                if (Settings.Seeds.Count == 0 || row.AdminState == "Retired" || row.Record.IsInProcess) continue;
                if (addresses.Add(row.Record.Address)) targets.Add(new StorageProbeTarget(row.Record.Address, row.HostHeader, row.Record.Id, null));
            }
            return targets;
        }

        private async Task<List<StorageProbeTarget>> ResolveAsync(StorageSeed seed, CancellationToken token)
        {
            List<StorageProbeTarget> targets = new List<StorageProbeTarget>();
            IPAddress[] found;
            bool isName = !IPAddress.TryParse(seed.Host, out IPAddress? literal);
            try
            {
                found = literal != null ? new IPAddress[] { literal } : await Dns.GetHostAddressesAsync(seed.Host, token).ConfigureAwait(false);
                if (_ProbeErrors.TryRemove(seed.ToString(), out _)) _Logging?.Info(_Header + "seed " + seed + " resolves again");
            }
            catch (SocketException ex)
            {
                if (_ProbeErrors.TryAdd(seed.ToString(), ex.Message)) _Logging?.Warn(_Header + "seed " + seed + " does not resolve: " + ex.Message);
                return targets;
            }
            // One name of a machine with both families gives two addresses of the same storage node, and the first one that answers is used.
            foreach (IPAddress address in found.OrderBy(candidate => candidate.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
            {
                string host = address.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + address + "]" : address.ToString();
                targets.Add(new StorageProbeTarget(seed.Scheme + "://" + host + ":" + seed.Port, seed.Scheme == "https" && isName ? seed.Host : null, null, null));
            }
            return targets;
        }

        private async Task<StorageProbeResult> ProbeOneAsync(StorageProbeTarget target, CancellationToken token)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(_ProbeTimeout);
                try
                {
                    IStorageNodeClient client = target.Direct ?? new HttpStorageNodeClient(_Http, target.Address, StorageRequestSigner.AnyStorageNode, Settings.ClusterKey, target.HostHeader);
                    return new StorageProbeResult(target, await client.GetStatusAsync(limit.Token).ConfigureAwait(false), null);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return new StorageProbeResult(target, null, "It did not answer within " + _ProbeTimeout.TotalSeconds + " seconds.");
                }
                catch (Exception ex) when (ex is StorageNodeException || ex is ObjectDisposedException)
                {
                    return new StorageProbeResult(target, null, ex.Message, ex is StorageNodeException error ? error.Error : StorageNodeErrorEnum.Unavailable);
                }
            }
        }

        private async Task SendSettingsToAsync(string id, IStorageNodeClient client, StorageNodeRuntimeSettings settings, CancellationToken token)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(_ProbeTimeout);
                string? error = null;
                try
                {
                    _NodeSettings[id] = await client.UpdateSettingsAsync(settings, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    error = "It did not answer within " + _ProbeTimeout.TotalSeconds + " seconds.";
                }
                catch (StorageNodeException ex)
                {
                    error = ex.Message;
                }
                if (error == null) _SettingsErrors.TryRemove(id, out _);
                else
                {
                    if (!_SettingsErrors.ContainsKey(id)) _Logging?.Warn(_Header + "storage node " + id + " did not take the settings of the cluster: " + error);
                    _SettingsErrors[id] = error;
                }
            }
        }

        private void Connect(string id, StorageProbeTarget target)
        {
            if (_Links.TryGetValue(id, out StorageNodeLink? link) && (target.Direct != null ? ReferenceEquals(link.Client, target.Direct) : link.Client.Address == target.Address)) return;
            IStorageNodeClient client = target.Direct ?? new HttpStorageNodeClient(_Http, target.Address, id, Settings.ClusterKey, target.HostHeader);
            _Links[id] = new StorageNodeLink(client, client is InProcessStorageNodeClient);
        }

        private async Task ProbeLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.Register("storage.probe", "Asks every storage node how it is.", TimeSpan.FromSeconds(Settings.StorageNodeHealthIntervalSeconds));
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Settings.StorageNodeHealthIntervalSeconds), token).ConfigureAwait(false);
                    await ProbeAsync(token).ConfigureAwait(false);
                    live?.Tick();
                    if (live != null) live.ExpectedInterval = TimeSpan.FromSeconds(Settings.StorageNodeHealthIntervalSeconds);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // The last view stays. The database is needed for every request anyway.
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "could not look at the storage nodes: " + ex.Message);
                }
            }
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("storage.listener", "Loads the storage nodes again when another controller changed them.");
            SemaphoreSlim changed = new SemaphoreSlim(0);
            Task listening = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        await _Db.Events.ListenAsync(PostgresqlStorageClusterMethods.Channel, payload => changed.Release(), () => live?.Tick(), token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        live?.Fail(ex.Message);
                        _Logging?.Debug(_Header + "lost the notifications of storage changes, connecting again: " + ex.Message);
                        await Task.Delay(_ReconnectDelay, token).ContinueWith(ignored => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
                    }
                }
            }, CancellationToken.None);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await changed.WaitAsync(token).ConfigureAwait(false);
                    while (changed.Wait(0, CancellationToken.None))
                    {
                        // One load covers all that came so far.
                    }
                    await RefreshAsync(token).ConfigureAwait(false);
                    live?.Tick();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Debug(_Header + "could not load the storage nodes: " + ex.Message);
                }
            }
            await listening.ConfigureAwait(false);
        }

        #endregion
    }
}
