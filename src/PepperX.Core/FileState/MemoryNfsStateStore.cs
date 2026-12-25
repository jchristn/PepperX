namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.Delegations;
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
        private readonly TimeProvider _Clock;
        private const string _NoClient = "pepperx-none";
        private readonly object _Lock = new object();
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
                    if (lease.ExpiresUtc <= now) continue;
                    lease.ExpiresUtc = now.Add(lease.Duration);
                    renewed++;
                }
            }
            return Task.FromResult(renewed);
        }

        /// <inheritdoc />
        /// <remarks>
        /// The library store has no per-instance removal; the state it holds goes with the process, and a Memory-mode node has
        /// one instance.
        /// </remarks>
        public Task UnregisterInstanceAsync(string instanceId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            lock (_Lock)
            {
                _Instances.Remove(instanceId);
                PruneDelegations(null, instanceId);
            }
            return Task.CompletedTask;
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
            return stats;
        }

        /// <inheritdoc />
        public Task UpsertClientAsync(NfsStateClient client, CancellationToken cancellationToken)
        {
            return _Inner.UpsertClientAsync(client, cancellationToken);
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
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClient>> RemoveExpiredClientsAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            IReadOnlyList<NfsStateClient> removed = await _Inner.RemoveExpiredClientsAsync(now, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                foreach (NfsStateClient client in removed) PruneDelegations(client.ClientKey, null);
            }
            return removed;
        }

        /// <inheritdoc />
        public Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.TryAddOpenAsync(open, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task<NfsStateOpenResult> CheckOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.CheckOpenAsync(open, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return _Inner.UpdateOpenAsync(openKey, shareAccess, shareDeny, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveOpenAsync(string openKey, CancellationToken cancellationToken)
        {
            return _Inner.RemoveOpenAsync(openKey, cancellationToken);
        }

        /// <inheritdoc />
        public Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.TryAcquireLockAsync(lockRequest, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task<NfsStateLockResult> TestLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return _Inner.TestLockAsync(lockRequest, scope, now, cancellationToken);
        }

        /// <inheritdoc />
        public Task ReleaseLockAsync(NfsStateLock lockRequest, CancellationToken cancellationToken)
        {
            return _Inner.ReleaseLockAsync(lockRequest, cancellationToken);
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
            NfsGracePeriod grace = await _Inner.BeginGraceAsync(request, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                foreach (string id in request.InstanceIds)
                {
                    PruneDelegations(null, id);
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

        #region Private-Methods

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
