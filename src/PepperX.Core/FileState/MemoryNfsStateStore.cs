namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.Delegations;
    using OpenCIFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;

    /// <summary>
    /// <see cref="IClusterNfsStateStore"/> for Memory mode (FILE_PROTOCOLS_PLAN.md F6): the OpenNFS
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
        // Every open by its key, and how many each object has; the library's store does not list them.
        private readonly Dictionary<string, MemoryNfsOpen> _Opens = new Dictionary<string, MemoryNfsOpen>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _OpenCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset?> _Clients = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        private MemoryCifsSharedStateStore? _Smb = null;
        private MemoryFileStateOwnerStore? _Owners = null;
        private readonly TimeProvider _Clock;
        private const string _NoClient = "pepperx-none";
        private readonly object _Lock = new object();
        // Locks a grace period holds for their clients, and that period's generation.
        private readonly List<NfsStateLock> _Reclaimable = new List<NfsStateLock>();
        private long _ReclaimGeneration = 0;
        private readonly Dictionary<string, FileStateInstanceLease> _Instances = new Dictionary<string, FileStateInstanceLease>(StringComparer.Ordinal);
        private readonly Dictionary<string, NfsStateDelegation> _Delegations = new Dictionary<string, NfsStateDelegation>(StringComparer.Ordinal);
        private readonly HashSet<string> _Recalls = new HashSet<string>(StringComparer.Ordinal);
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
                foreach (NfsStateDelegation d in candidates) _Recalls.Add(d.DelegationKey);
            }
            return Task.FromResult<IReadOnlyList<NfsStateDelegation>>(candidates);
        }

        /// <inheritdoc />
        public async Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, string fileKey, FileShareAccessEnum access, string clientId, DateTimeOffset now, CancellationToken token)
        {
            // NFS share reservations cover reading and writing (RFC 8881 9.7).
            if (access == FileShareAccessEnum.Delete) return null;
            string asking = clientId.Length > 0 ? clientId : _NoClient;
            NfsStateOpen probe = new NfsStateOpen(Guid.NewGuid().ToString("N"), fileKey, asking, _NoClient, _NoClient, (uint)access, 0U);
            NfsStateOpenResult result = await _Inner.CheckOpenAsync(probe, NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false);
            if (result.ConflictingDelegation != null)
            {
                // The delegation answers first; an open of the same client may be behind it.
                probe = new NfsStateOpen(probe.OpenKey, fileKey, result.ConflictingDelegation.ClientKey, _NoClient, _NoClient, (uint)access, 0U);
                result = await _Inner.CheckOpenAsync(probe, NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false);
            }
            NfsStateOpen? open = result.ConflictingOpen;
            if (open == null || String.Equals(open.ClientKey, clientId, StringComparison.Ordinal)) return null;
            return new FileShareHolder(FileStateSql.Nfs, open.ClientKey);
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
                PruneLocks(clientKey, null);
                _Clients.Remove(clientKey);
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
                    PruneLocks(client.ClientKey, null);
                    _Clients.Remove(client.ClientKey);
                }
            }
            return removed;
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            await _Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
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
            await GuardedAsync(guard, async () => result = await AddOpenAsync(open, scope, now, token).ConfigureAwait(false), token).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> CheckOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(open);
            NfsStateOpenResult result = await _Inner.CheckOpenAsync(open, scope, now, cancellationToken).ConfigureAwait(false);
            return result.Succeeded ? await CheckSmbShareAsync(open, cancellationToken).ConfigureAwait(false) : result;
        }

        /// <inheritdoc />
        public Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return _Inner.UpdateOpenAsync(openKey, shareAccess, shareDeny, cancellationToken);
        }

        /// <inheritdoc />
        public async Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, FileStateGuard guard, CancellationToken token)
        {
            await GuardedAsync(guard, () => _Inner.UpdateOpenAsync(openKey, shareAccess, shareDeny, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task RemoveOpenAsync(string openKey, CancellationToken cancellationToken)
        {
            return CloseAsync(openKey, cancellationToken);
        }

        /// <inheritdoc />
        public async Task RemoveOpenAsync(string openKey, FileStateGuard guard, CancellationToken token)
        {
            await GuardedAsync(guard, () => CloseAsync(openKey, token), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            await _Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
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
            }, token).ConfigureAwait(false);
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
            bool added = await _Inner.TryAddDelegationAsync(delegation, now, cancellationToken).ConfigureAwait(false);
            if (added)
            {
                lock (_Lock)
                {
                    _Delegations[delegation.DelegationKey] = delegation;
                    _Recalls.Remove(delegation.DelegationKey);
                }
            }
            return added;
        }

        /// <inheritdoc />
        public async Task RemoveDelegationAsync(string delegationKey, CancellationToken cancellationToken)
        {
            await _Inner.RemoveDelegationAsync(delegationKey, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                _Delegations.Remove(delegationKey);
                _Recalls.Remove(delegationKey);
            }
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
                foreach (string key in _Recalls)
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
                    foreach (string client in ClientsOf(id)) _Clients.Remove(client);
                    PruneDelegations(null, id);
                    PruneLocks(null, id);
                    FileStateInstanceLease? lease;
                    if (_Instances.TryGetValue(id, out lease) && lease.ExpiresUtc <= request.StartsUtc) _Instances.Remove(id);
                }
            }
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
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a client has an object open.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when one has.</returns>
        internal bool IsOpen(string containerId, long objectId)
        {
            lock (_Lock)
            {
                return _OpenCounts.Count > 0 && _OpenCounts.ContainsKey(FileStateSql.SmbMatch(new FileStateObjectReference(containerId, objectId)));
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
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when one does.</returns>
        internal async Task<bool> RefusesSmbOpenAsync(string fileKey, uint access, uint deny, CancellationToken token)
        {
            uint uses = access & 3U;
            uint denied = deny & 3U;
            DateTimeOffset now = _Clock.GetUtcNow();
            // A probe must name some access; the bits it does not have are checked one at a time.
            if (uses != 0U) return !(await _Inner.CheckOpenAsync(new NfsStateOpen("smb-probe", fileKey, _NoClient, _NoClient, _NoClient, uses, denied), NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false)).Succeeded;
            if (denied == 0U) return false;
            NfsStateOpen? open = (await _Inner.CheckOpenAsync(new NfsStateOpen("smb-probe", fileKey, _NoClient, _NoClient, _NoClient, 3U, denied), NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false)).ConflictingOpen;
            return open != null && (open.ShareAccess & denied) != 0U;
        }

        #endregion

        #region Private-Methods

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

        private async Task GuardedAsync(FileStateGuard guard, Func<Task> change, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            if (_Owners == null) throw new FileStateRefusedException(FileStateRefusalEnum.Fenced);
            await _Gate.WaitAsync(token).ConfigureAwait(false);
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
            // Noted first, so an object is never open and unnoted.
            bool noted = NoteOpen(open);
            NfsStateOpenResult result = await _Inner.TryAddOpenAsync(open, scope, now, token).ConfigureAwait(false);
            if (noted && !result.Succeeded) ForgetOpen(open.OpenKey);
            return result;
        }

        private async Task CloseAsync(string openKey, CancellationToken token)
        {
            await _Inner.RemoveOpenAsync(openKey, token).ConfigureAwait(false);
            ForgetOpen(openKey);
        }

        private bool NoteOpen(NfsStateOpen open)
        {
            FileStateObjectReference? target = FileKeyResolver?.Invoke(open.FileKey);
            if (target == null) return false;
            string match = FileStateSql.SmbMatch(target);
            lock (_Lock)
            {
                if (!_Opens.TryAdd(open.OpenKey, new MemoryNfsOpen(match, open.ClientKey, open.InstanceId))) return false;
                _OpenCounts[match] = _OpenCounts.GetValueOrDefault(match) + 1;
                return true;
            }
        }

        private void ForgetOpen(string openKey)
        {
            lock (_Lock)
            {
                if (!_Opens.Remove(openKey, out MemoryNfsOpen? open)) return;
                int left = _OpenCounts.GetValueOrDefault(open.Match) - 1;
                if (left > 0) _OpenCounts[open.Match] = left;
                else _OpenCounts.Remove(open.Match);
            }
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
                all.AddRange(held ? NfsLockRanges.With(own, range) : NfsLockRanges.Without(own, range));
                if (all.Count > 0) _Held[match] = all;
                else _Held.Remove(match);
            }
        }

        // The caller holds the lock.
        private void PruneLocks(string? clientKey, string? instanceId)
        {
            List<string> closed = new List<string>();
            foreach (KeyValuePair<string, MemoryNfsOpen> entry in _Opens)
            {
                if ((clientKey != null && String.Equals(entry.Value.ClientKey, clientKey, StringComparison.Ordinal))
                    || (instanceId != null && String.Equals(entry.Value.InstanceId, instanceId, StringComparison.Ordinal))) closed.Add(entry.Key);
            }
            foreach (string key in closed) ForgetOpen(key);
            List<string> empty = new List<string>();
            foreach (KeyValuePair<string, List<NfsStateLock>> entry in _Held)
            {
                entry.Value.RemoveAll(l => (clientKey != null && String.Equals(l.ClientKey, clientKey, StringComparison.Ordinal))
                    || (instanceId != null && String.Equals(l.InstanceId, instanceId, StringComparison.Ordinal)));
                if (entry.Value.Count == 0) empty.Add(entry.Key);
            }
            foreach (string match in empty) _Held.Remove(match);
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
            }
        }

        #endregion
    }
}
