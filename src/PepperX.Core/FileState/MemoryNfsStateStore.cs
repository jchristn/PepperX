namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.Delegations;
    using OpenCIFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;

    /// <summary>
    /// <see cref="IClusterNfsStateStore"/> for Memory mode (archive/FILE_PROTOCOLS_PLAN.md F6): the OpenNFS
    /// <see cref="InMemoryNfsStateStore"/>, plus the instance leases and delegation recall requests that the library store does
    /// not keep. State lasts as long as the process; there is one node, so nothing is shared.
    /// </summary>
    /// <remarks>
    /// Thread safety: safe for concurrent use.
    /// </remarks>
    public sealed class MemoryNfsStateStore : IClusterNfsStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string NodeId { get; }

        /// <inheritdoc />
        public Func<string, FileStateObjectReference?>? FileKeyResolver { get; set; } = null;

        /// <inheritdoc />
        public NfsCachingGrantHolder? Delegations { get; set; } = null;

        /// <summary>
        /// The library store this wraps.
        /// </summary>
        public InMemoryNfsStateStore Inner
        {
            get
            {
                return _Inner;
            }
        }

        #endregion

        #region Private-Members

        private readonly InMemoryNfsStateStore _Inner;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, List<NfsStateLock>> _Held = new Dictionary<string, List<NfsStateLock>>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset?> _Clients = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        private MemoryCifsSharedStateStore? _Smb = null;
        private MemoryFileStateOwnerStore? _Owners = null;
        private readonly TimeProvider _Clock;
        private readonly object _Lock = new object();
        // Locks a grace period holds for their clients, and that period's generation.
        private readonly List<NfsStateLock> _Reclaimable = new List<NfsStateLock>();
        private long _ReclaimGeneration = 0;
        private readonly Dictionary<string, FileStateInstanceLease> _Instances = new Dictionary<string, FileStateInstanceLease>(StringComparer.Ordinal);
        private readonly Dictionary<string, NfsStateDelegation> _Delegations = new Dictionary<string, NfsStateDelegation>(StringComparer.Ordinal);
        // Opens by the object they are of, then by their key: the library's store does not list them, answers a conflict with one holder,
        // and hides the opens behind a delegation of another client.
        private readonly Dictionary<string, Dictionary<string, NfsStateOpen>> _Opens = new Dictionary<string, Dictionary<string, NfsStateOpen>>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _OpenFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        private volatile bool _HasOpens = false;
        // Since when opens and lock ranges are held, and the record of each client with the time it was last renewed.
        private readonly ConditionalWeakTable<NfsStateOpen, StrongBox<DateTimeOffset>> _OpenSince = new ConditionalWeakTable<NfsStateOpen, StrongBox<DateTimeOffset>>();
        private readonly ConditionalWeakTable<NfsStateLock, StrongBox<DateTimeOffset>> _LockSince = new ConditionalWeakTable<NfsStateLock, StrongBox<DateTimeOffset>>();
        private readonly Dictionary<string, KeyValuePair<NfsStateClient, DateTimeOffset>> _ClientSeen = new Dictionary<string, KeyValuePair<NfsStateClient, DateTimeOffset>>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset> _Recalls = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private readonly DelegationsHere _Here = new DelegationsHere();
        // Who sends a pending notification, and until when.
        private readonly Dictionary<string, KeyValuePair<string, DateTimeOffset>> _Claims = new Dictionary<string, KeyValuePair<string, DateTimeOffset>>(StringComparer.Ordinal);
        private static readonly TimeSpan _MonitoredRetention = TimeSpan.FromDays(1);
        private const int _MaxInstanceIdLength = 256;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nodeId">The controller this store writes for.</param>
        /// <param name="clock">Clock for instance leases; null for the system clock.</param>
        /// <exception cref="ArgumentNullException">nodeId is null or empty.</exception>
        public MemoryNfsStateStore(string nodeId, TimeProvider? clock = null)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            _Clock = clock ?? TimeProvider.System;
            _Inner = new InMemoryNfsStateStore();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task RegisterInstanceAsync(string instanceId, TimeSpan leaseDuration, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            if (instanceId.Length > _MaxInstanceIdLength) throw new ArgumentOutOfRangeException(nameof(instanceId), "The instance ID must be at most " + _MaxInstanceIdLength + " characters.");
            if (leaseDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(leaseDuration), "The lease duration must be positive.");
            lock (_Lock)
            {
                _Instances[instanceId] = new FileStateInstanceLease(leaseDuration, _Clock.GetUtcNow().Add(leaseDuration));
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> RenewInstanceAsync(string instanceId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            DateTimeOffset now = _Clock.GetUtcNow();
            lock (_Lock)
            {
                FileStateInstanceLease? lease;
                if (!_Instances.TryGetValue(instanceId, out lease) || lease.ExpiresUtc <= now) return Task.FromResult(false);
                lease.ExpiresUtc = now.Add(lease.Duration);
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<int> RenewNodeAsync(CancellationToken token)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            int renewed = 0;
            lock (_Lock)
            {
                foreach (FileStateInstanceLease lease in _Instances.Values)
                {
                    if (lease.IsRemote || lease.ExpiresUtc <= now) continue;
                    lease.ExpiresUtc = now.Add(lease.Duration);
                    renewed++;
                }
            }
            return Task.FromResult(renewed);
        }

        /// <inheritdoc />
        public Task<bool> HasInstanceStateAsync(string instanceId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            lock (_Lock)
            {
                // Locks of NFSv3 clients have no client record.
                return Task.FromResult(ClientsOf(instanceId).Count > 0 || LocksOf(instanceId).Count > 0);
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// The library store has no per-instance removal, but its clients carry the instance's ID in their key.
        /// </remarks>
        public async Task UnregisterInstanceAsync(string instanceId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            List<string> clients;
            lock (_Lock)
            {
                clients = ClientsOf(instanceId);
            }
            foreach (string client in clients) await RemoveClientAsync(client, token).ConfigureAwait(false);
            List<NfsStateLock> locks;
            lock (_Lock)
            {
                locks = LocksOf(instanceId);
            }
            foreach (NfsStateLock range in locks) await ReleaseAsync(range, token).ConfigureAwait(false);
            foreach (NfsStateMonitoredClient monitored in await _Inner.GetMonitoredClientsAsync(null, token).ConfigureAwait(false))
            {
                if (String.Equals(monitored.InstanceId, instanceId, StringComparison.Ordinal)) await _Inner.RemoveMonitoredClientAsync(monitored, token).ConfigureAwait(false);
            }
            lock (_Lock)
            {
                _Instances.Remove(instanceId);
                PruneDelegations(null, instanceId);
                PruneLocks(null, instanceId);
            }
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<string>> ListLapsedInstancesAsync(DateTimeOffset now, CancellationToken token)
        {
            List<string> result = new List<string>();
            lock (_Lock)
            {
                foreach (KeyValuePair<string, FileStateInstanceLease> entry in _Instances)
                {
                    if (entry.Value.ExpiresUtc <= now) result.Add(entry.Key);
                }
            }
            result.Sort(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyList<string>>(result);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateDelegation>> RequestDelegationRecallAsync(string fileKey, string instanceId, NfsStateIoKind kind, DateTimeOffset now, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(fileKey)) throw new ArgumentException("The file key must contain a non-empty value.", nameof(fileKey));
            if (String.IsNullOrWhiteSpace(instanceId)) throw new ArgumentException("The instance ID must contain a non-empty value.", nameof(instanceId));
            List<NfsStateDelegation> candidates = new List<NfsStateDelegation>();
            string match = FileStateSql.Match(fileKey);
            lock (_Lock)
            {
                foreach (NfsStateDelegation d in _Delegations.Values)
                {
                    if (!String.Equals(FileStateSql.Match(d.FileKey), match, StringComparison.Ordinal)) continue;
                    if (String.Equals(d.InstanceId, instanceId, StringComparison.Ordinal)) continue;
                    if (kind == NfsStateIoKind.Read && d.Kind != NfsDelegationKind.Write) continue;
                    candidates.Add(d);
                }
            }

            // Delegations of expired clients leave this list when the janitor removes the clients (RemoveExpiredClientsAsync).
            lock (_Lock)
            {
                foreach (NfsStateDelegation d in candidates) _Recalls.TryAdd(d.DelegationKey, now);
            }
            return Task.FromResult<IReadOnlyList<NfsStateDelegation>>(candidates);
        }

        /// <inheritdoc />
        public Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, string fileKey, FileShareAccessEnum access, string clientId, DateTimeOffset now, CancellationToken token)
        {
            return Task.FromResult(FindShareHolder(fileKey, access, clientId, now));
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateDelegation>> ListDelegationsAsync(string containerId, string? clientKey, int maxResults, CancellationToken token)
        {
            List<NfsStateDelegation> held = new List<NfsStateDelegation>();
            lock (_Lock)
            {
                foreach (NfsStateDelegation d in _Delegations.Values)
                {
                    if (held.Count >= maxResults) break;
                    if (clientKey != null && !String.Equals(d.ClientKey, clientKey, StringComparison.Ordinal)) continue;
                    if (String.Equals(FileKeyResolver?.Invoke(d.FileKey)?.ContainerId, containerId, StringComparison.Ordinal)) held.Add(d);
                }
            }
            return Task.FromResult<IReadOnlyList<NfsStateDelegation>>(held);
        }

        /// <inheritdoc />
        public async Task<FileStateStatistics> ReadStatisticsAsync(DateTimeOffset now, CancellationToken token)
        {
            FileStateStatistics stats = new FileStateStatistics();
            stats.Clients = _Inner.ClientCount;
            stats.Opens = _Inner.OpenCount;
            stats.Locks = _Inner.LockCount;
            lock (_Lock)
            {
                stats.Instances = _Instances.Count;
                foreach (FileStateInstanceLease lease in _Instances.Values)
                {
                    if (lease.ExpiresUtc <= now) stats.LapsedInstances++;
                }
                stats.CachingGrants = _Delegations.Count;
            }
            NfsGracePeriod? grace = await _Inner.GetGracePeriodAsync(token).ConfigureAwait(false);
            stats.GraceActive = grace != null && grace.IsActive(now);
            if (stats.GraceActive)
            {
                lock (_Lock)
                {
                    if (_ReclaimGeneration == grace!.Generation) stats.Reclaims = _Reclaimable.Count;
                }
            }
            return stats;
        }

        /// <inheritdoc />
        public Task UpsertClientAsync(NfsStateClient client, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            lock (_Lock)
            {
                _Clients[client.ClientKey] = client.ExpiresUtc;
                _ClientSeen[client.ClientKey] = new KeyValuePair<NfsStateClient, DateTimeOffset>(client, _Clock.GetUtcNow());
            }
            return _Inner.UpsertClientAsync(client, cancellationToken);
        }

        /// <inheritdoc />
        public async Task UpsertClientAsync(NfsStateClient client, FileStateGuard guard, CancellationToken token)
        {
            await GuardedAsync(guard, () => UpsertClientAsync(client, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClient>> FindClientsAsync(string identity, CancellationToken cancellationToken)
        {
            return _Inner.FindClientsAsync(identity, cancellationToken);
        }

        /// <inheritdoc />
        public async Task RemoveClientAsync(string clientKey, CancellationToken cancellationToken)
        {
            await _Inner.RemoveClientAsync(clientKey, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                PruneDelegations(clientKey, null);
                PruneOpens(clientKey, null);
                PruneLocks(clientKey, null);
                _Clients.Remove(clientKey);
                _ClientSeen.Remove(clientKey);
            }
        }

        /// <inheritdoc />
        public async Task RemoveClientAsync(string clientKey, FileStateGuard guard, CancellationToken token)
        {
            await GuardedAsync(guard, () => RemoveClientAsync(clientKey, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClient>> RemoveExpiredClientsAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            IReadOnlyList<NfsStateClient> removed = await _Inner.RemoveExpiredClientsAsync(now, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                foreach (NfsStateClient client in removed)
                {
                    PruneDelegations(client.ClientKey, null);
                    PruneOpens(client.ClientKey, null);
                    PruneLocks(client.ClientKey, null);
                    _Clients.Remove(client.ClientKey);
                    _ClientSeen.Remove(client.ClientKey);
                }
            }
            foreach (NfsStateMonitoredClient monitored in await _Inner.GetMonitoredClientsAsync(null, cancellationToken).ConfigureAwait(false))
            {
                bool idle = monitored.RecordedUtc < now.Subtract(_MonitoredRetention);
                lock (_Lock)
                {
                    idle = idle && !LocksOf(monitored.InstanceId).Exists(l => String.Equals(l.Owner.CallerName, monitored.ClientName, StringComparison.Ordinal));
                }
                if (idle) await _Inner.RemoveMonitoredClientAsync(monitored, cancellationToken).ConfigureAwait(false);
            }
            return removed;
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(open);
            await EnterAsync(open, false, cancellationToken).ConfigureAwait(false);
            try
            {
                return await AddOpenAsync(open, scope, now, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, FileStateGuard guard, CancellationToken token)
        {
            NfsStateOpenResult result = NfsStateOpenResult.Allowed;
            ArgumentNullException.ThrowIfNull(open);
            await GuardedAsync(guard, async () => result = await AddOpenAsync(open, scope, now, token).ConfigureAwait(false), token, () => EnterAsync(open, true, token)).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> CheckOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(open);
            await DropOverdueAsync(open.FileKey, now, cancellationToken).ConfigureAwait(false);
            NfsStateOpenResult result = await _Inner.CheckOpenAsync(open, scope, now, cancellationToken).ConfigureAwait(false);
            Request(result, now);
            return result.Succeeded ? await CheckSmbShareAsync(open, cancellationToken).ConfigureAwait(false) : result;
        }

        /// <inheritdoc />
        public Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return ChangeOpenAsync(openKey, shareAccess, shareDeny, cancellationToken);
        }

        /// <inheritdoc />
        public async Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, FileStateGuard guard, CancellationToken token)
        {
            await GuardedAsync(guard, () => ChangeOpenAsync(openKey, shareAccess, shareDeny, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task RemoveOpenAsync(string openKey, CancellationToken cancellationToken)
        {
            return CloseOpenAsync(openKey, cancellationToken);
        }

        /// <inheritdoc />
        public async Task RemoveOpenAsync(string openKey, FileStateGuard guard, CancellationToken token)
        {
            await GuardedAsync(guard, () => CloseOpenAsync(openKey, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            await EnterAsync(lockRequest, cancellationToken).ConfigureAwait(false);
            try
            {
                return await AcquireAsync(lockRequest, scope, now, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <inheritdoc />
        public async Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, string? identity, string? reclaimKey, DateTimeOffset now, FileStateGuard guard, CancellationToken token)
        {
            NfsStateLockResult result = NfsStateLockResult.GrantedResult;
            await GuardedAsync(guard, async () =>
            {
                result = await AcquireAsync(lockRequest, NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false);
                if (result.Granted && reclaimKey != null) await _Inner.UpsertLockOwnerAsync(new NfsStateLockOwner(lockRequest.ClientKey, reclaimKey, lockRequest.FileKey, lockRequest.InstanceId), token).ConfigureAwait(false);
            }, token, () => EnterAsync(lockRequest, token)).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<bool> SetLocksAsync(NfsStateLock owner, string? identity, IReadOnlyList<NfsStateLock> ranges, string? reclaimKey, DateTimeOffset now, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(owner);
            ArgumentNullException.ThrowIfNull(ranges);
            bool kept = true;
            await GuardedAsync(guard, async () =>
            {
                NfsStateLock everything = owner.WithSpan(0UL, UInt64.MaxValue);
                await ReleaseAsync(everything, token).ConfigureAwait(false);
                foreach (NfsStateLock range in ranges)
                {
                    if ((await AcquireAsync(range, NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false)).Granted) continue;
                    kept = false;
                    await ReleaseAsync(everything, token).ConfigureAwait(false);
                    break;
                }
                if ((!kept || ranges.Count == 0) && reclaimKey != null) await _Inner.RemoveLockOwnerAsync(new NfsStateLockOwner(owner.ClientKey, reclaimKey, owner.FileKey, owner.InstanceId), token).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            return kept;
        }

        /// <inheritdoc />
        public async Task<NfsStateLockResult> TestLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            NfsStateLock? smb = await FindSmbLockAsync(lockRequest, cancellationToken).ConfigureAwait(false);
            return smb != null ? NfsStateLockResult.Denied(smb) : await _Inner.TestLockAsync(lockRequest, scope, now, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task ReleaseLockAsync(NfsStateLock lockRequest, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            await _Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ReleaseAsync(lockRequest, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <inheritdoc />
        public Task UpsertLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            return _Inner.UpsertLockOwnerAsync(lockOwner, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            return _Inner.RemoveLockOwnerAsync(lockOwner, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> HasStateForSourcePathAsync(string sourcePath, CancellationToken cancellationToken)
        {
            return _Inner.HasStateForSourcePathAsync(sourcePath, cancellationToken);
        }

        /// <inheritdoc />
        public Task MoveSourcePathStateAsync(string fromSourcePath, string toSourcePath, string instanceId, CancellationToken cancellationToken)
        {
            return _Inner.MoveSourcePathStateAsync(fromSourcePath, toSourcePath, instanceId, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateSourcePathMove>> GetSourcePathMovesAsync(long afterSequence, CancellationToken cancellationToken)
        {
            return _Inner.GetSourcePathMovesAsync(afterSequence, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<bool> TryAddDelegationAsync(NfsStateDelegation delegation, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(delegation);
            FileStateObjectReference? target = FileKeyResolver?.Invoke(delegation.FileKey);
            await _Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (target != null && await ForbidsDelegationAsync(delegation, target, now, cancellationToken).ConfigureAwait(false)) return false;
                if (!await _Inner.TryAddDelegationAsync(delegation, now, cancellationToken).ConfigureAwait(false)) return false;
                lock (_Lock)
                {
                    _Delegations[delegation.DelegationKey] = delegation;
                    _Recalls.Remove(delegation.DelegationKey);
                }
                if (target != null && NfsCachingGrantHolder.IsRecalled(delegation.InstanceId)) _Here.Add(delegation.DelegationKey, target.ObjectId);
                return true;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <inheritdoc />
        public async Task RemoveDelegationAsync(string delegationKey, CancellationToken cancellationToken)
        {
            await _Inner.RemoveDelegationAsync(delegationKey, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                _Delegations.Remove(delegationKey);
                _Recalls.Remove(delegationKey);
                _Here.Remove(delegationKey);
            }
        }

        /// <inheritdoc />
        public bool HasDelegationHere(long objectId)
        {
            return _Here.Holds(objectId);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateDelegation>> RecallDelegationsAsync(string containerId, long objectId, string? sparedInstance, string? sparedClient, CancellationToken token)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            List<NfsStateDelegation> held = new List<NfsStateDelegation>();
            List<string> gone = new List<string>();
            lock (_Lock)
            {
                foreach (string key in _Here.KeysOf(objectId))
                {
                    if (!_Delegations.TryGetValue(key, out NfsStateDelegation? delegation)) continue;
                    if (String.Equals(delegation.InstanceId, sparedInstance, StringComparison.Ordinal) || String.Equals(delegation.ClientKey, sparedClient, StringComparison.Ordinal)) continue;
                    if (IsOver(delegation, now))
                    {
                        gone.Add(key);
                        continue;
                    }
                    held.Add(delegation);
                    _Recalls.TryAdd(key, now);
                }
            }
            foreach (string key in gone) await RemoveDelegationAsync(key, token).ConfigureAwait(false);
            return held;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateDelegation>> GetRecallRequestsAsync(string instanceId, CancellationToken cancellationToken)
        {
            IReadOnlyList<NfsStateDelegation> inner = await _Inner.GetRecallRequestsAsync(instanceId, cancellationToken).ConfigureAwait(false);
            List<NfsStateDelegation> result = new List<NfsStateDelegation>(inner);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (NfsStateDelegation d in inner) seen.Add(d.DelegationKey);
            lock (_Lock)
            {
                foreach (string key in _Recalls.Keys)
                {
                    NfsStateDelegation? d;
                    if (_Delegations.TryGetValue(key, out d) && String.Equals(d.InstanceId, instanceId, StringComparison.Ordinal) && seen.Add(key)) result.Add(d);
                }
            }
            return result;
        }

        /// <inheritdoc />
        public Task<NfsGracePeriod?> GetGracePeriodAsync(CancellationToken cancellationToken)
        {
            return _Inner.GetGracePeriodAsync(cancellationToken);
        }

        /// <inheritdoc />
        public async Task<NfsGracePeriod> BeginGraceAsync(NfsGraceRequest request, CancellationToken cancellationToken)
        {
            // A period that still runs is extended under a new generation, and what it holds for reclaim stays held.
            NfsGracePeriod? running = await _Inner.GetGracePeriodAsync(cancellationToken).ConfigureAwait(false);
            NfsGracePeriod grace = await _Inner.BeginGraceAsync(request, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                if (running == null || !running.IsActive(request.StartsUtc) || running.Generation != _ReclaimGeneration) _Reclaimable.Clear();
                _ReclaimGeneration = grace.Generation;
                foreach (string id in request.InstanceIds)
                {
                    foreach (List<NfsStateLock> held in _Held.Values)
                    {
                        foreach (NfsStateLock range in held)
                        {
                            if (String.Equals(range.InstanceId, id, StringComparison.Ordinal)) _Reclaimable.Add(range);
                        }
                    }
                    foreach (string client in ClientsOf(id))
                    {
                        _Clients.Remove(client);
                        _ClientSeen.Remove(client);
                    }
                    PruneDelegations(null, id);
                    PruneOpens(null, id);
                    PruneLocks(null, id);
                    FileStateInstanceLease? lease;
                    if (_Instances.TryGetValue(id, out lease) && lease.ExpiresUtc <= request.StartsUtc) _Instances.Remove(id);
                }
            }
            await _Inner.CaptureMonitoredClientsAsync(request.InstanceIds, request.StartsUtc, cancellationToken).ConfigureAwait(false);
            return grace;
        }

        /// <inheritdoc />
        public Task<bool> EndGraceAsync(long generation, CancellationToken cancellationToken)
        {
            return _Inner.EndGraceAsync(generation, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> HasReclaimableOpenAsync(string identity, string ownerKey, string fileKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return _Inner.HasReclaimableOpenAsync(identity, ownerKey, fileKey, shareAccess, shareDeny, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> HasReclaimableLockAsync(string identity, string ownerKey, string fileKey, CancellationToken cancellationToken)
        {
            return _Inner.HasReclaimableLockAsync(identity, ownerKey, fileKey, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> HasReclaimableConflictAsync(string fileKey, string? requesterIdentity, NfsStateIoKind kind, ulong offset, ulong length, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.HasReclaimableConflictAsync(fileKey, requesterIdentity, kind, offset, length, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task<int> CompleteReclaimAsync(string identity, CancellationToken cancellationToken)
        {
            return _Inner.CompleteReclaimAsync(identity, cancellationToken);
        }

        /// <inheritdoc />
        public Task UpsertMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            return _Inner.UpsertMonitoredClientAsync(client, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateMonitoredClient>> GetMonitoredClientsAsync(string? clientName, CancellationToken cancellationToken)
        {
            return _Inner.GetMonitoredClientsAsync(clientName, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            return _Inner.RemoveMonitoredClientAsync(client, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClientNotification>> CaptureMonitoredClientsAsync(IReadOnlyList<string> instanceIds, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.CaptureMonitoredClientsAsync(instanceIds, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<NfsStateClientNotification>> GetClientNotificationsAsync(CancellationToken cancellationToken)
        {
            return _Inner.GetClientNotificationsAsync(cancellationToken);
        }

        /// <inheritdoc />
        public Task CompleteClientNotificationAsync(NfsStateClientNotification notification, CancellationToken cancellationToken)
        {
            return _Inner.CompleteClientNotificationAsync(notification, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClientNotification>> ClaimClientNotificationsAsync(string claimant, bool sending, bool remote, TimeSpan duration, DateTimeOffset now, CancellationToken token)
        {
            if (String.IsNullOrEmpty(claimant)) throw new ArgumentNullException(nameof(claimant));
            if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration), "The duration must be positive.");
            IReadOnlyList<NfsStateClientNotification> pending = await _Inner.GetClientNotificationsAsync(token).ConfigureAwait(false);
            List<NfsStateClientNotification> claimed = new List<NfsStateClientNotification>();
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            lock (_Lock)
            {
                foreach (NfsStateClientNotification notification in pending)
                {
                    NfsStateMonitoredClient client = notification.Client;
                    // The state number is in the key: a newer notification for the same client is claimed anew.
                    string key = String.Join("\n", client.InstanceId, client.ClientName, client.ClientAddress, client.ServerAddress, notification.State);
                    known.Add(key);
                    if (client.InstanceId.StartsWith(FileSystemApiService.RemoteInstancePrefix, StringComparison.Ordinal) != remote) continue;
                    if (_Claims.TryGetValue(key, out KeyValuePair<string, DateTimeOffset> claim))
                    {
                        bool own = String.Equals(claim.Key, claimant, StringComparison.Ordinal);
                        if (!own && claim.Value > now) continue;
                        if (own && sending)
                        {
                            _Claims[key] = new KeyValuePair<string, DateTimeOffset>(claimant, now.Add(duration));
                            continue;
                        }
                    }
                    _Claims[key] = new KeyValuePair<string, DateTimeOffset>(claimant, now.Add(duration));
                    claimed.Add(notification);
                }
                foreach (string key in new List<string>(_Claims.Keys))
                {
                    if (!known.Contains(key)) _Claims.Remove(key);
                }
            }
            return claimed;
        }

        /// <inheritdoc />
        public Task<List<FileHoldRecord>> ListHoldsAsync(FileHoldFilter filter, DateTimeOffset now, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(filter);
            List<FileHoldRecord> holds = new List<FileHoldRecord>();
            lock (_Lock)
            {
                foreach (Dictionary<string, NfsStateOpen> file in _Opens.Values)
                {
                    foreach (NfsStateOpen open in file.Values)
                    {
                        FileStateObjectReference? target = FileKeyResolver?.Invoke(open.FileKey);
                        if (!filter.Takes(open.ClientKey, target?.ContainerId)) continue;
                        FileHoldRecord hold = Describe(FileHoldRecord.Of(open, target), now);
                        if (_OpenSince.TryGetValue(open, out StrongBox<DateTimeOffset>? since)) hold.SinceUtc = since.Value;
                        holds.Add(hold);
                    }
                }

                Dictionary<string, FileHoldRecord> owners = new Dictionary<string, FileHoldRecord>(StringComparer.Ordinal);
                foreach (List<NfsStateLock> file in _Held.Values)
                {
                    foreach (NfsStateLock range in file)
                    {
                        FileStateObjectReference? target = FileKeyResolver?.Invoke(range.FileKey);
                        if (!filter.Takes(range.ClientKey, target?.ContainerId)) continue;
                        FileHoldRecord hold = FileHoldRecord.Of(range, target);
                        DateTimeOffset since = _LockSince.TryGetValue(range, out StrongBox<DateTimeOffset>? changed) ? changed.Value : now;
                        if (!owners.TryGetValue(hold.Id, out FileHoldRecord? known))
                        {
                            owners[hold.Id] = known = Describe(hold, now);
                            known.SinceUtc = since;
                            holds.Add(known);
                        }
                        if (since > known.SinceUtc) known.SinceUtc = since;
                        known.Ranges.Add(new FileStateRange { Offset = range.Range.Offset, Length = range.Range.Length, Exclusive = range.Exclusive });
                    }
                }
            }
            return Task.FromResult(holds);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether an NFS server, or the filesystem API, has state here.
        /// </summary>
        internal bool IsServing
        {
            get
            {
                lock (_Lock) return _Instances.Count > 0;
            }
        }

        /// <summary>
        /// Whether a client has any file delegated.
        /// </summary>
        internal bool HasDelegations
        {
            get
            {
                lock (_Lock) return _Delegations.Count > 0;
            }
        }

        /// <summary>
        /// The files of a container that clients have delegations of.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <returns>Object IDs.</returns>
        internal List<long> DelegatedObjects(string containerId)
        {
            List<long> ids = new List<long>();
            lock (_Lock)
            {
                foreach (NfsStateDelegation held in _Delegations.Values)
                {
                    FileStateObjectReference? target = FileKeyResolver?.Invoke(held.FileKey);
                    if (target != null && String.Equals(target.ContainerId, containerId, StringComparison.Ordinal)) ids.Add(target.ObjectId);
                }
            }
            return ids;
        }

        /// <summary>
        /// Whether a client has an object open.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when one has.</returns>
        internal bool IsOpen(string containerId, long objectId)
        {
            if (!_HasOpens) return false;
            lock (_Lock)
            {
                return _Opens.ContainsKey(FileStateSql.SmbMatch(new FileStateObjectReference(containerId, objectId)));
            }
        }

        /// <summary>
        /// Whether a client holds a lock on an object, NFSv3 clients included, which open nothing.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when one does.</returns>
        internal bool IsLocked(string containerId, long objectId)
        {
            lock (_Lock)
            {
                return _Held.Count > 0 && _Held.ContainsKey(FileStateSql.SmbMatch(new FileStateObjectReference(containerId, objectId)));
            }
        }

        /// <summary>
        /// The gate state of both protocols changes under, so a check across them and the change after it are one step.
        /// </summary>
        internal SemaphoreSlim Gate
        {
            get
            {
                return _Gate;
            }
        }

        /// <summary>
        /// Name the SMB state of the same files and the instances of servers outside the cluster.
        /// </summary>
        /// <param name="smb">SMB state.</param>
        /// <param name="owners">Instances.</param>
        internal void Join(MemoryCifsSharedStateStore smb, MemoryFileStateOwnerStore owners)
        {
            _Smb = smb;
            _Owners = owners;
        }

        /// <summary>
        /// Set the lease of an instance of a server outside the cluster.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="lease">Length of the lease.</param>
        internal void LeaseRemote(string instanceId, TimeSpan lease)
        {
            lock (_Lock)
            {
                _Instances[instanceId] = new FileStateInstanceLease(lease, _Clock.GetUtcNow().Add(lease)) { IsRemote = true };
            }
        }

        /// <summary>
        /// Generation of the active grace period, or 0.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Generation.</returns>
        internal async Task<long> GraceGenerationAsync(CancellationToken token)
        {
            NfsGracePeriod? grace = await _Inner.GetGracePeriodAsync(token).ConfigureAwait(false);
            return grace != null && grace.IsActive(_Clock.GetUtcNow()) ? grace.Generation : 0L;
        }

        /// <summary>
        /// The locks live clients hold on an object, as SMB sees them.
        /// </summary>
        /// <param name="target">The object.</param>
        /// <returns>Locks.</returns>
        internal List<OpenCifsSharedByteRangeLock> LocksForSmb(FileStateObjectReference target)
        {
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            DateTimeOffset now = _Clock.GetUtcNow();
            NfsGracePeriod? grace = _Inner.GetGracePeriodAsync(CancellationToken.None).GetAwaiter().GetResult();
            lock (_Lock)
            {
                if (_Reclaimable.Count > 0 && grace != null && grace.IsActive(now) && grace.Generation == _ReclaimGeneration)
                {
                    // Bytes a restarted server's clients may take back stay theirs until the grace period ends.
                    string match = FileStateSql.SmbMatch(target);
                    foreach (NfsStateLock range in _Reclaimable)
                    {
                        FileStateObjectReference? named = FileKeyResolver?.Invoke(range.FileKey);
                        if (named != null && String.Equals(FileStateSql.SmbMatch(named), match, StringComparison.Ordinal))
                            locks.Add(FileStateAcrossProtocols.Foreign("reclaim/" + range.ClientKey + "/" + range.OwnerKey, range.FirstByte, range.LastByte, range.Exclusive));
                    }
                }
                List<NfsStateLock>? held;
                if (!_Held.TryGetValue(FileStateSql.SmbMatch(target), out held)) return locks;
                foreach (NfsStateLock range in held)
                {
                    DateTimeOffset? expires;
                    if (_Clients.TryGetValue(range.ClientKey, out expires) && expires.HasValue && expires.Value <= now) continue;
                    locks.Add(FileStateAcrossProtocols.Foreign(range.ClientKey + "/" + range.OwnerKey, range.FirstByte, range.LastByte, range.Exclusive));
                }
            }
            return locks;
        }

        /// <summary>
        /// Whether an NFS open does not allow an SMB open of the file, or uses it in a way the SMB open does not share.
        /// </summary>
        /// <param name="fileKey">NFS key of the file.</param>
        /// <param name="access">What the open does: 1 read, 2 write.</param>
        /// <param name="deny">What it does not let others do.</param>
        /// <returns>True when one does.</returns>
        internal bool RefusesSmbOpen(string fileKey, uint access, uint deny)
        {
            uint uses = access & 3U;
            uint denied = deny & 3U;
            DateTimeOffset now = _Clock.GetUtcNow();
            lock (_Lock)
            {
                if (!_Opens.TryGetValue(OpenMatch(fileKey), out Dictionary<string, NfsStateOpen>? file)) return false;
                foreach (NfsStateOpen open in file.Values)
                {
                    if (((open.ShareDeny & uses) != 0U || (open.ShareAccess & denied) != 0U) && Counts(open, now)) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Whether any file is open.
        /// </summary>
        internal bool HasOpens
        {
            get
            {
                return _HasOpens;
            }
        }

        /// <summary>
        /// An open of a file by another client that does not share an access.
        /// </summary>
        /// <param name="fileKey">The file's NFS state key.</param>
        /// <param name="access">What is wanted.</param>
        /// <param name="clientId">The client that asks, whose own opens do not count; empty for none.</param>
        /// <param name="now">The time.</param>
        /// <returns>The open that refuses, or null.</returns>
        internal FileShareHolder? FindShareHolder(string fileKey, FileShareAccessEnum access, string clientId, DateTimeOffset now)
        {
            // NFS share reservations cover reading and writing (RFC 8881 9.7).
            if (access == FileShareAccessEnum.Delete || !_HasOpens) return null;
            lock (_Lock)
            {
                if (!_Opens.TryGetValue(OpenMatch(fileKey), out Dictionary<string, NfsStateOpen>? file)) return null;
                foreach (NfsStateOpen open in file.Values)
                {
                    if ((open.ShareDeny & (uint)access) == 0U || String.Equals(open.ClientKey, clientId, StringComparison.Ordinal)) continue;
                    if (Counts(open, now)) return new FileShareHolder(FileStateSql.Nfs, open.ClientKey);
                }
                return null;
            }
        }

        #endregion

        #region Private-Methods

        // The caller holds the lock.
        private FileHoldRecord Describe(FileHoldRecord hold, DateTimeOffset now)
        {
            hold.NodeId = NodeId;
            hold.InstanceLive = _Instances.TryGetValue(hold.InstanceId, out FileStateInstanceLease? lease) && lease.ExpiresUtc > now;
            if (_ClientSeen.TryGetValue(hold.ClientKey, out KeyValuePair<NfsStateClient, DateTimeOffset> seen))
            {
                hold.ClientProtocol = seen.Key.Protocol;
                hold.Identity = seen.Key.Identity;
                hold.LastSeenUtc = seen.Value;
                hold.ExpiresUtc = seen.Key.ExpiresUtc;
            }
            return hold;
        }

        // Client keys are instance|client. The caller holds the lock.
        private List<string> ClientsOf(string instanceId)
        {
            List<string> clients = new List<string>();
            foreach (string key in _Clients.Keys)
            {
                if (key.StartsWith(instanceId + "|", StringComparison.Ordinal)) clients.Add(key);
            }
            return clients;
        }

        // The caller holds the lock.
        private List<NfsStateLock> LocksOf(string instanceId)
        {
            List<NfsStateLock> locks = new List<NfsStateLock>();
            foreach (List<NfsStateLock> held in _Held.Values)
            {
                foreach (NfsStateLock range in held)
                {
                    if (String.Equals(range.InstanceId, instanceId, StringComparison.Ordinal)) locks.Add(range);
                }
            }
            return locks;
        }

        private async Task GuardedAsync(FileStateGuard guard, Func<Task> change, CancellationToken token, Func<Task>? enter = null)
        {
            ArgumentNullException.ThrowIfNull(guard);
            if (_Owners == null) throw new FileStateRefusedException(FileStateRefusalEnum.Fenced);
            // Whatever makes the change wait is over before it takes its place in the order.
            await (enter == null ? _Gate.WaitAsync(token) : enter()).ConfigureAwait(false);
            try
            {
                _Owners.Enter(FileStateSql.Nfs, guard, await GraceGenerationAsync(token).ConfigureAwait(false));
                await change().ConfigureAwait(false);
            }
            finally
            {
                _Gate.Release();
            }
        }

        private async Task<NfsStateOpenResult> AddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(open);
            NfsStateOpenResult shared = await CheckSmbShareAsync(open, token).ConfigureAwait(false);
            if (!shared.Succeeded) return shared;
            // A new open is noted first, so an object is never open and unnoted.
            bool known;
            lock (_Lock) known = _OpenFiles.ContainsKey(open.OpenKey);
            if (!known) NoteOpen(open);
            await DropOverdueAsync(open.FileKey, now, token).ConfigureAwait(false);
            NfsStateOpenResult result = await _Inner.TryAddOpenAsync(open, scope, now, token).ConfigureAwait(false);
            Request(result, now);
            lock (_Lock)
            {
                if (known && result.Succeeded) NoteOpen(open);
                else if (!known && !result.Succeeded) ForgetOpen(open.OpenKey);
            }
            return result;
        }

        private async Task ChangeOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken token)
        {
            await _Inner.UpdateOpenAsync(openKey, shareAccess, shareDeny, token).ConfigureAwait(false);
            lock (_Lock)
            {
                if (!_OpenFiles.TryGetValue(openKey, out string? match)) return;
                NfsStateOpen was = _Opens[match][openKey];
                NfsStateOpen now = new NfsStateOpen(openKey, was.FileKey, was.ClientKey, was.OwnerKey, was.InstanceId, shareAccess, shareDeny);
                if (_OpenSince.TryGetValue(was, out StrongBox<DateTimeOffset>? since)) _OpenSince.TryAdd(now, since);
                _Opens[match][openKey] = now;
            }
        }

        private async Task CloseOpenAsync(string openKey, CancellationToken token)
        {
            await _Inner.RemoveOpenAsync(openKey, token).ConfigureAwait(false);
            lock (_Lock)
            {
                ForgetOpen(openKey);
            }
        }

        // Two spellings of a file's key are one object's opens.
        private string OpenMatch(string fileKey)
        {
            FileStateObjectReference? target = FileKeyResolver?.Invoke(fileKey);
            return target == null ? FileStateSql.Match(fileKey) : FileStateSql.SmbMatch(target);
        }

        private void NoteOpen(NfsStateOpen open)
        {
            string match = OpenMatch(open.FileKey);
            lock (_Lock)
            {
                ForgetOpen(open.OpenKey);
                if (!_Opens.TryGetValue(match, out Dictionary<string, NfsStateOpen>? file)) _Opens[match] = file = new Dictionary<string, NfsStateOpen>(StringComparer.Ordinal);
                StrongBox<DateTimeOffset> since = file.TryGetValue(open.OpenKey, out NfsStateOpen? was) && _OpenSince.TryGetValue(was, out StrongBox<DateTimeOffset>? before)
                    ? before : new StrongBox<DateTimeOffset>(_Clock.GetUtcNow());
                file[open.OpenKey] = open;
                _OpenSince.TryAdd(open, since);
                _OpenFiles[open.OpenKey] = match;
                _HasOpens = true;
            }
        }

        // The caller holds the lock.
        private void ForgetOpen(string openKey)
        {
            if (!_OpenFiles.Remove(openKey, out string? match)) return;
            Dictionary<string, NfsStateOpen> file = _Opens[match];
            file.Remove(openKey);
            if (file.Count == 0) _Opens.Remove(match);
            _HasOpens = _Opens.Count > 0;
        }

        // The caller holds the lock.
        private void PruneOpens(string? clientKey, string? instanceId)
        {
            List<string> gone = new List<string>();
            foreach (Dictionary<string, NfsStateOpen> file in _Opens.Values)
            {
                foreach (NfsStateOpen open in file.Values)
                {
                    if ((clientKey != null && String.Equals(open.ClientKey, clientKey, StringComparison.Ordinal))
                        || (instanceId != null && String.Equals(open.InstanceId, instanceId, StringComparison.Ordinal))) gone.Add(open.OpenKey);
                }
            }
            foreach (string openKey in gone) ForgetOpen(openKey);
        }

        // A client's opens count until it is dead. While its server is down it could not renew, so it is not dead yet, as in
        // PostgresqlNfsStateStore.ReadDeadClientsAsync. The caller holds the lock.
        private bool Counts(NfsStateOpen open, DateTimeOffset now)
        {
            if (!_Clients.TryGetValue(open.ClientKey, out DateTimeOffset? expires) || !expires.HasValue || expires.Value > now) return true;
            return _Instances.TryGetValue(open.InstanceId, out FileStateInstanceLease? lease) && lease.ExpiresUtc <= now && expires.Value > lease.ExpiresUtc;
        }

        private async Task<NfsStateOpenResult> CheckSmbShareAsync(NfsStateOpen open, CancellationToken token)
        {
            FileStateObjectReference? target = _Smb == null ? null : FileKeyResolver?.Invoke(open.FileKey);
            FileShareHolder? holder = target == null ? null : await _Smb!.FindConflictingOpenAsync(target, open.ShareAccess, open.ShareDeny, token).ConfigureAwait(false);
            return holder == null ? NfsStateOpenResult.Allowed : NfsStateOpenResult.ShareConflict(PostgresqlNfsStateStore.SmbOpen(open.FileKey, holder));
        }

        private async Task<NfsStateLock?> FindSmbLockAsync(NfsStateLock wanted, CancellationToken token)
        {
            FileStateObjectReference? target = _Smb == null ? null : FileKeyResolver?.Invoke(wanted.FileKey);
            return target == null ? null : await _Smb!.FindConflictingLockAsync(target, wanted, token).ConfigureAwait(false);
        }

        private async Task<NfsStateLockResult> AcquireAsync(NfsStateLock wanted, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(wanted);
            NfsStateLock? smb = await FindSmbLockAsync(wanted, token).ConfigureAwait(false);
            if (smb != null) return NfsStateLockResult.Denied(smb);
            NfsStateLockResult result = await _Inner.TryAcquireLockAsync(wanted, scope, now, token).ConfigureAwait(false);
            if (result.Granted) Note(wanted, true);
            return result;
        }

        private async Task ReleaseAsync(NfsStateLock released, CancellationToken token)
        {
            await _Inner.ReleaseLockAsync(released, token).ConfigureAwait(false);
            Note(released, false);
            FileStateObjectReference? target = _Smb == null ? null : FileKeyResolver?.Invoke(released.FileKey);
            if (target != null) await _Smb!.WakeAsync(target, token).ConfigureAwait(false);
        }

        // Keep the ranges by object, for SMB; the library's store does not list them.
        private void Note(NfsStateLock range, bool held)
        {
            FileStateObjectReference? target = FileKeyResolver?.Invoke(range.FileKey);
            if (target == null) return;
            string match = FileStateSql.SmbMatch(target);
            lock (_Lock)
            {
                List<NfsStateLock>? all;
                if (!_Held.TryGetValue(match, out all)) all = new List<NfsStateLock>();
                List<NfsStateLock> own = all.FindAll(l => l.IsSameOwner(range));
                all.RemoveAll(l => l.IsSameOwner(range));
                List<NfsStateLock> kept = held ? NfsLockRanges.With(own, range) : NfsLockRanges.Without(own, range);
                StrongBox<DateTimeOffset> now = new StrongBox<DateTimeOffset>(_Clock.GetUtcNow());
                foreach (NfsStateLock part in kept) _LockSince.AddOrUpdate(part, now);
                all.AddRange(kept);
                if (all.Count > 0) _Held[match] = all;
                else _Held.Remove(match);
            }
        }

        // The caller holds the lock.
        private void PruneLocks(string? clientKey, string? instanceId)
        {
            List<string> empty = new List<string>();
            foreach (KeyValuePair<string, List<NfsStateLock>> entry in _Held)
            {
                entry.Value.RemoveAll(l => (clientKey != null && String.Equals(l.ClientKey, clientKey, StringComparison.Ordinal))
                    || (instanceId != null && String.Equals(l.InstanceId, instanceId, StringComparison.Ordinal)));
                if (entry.Value.Count == 0) empty.Add(entry.Key);
            }
            foreach (string match in empty) _Held.Remove(match);
        }

        // Take the gate for an open of the filesystem API or of a server outside the cluster, which waits for the delegations in its way.
        // A client of an NFS server of the cluster is told to try again (NFS4ERR_DELAY).
        private Task EnterAsync(NfsStateOpen open, bool isGuarded, CancellationToken token)
        {
            bool waits = isGuarded || !NfsCachingGrantHolder.IsRecalled(open.InstanceId);
            return EnterAsync(open.FileKey, open.ClientKey, d => waits && d.ConflictsWithOpen(open.ShareAccess, open.ShareDeny), token);
        }

        // Take the gate for a lock. An NFS client with a delegation gives out read locks itself, so it has to return it before another
        // has an exclusive one.
        private Task EnterAsync(NfsStateLock wanted, CancellationToken token)
        {
            return EnterAsync(wanted.FileKey, wanted.ClientKey, _ => wanted.Exclusive, token);
        }

        private async Task EnterAsync(string fileKey, string clientKey, Func<NfsStateDelegation, bool> conflicts, CancellationToken token)
        {
            FileStateObjectReference? target = Delegations == null ? null : FileKeyResolver?.Invoke(fileKey);
            while (true)
            {
                await _Gate.WaitAsync(token).ConfigureAwait(false);
                if (target == null || !_Here.Holds(target.ObjectId)) return;
                bool blocked = false;
                lock (_Lock)
                {
                    foreach (string key in _Here.KeysOf(target.ObjectId))
                    {
                        if (_Delegations.TryGetValue(key, out NfsStateDelegation? held) && !String.Equals(held.ClientKey, clientKey, StringComparison.Ordinal) && conflicts(held)) blocked = true;
                    }
                }
                if (!blocked) return;
                _Gate.Release();
                await Delegations!.RecallForStateAsync(target, clientKey, token).ConfigureAwait(false);
            }
        }

        // The caller holds the lock.
        private bool IsOver(NfsStateDelegation delegation, DateTimeOffset now)
        {
            if (Delegations != null && _Recalls.TryGetValue(delegation.DelegationKey, out DateTimeOffset asked) && asked.Add(Delegations.RevokeAfter) <= now) return true;
            if (_Instances.TryGetValue(delegation.InstanceId, out FileStateInstanceLease? lease) && lease.ExpiresUtc <= now) return true;
            return _Clients.TryGetValue(delegation.ClientKey, out DateTimeOffset? expires) && expires.HasValue && expires.Value <= now;
        }

        // Delegations that no longer count are not in the way of an open.
        private async Task DropOverdueAsync(string fileKey, DateTimeOffset now, CancellationToken token)
        {
            FileStateObjectReference? target = Delegations == null ? null : FileKeyResolver?.Invoke(fileKey);
            if (target == null || !_Here.Holds(target.ObjectId)) return;
            List<string> gone = new List<string>();
            lock (_Lock)
            {
                foreach (string key in _Here.KeysOf(target.ObjectId))
                {
                    if (_Recalls.ContainsKey(key) && _Delegations.TryGetValue(key, out NfsStateDelegation? held) && IsOver(held, now)) gone.Add(key);
                }
            }
            foreach (string key in gone) await RemoveDelegationAsync(key, token).ConfigureAwait(false);
        }

        // An open was refused because of a delegation: have it taken back.
        private void Request(NfsStateOpenResult result, DateTimeOffset now)
        {
            NfsStateDelegation? delegation = result.ConflictingDelegation;
            if (delegation == null) return;
            lock (_Lock)
            {
                if (_Delegations.ContainsKey(delegation.DelegationKey)) _Recalls.TryAdd(delegation.DelegationKey, now);
            }
            Delegations?.Requested(delegation.InstanceId);
        }

        // What PostgresqlNfsStateStore.TryAddDelegationAsync checks. The caller holds the gate.
        private async Task<bool> ForbidsDelegationAsync(NfsStateDelegation delegation, FileStateObjectReference target, DateTimeOffset now, CancellationToken token)
        {
            bool write = delegation.Kind == NfsDelegationKind.Write;
            if (await GraceGenerationAsync(token).ConfigureAwait(false) != 0L) return true;
            lock (_Lock)
            {
                string match = FileStateSql.SmbMatch(target);
                if (_Opens.TryGetValue(match, out Dictionary<string, NfsStateOpen>? file))
                {
                    foreach (NfsStateOpen open in file.Values)
                    {
                        if (!String.Equals(open.ClientKey, delegation.ClientKey, StringComparison.Ordinal) && (write || (open.ShareAccess & 2U) != 0U || (open.ShareDeny & 1U) != 0U) && Counts(open, now)) return true;
                    }
                }
                if (_Held.TryGetValue(match, out List<NfsStateLock>? locks))
                {
                    foreach (NfsStateLock range in locks)
                    {
                        if (String.Equals(range.ClientKey, delegation.ClientKey, StringComparison.Ordinal) || (!write && !range.Exclusive)) continue;
                        if (!_Clients.TryGetValue(range.ClientKey, out DateTimeOffset? expires) || !expires.HasValue || expires.Value > now) return true;
                    }
                }
                foreach (string key in _Here.KeysOf(target.ObjectId))
                {
                    if (!_Delegations.TryGetValue(key, out NfsStateDelegation? held)) continue;
                    if (_Recalls.ContainsKey(key)) return true;
                    if (!String.Equals(held.ClientKey, delegation.ClientKey, StringComparison.Ordinal) && (write || held.Kind == NfsDelegationKind.Write) && !IsOver(held, now)) return true;
                }
            }
            return _Smb != null && await _Smb.ForbidsDelegationAsync(target, write, token).ConfigureAwait(false);
        }

        private void PruneDelegations(string? clientKey, string? instanceId)
        {
            List<string> remove = new List<string>();
            foreach (NfsStateDelegation d in _Delegations.Values)
            {
                if ((clientKey != null && String.Equals(d.ClientKey, clientKey, StringComparison.Ordinal))
                    || (instanceId != null && String.Equals(d.InstanceId, instanceId, StringComparison.Ordinal)))
                {
                    remove.Add(d.DelegationKey);
                }
            }
            foreach (string key in remove)
            {
                _Delegations.Remove(key);
                _Recalls.Remove(key);
                _Here.Remove(key);
            }
        }

        #endregion
    }
}
