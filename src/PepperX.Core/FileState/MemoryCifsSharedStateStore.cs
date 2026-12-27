namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;

    /// <summary>
    /// <see cref="IClusterCifsStateStore"/> for Memory mode (archive/FILE_PROTOCOLS_PLAN.md F6): the OpenCIFS
    /// <see cref="OpenCifsInMemorySharedStateStore"/>, with the node-wide renewal the controller's renewal timer uses. Breaks are
    /// delivered in process.
    /// </summary>
    /// <remarks>
    /// Thread safety: safe for concurrent use.
    /// </remarks>
    public sealed class MemoryCifsSharedStateStore : IClusterCifsStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string NodeId { get; }

        /// <inheritdoc />
        public Func<OpenCifsSharedFileKey, FileStateObjectReference?>? FileKeyResolver { get; set; } = null;

        /// <inheritdoc />
        public NfsCachingGrantHolder? Delegations { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly OpenCifsInMemorySharedStateStore _Inner;
        private readonly TimeProvider _Clock;
        private readonly object _Lock = new object();
        // A delete mark this old on a file nobody has open: the server that set it died before the deletion (as the PostgreSQL store).
        private static readonly TimeSpan _AbandonedDelete = TimeSpan.FromMinutes(1);
        private readonly Dictionary<string, string> _DeleteBy = new Dictionary<string, string>(StringComparer.Ordinal);
        // The files with SMB state and when it last changed; the library's store does not list them.
        private readonly Dictionary<OpenCifsSharedFileKey, DateTimeOffset> _Files = new Dictionary<OpenCifsSharedFileKey, DateTimeOffset>();
        // The files with opens or locks.
        private readonly HashSet<string> _Used = new HashSet<string>(StringComparer.Ordinal);
        private MemoryNfsStateStore? _Nfs = null;
        private MemoryFileStateOwnerStore? _Owners = null;
        // Since when each open is held and by whom, and since when each lock. The library's objects of a lock stay the same.
        private readonly Dictionary<string, KeyValuePair<DateTimeOffset, string?>> _OpenSince = new Dictionary<string, KeyValuePair<DateTimeOffset, string?>>(StringComparer.Ordinal);
        private readonly ConditionalWeakTable<OpenCifsSharedByteRangeLock, StrongBox<DateTimeOffset>> _LockSince = new ConditionalWeakTable<OpenCifsSharedByteRangeLock, StrongBox<DateTimeOffset>>();
        private readonly Dictionary<string, FileStateInstanceLease> _Instances = new Dictionary<string, FileStateInstanceLease>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nodeId">The controller this store writes for.</param>
        /// <param name="clock">Clock for instance leases; null for the system clock.</param>
        /// <exception cref="ArgumentNullException">nodeId is null or empty.</exception>
        public MemoryCifsSharedStateStore(string nodeId, TimeProvider? clock = null)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            _Clock = clock ?? TimeProvider.System;
            _Inner = new OpenCifsInMemorySharedStateStore(_Clock);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task RegisterInstanceAsync(string instanceId, TimeSpan leaseDuration, IOpenCifsSharedStateBreakHandler breakHandler, CancellationToken cancellationToken)
        {
            await _Inner.RegisterInstanceAsync(instanceId, leaseDuration, breakHandler, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                _Instances[instanceId] = new FileStateInstanceLease(leaseDuration, _Clock.GetUtcNow().Add(leaseDuration));
            }
        }

        /// <inheritdoc />
        public async Task<bool> RenewInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            bool renewed = await _Inner.RenewInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                FileStateInstanceLease? lease;
                if (renewed && _Instances.TryGetValue(instanceId, out lease)) lease.ExpiresUtc = _Clock.GetUtcNow().Add(lease.Duration);
                else if (!renewed) _Instances.Remove(instanceId);
            }
            return renewed;
        }

        /// <inheritdoc />
        public async Task<int> RenewNodeAsync(CancellationToken token)
        {
            List<string> ids;
            lock (_Lock)
            {
                // A server outside the cluster renews its own.
                ids = new List<string>();
                foreach (KeyValuePair<string, FileStateInstanceLease> entry in _Instances)
                {
                    if (!entry.Value.IsRemote) ids.Add(entry.Key);
                }
            }
            int renewed = 0;
            foreach (string id in ids)
            {
                if (await RenewInstanceAsync(id, token).ConfigureAwait(false)) renewed++;
            }
            return renewed;
        }

        /// <inheritdoc />
        public async Task UnregisterInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            await _Inner.UnregisterInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                _Instances.Remove(instanceId);
            }
            await ReviewUsesAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ExpireInstancesAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<string> expired = await _Inner.ExpireInstancesAsync(cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                foreach (string id in expired) _Instances.Remove(id);
            }
            await ReviewUsesAsync(cancellationToken).ConfigureAwait(false);
            await RemoveAbandonedMarksAsync(cancellationToken).ConfigureAwait(false);
            return expired;
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedFileState> GetFileStateAsync(OpenCifsSharedFileKey file, CancellationToken cancellationToken)
        {
            // Not asynchronous itself: the mark of the flow must stay with the caller.
            ArgumentNullException.ThrowIfNull(file);
            OpenCifsSharedFileState? refused = CifsStateFlow.Read(file);
            return refused != null ? Task.FromResult(refused) : ReadCompositeAsync(file, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<CifsFileView> ReadAsync(OpenCifsSharedFileKey file, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            OpenCifsSharedFileState state = await ReadCompositeAsync(file, token).ConfigureAwait(false);
            lock (_Lock)
            {
                string? by;
                return new CifsFileView(state, state.IsDeletePending && _DeleteBy.TryGetValue(file.ToString(), out by) ? by : null);
            }
        }

        /// <inheritdoc />
        public async Task<CifsReplaceOutcomeEnum> ReplaceOwnAsync(OpenCifsSharedFileKey file, CifsOwnState own, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(own);
            ArgumentNullException.ThrowIfNull(guard);
            if (_Owners == null) throw new FileStateRefusedException(FileStateRefusalEnum.Fenced);
            await EnterAsync(file, async () =>
            {
                OpenCifsSharedFileState now = await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false);
                return now.Version == own.Version && FileStateAcrossProtocols.AddsWriter(now, own.Over(now, guard.InstanceId));
            }, token).ConfigureAwait(false);
            SemaphoreSlim gate = _Nfs!.Gate;
            try
            {
                _Owners.Enter(FileStateSql.Smb, guard, 0L);
                OpenCifsSharedFileState current = await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false);
                if (current.Version != own.Version) return CifsReplaceOutcomeEnum.Changed;
                OpenCifsSharedFileState next = own.Over(current, guard.InstanceId);
                if (CifsOwnState.Overreaches(current, next)) return CifsReplaceOutcomeEnum.Changed;
                CifsReplaceOutcomeEnum outcome = await ReplaceAsync(current, next, own.ClientNames, token).ConfigureAwait(false);
                if (outcome != CifsReplaceOutcomeEnum.Replaced) return outcome;
                lock (_Lock)
                {
                    if (!next.IsDeletePending) _DeleteBy.Remove(file.ToString());
                    else if (!current.IsDeletePending && own.DeleteBy != null) _DeleteBy[file.ToString()] = own.DeleteBy;
                }
                return outcome;
            }
            finally
            {
                gate.Release();
            }
        }

        /// <inheritdoc />
        public async Task ReleaseAsync(string instanceId, CancellationToken token)
        {
            await _Inner.UnregisterInstanceAsync(instanceId, token).ConfigureAwait(false);
            lock (_Lock)
            {
                _Instances.Remove(instanceId);
            }
            await ReviewUsesAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> TryReplaceFileStateAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(replacement);
            if (_Nfs == null) return await StoreAsync(expected, replacement, null, cancellationToken).ConfigureAwait(false);
            bool adds = FileStateAcrossProtocols.AddsWriter(expected, FileStateAcrossProtocols.WithoutForeign(replacement));
            await EnterAsync(expected.Key, () => Task.FromResult(adds), cancellationToken).ConfigureAwait(false);
            try
            {
                CifsReplaceOutcomeEnum outcome = await ReplaceAsync(expected, replacement, null, cancellationToken).ConfigureAwait(false);
                if (outcome == CifsReplaceOutcomeEnum.ShareConflict) CifsStateFlow.Refuse(expected.Key);
                return outcome == CifsReplaceOutcomeEnum.Replaced;
            }
            finally
            {
                _Nfs.Gate.Release();
            }
        }

        /// <inheritdoc />
        public Task WaitForFileStateChangeAsync(OpenCifsSharedFileKey file, long version, TimeSpan maximumWait, CancellationToken cancellationToken)
        {
            return _Inner.WaitForFileStateChangeAsync(file, version, maximumWait, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedBreakResult> SendBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            return _Inner.SendBreakAsync(request, cancellationToken);
        }

        /// <inheritdoc />
        public Task<int> PurgeBreakRequestsAsync(TimeSpan olderThan, CancellationToken token)
        {
            // Breaks are delivered in process; nothing is queued.
            return Task.FromResult(0);
        }

        /// <inheritdoc />
        public async Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, FileShareAccessEnum access, string clientId, CancellationToken token)
        {
            return HolderIn(await _Inner.GetFileStateAsync(new OpenCifsSharedFileKey(containerId, unchecked((ulong)objectId)), token).ConfigureAwait(false), access, clientId);
        }

        /// <summary>
        /// Whether an SMB server runs, or a file that one served is still open.
        /// </summary>
        internal bool IsServing
        {
            get
            {
                lock (_Lock) return _Instances.Count > 0 || _Used.Count > 0;
            }
        }

        /// <summary>
        /// The objects of a container that are open or locked.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <returns>Object IDs.</returns>
        internal List<long> OpenObjects(string containerId)
        {
            List<long> ids = new List<long>();
            lock (_Lock)
            {
                foreach (OpenCifsSharedFileKey file in _Files.Keys)
                    if (String.Equals(file.VolumeId, containerId, StringComparison.Ordinal) && _Used.Contains(file.ToString())) ids.Add(unchecked((long)file.FileId));
            }
            return ids;
        }

        /// <summary>
        /// Whether a file was ever opened since the process started.
        /// </summary>
        internal bool MayHaveOpens
        {
            get
            {
                lock (_Lock) return _Used.Count > 0;
            }
        }

        /// <summary>
        /// <see cref="FindShareHolderAsync"/> for a caller that cannot wait; the library's store never does.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="access">What is wanted.</param>
        /// <param name="clientId">The client that asks, whose own opens do not count; empty for none.</param>
        /// <returns>The open that refuses, or null.</returns>
        internal FileShareHolder? FindShareHolder(string containerId, long objectId, FileShareAccessEnum access, string clientId)
        {
            if (!IsOpen(containerId, objectId)) return null;
            return HolderIn(_Inner.GetFileStateAsync(new OpenCifsSharedFileKey(containerId, unchecked((ulong)objectId)), CancellationToken.None).GetAwaiter().GetResult(), access, clientId);
        }

        private static FileShareHolder? HolderIn(OpenCifsSharedFileState state, FileShareAccessEnum access, string clientId)
        {
            foreach (OpenCifsSharedOpen open in state.Opens)
            {
                // An open for attributes only takes no part in share modes (MS-FSA 2.1.5.1.2.2).
                if (!open.HasReadAccess && !open.HasWriteAccess && !open.HasDeleteAccess) continue;
                if ((open.ShareAccess & (uint)access) != 0U) continue;
                string holder = open.ClientGuid.ToString("N");
                if (!String.Equals(holder, clientId, StringComparison.Ordinal)) return new FileShareHolder(FileStateSql.Smb, holder);
            }
            return null;
        }

        /// <inheritdoc />
        public async Task<FileStateStatistics> ReadStatisticsAsync(CancellationToken token)
        {
            FileStateStatistics stats = new FileStateStatistics();
            DateTimeOffset now = _Clock.GetUtcNow();
            lock (_Lock)
            {
                stats.Instances = _Instances.Count;
                foreach (FileStateInstanceLease lease in _Instances.Values)
                {
                    if (lease.ExpiresUtc <= now) stats.LapsedInstances++;
                }
            }
            foreach (OpenCifsSharedFileKey file in ListFiles())
            {
                OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false);
                stats.Opens += state.Opens.Count;
                stats.Locks += state.Locks.Count;
                foreach (OpenCifsSharedOpen open in state.Opens)
                {
                    // What the PostgreSQL store keeps a caching grant for.
                    if (open.OplockLevel != Smb2OplockLevel.None || open.LeaseKey.HasValue || open.LeaseState != Smb2LeaseState.None) stats.CachingGrants++;
                }
            }
            return stats;
        }

        /// <inheritdoc />
        public async Task<List<FileHoldRecord>> ListHoldsAsync(FileHoldFilter filter, DateTimeOffset now, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(filter);
            List<FileHoldRecord> holds = new List<FileHoldRecord>();
            foreach (OpenCifsSharedFileKey file in ListFiles())
            {
                OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false);
                foreach (OpenCifsSharedOpen open in state.Opens)
                {
                    if (!filter.Takes(open.ClientGuid.ToString("N"), file.VolumeId)) continue;
                    FileHoldRecord hold = Describe(FileHoldRecord.Of(FileHoldKindEnum.Open, file, open, TargetOf(file)), now);
                    holds.Add(hold);
                    FileHoldRecord? locks = null;
                    foreach (OpenCifsSharedByteRangeLock held in state.Locks)
                    {
                        if (!String.Equals(held.OwnerOpenId, open.OpenId, StringComparison.Ordinal)) continue;
                        DateTimeOffset since = _LockSince.TryGetValue(held, out StrongBox<DateTimeOffset>? taken) ? taken.Value : hold.SinceUtc;
                        if (locks == null)
                        {
                            locks = Describe(FileHoldRecord.Of(FileHoldKindEnum.Lock, file, open, TargetOf(file)), now);
                            locks.SinceUtc = since;
                            holds.Add(locks);
                        }
                        if (since > locks.SinceUtc) locks.SinceUtc = since;
                        locks.Ranges.Add(new FileStateRange { Offset = held.Offset, Length = held.Length, Exclusive = held.IsExclusive });
                    }
                }
            }
            return holds;
        }

        /// <inheritdoc />
        public Task<bool> ReleaseLocksAsync(OpenCifsSharedFileKey file, string openId, CancellationToken token)
        {
            return FileStateAcrossProtocols.ReleaseSmbLocksAsync(this, file, openId, token);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether an SMB client has an object open.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when one has.</returns>
        internal bool IsOpen(string containerId, long objectId)
        {
            lock (_Lock)
            {
                return _Used.Count > 0 && _Used.Contains(FileStateSql.SmbMatch(new FileStateObjectReference(containerId, objectId)));
            }
        }

        /// <summary>
        /// Name the NFS state of the same files and the instances of servers outside the cluster.
        /// </summary>
        /// <param name="nfs">NFS state.</param>
        /// <param name="owners">Instances.</param>
        internal void Join(MemoryNfsStateStore nfs, MemoryFileStateOwnerStore owners)
        {
            _Nfs = nfs;
            _Owners = owners;
        }

        /// <summary>
        /// Start or extend the lease of an instance of a server outside the cluster.
        /// </summary>
        /// <param name="instanceId">Instance.</param>
        /// <param name="lease">Length of the lease.</param>
        /// <param name="start">True to start it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the lease ended before.</returns>
        internal async Task<bool> LeaseRemoteAsync(string instanceId, TimeSpan lease, bool start, CancellationToken token)
        {
            // Such an instance grants no oplock or lease, so nothing is ever broken there.
            if (!start) return await RenewInstanceAsync(instanceId, token).ConfigureAwait(false);
            await _Inner.RegisterInstanceAsync(instanceId, lease, new NoBreakHandler(), token).ConfigureAwait(false);
            lock (_Lock)
            {
                _Instances[instanceId] = new FileStateInstanceLease(lease, _Clock.GetUtcNow().Add(lease)) { IsRemote = true };
            }
            return true;
        }

        /// <summary>
        /// The SMB lock that conflicts with an NFS one.
        /// </summary>
        /// <param name="target">The object.</param>
        /// <param name="wanted">The NFS lock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The holder, or null.</returns>
        internal async Task<NfsStateLock?> FindConflictingLockAsync(FileStateObjectReference target, NfsStateLock wanted, CancellationToken token)
        {
            OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(KeyOf(target), token).ConfigureAwait(false);
            foreach (OpenCifsSharedByteRangeLock held in state.Locks)
            {
                if (held.Length == 0UL || (!held.IsExclusive && !wanted.Exclusive)) continue;
                ulong last = unchecked(held.Offset + held.Length - 1UL);
                if (last < held.Offset) last = UInt64.MaxValue;
                if (held.Offset <= wanted.LastByte && last >= wanted.FirstByte)
                    return FileStateAcrossProtocols.SmbHolder(wanted.FileKey, held.OwnerOpenId, state.FindOpen(held.OwnerOpenId)?.InstanceId ?? String.Empty, held.Offset, last, held.IsExclusive);
            }
            return null;
        }

        /// <summary>
        /// The SMB open whose share modes do not allow an NFS one, or that uses the file in a way the NFS open denies.
        /// </summary>
        /// <param name="target">The object.</param>
        /// <param name="access">What the NFS open does: 1 read, 2 write.</param>
        /// <param name="deny">What it denies.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The holder, or null.</returns>
        internal async Task<FileShareHolder?> FindConflictingOpenAsync(FileStateObjectReference target, uint access, uint deny, CancellationToken token)
        {
            OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(KeyOf(target), token).ConfigureAwait(false);
            foreach (OpenCifsSharedOpen open in state.Opens)
            {
                uint uses = FileStateAcrossProtocols.AccessOf(open);
                if (uses != 0U && ((access & ~open.ShareAccess & 7U) != 0U || (uses & deny) != 0U)) return new FileShareHolder(FileStateSql.Smb, open.ClientGuid.ToString("N"));
            }
            return null;
        }

        /// <summary>
        /// Wake SMB clients that wait for bytes of an object an NFS client released.
        /// </summary>
        /// <param name="target">The object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task WakeAsync(FileStateObjectReference target, CancellationToken token)
        {
            OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(KeyOf(target), token).ConfigureAwait(false);
            // The same state again gets a new version, which ends every wait.
            if (!state.IsEmpty) await _Inner.TryReplaceFileStateAsync(state, state, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private FileHoldRecord Describe(FileHoldRecord hold, DateTimeOffset now)
        {
            hold.NodeId = NodeId;
            lock (_Lock)
            {
                if (_OpenSince.TryGetValue(hold.OpenKey!, out KeyValuePair<DateTimeOffset, string?> made))
                {
                    hold.SinceUtc = made.Key;
                    hold.ClientName = made.Value;
                }
                hold.InstanceLive = _Instances.TryGetValue(hold.InstanceId, out FileStateInstanceLease? lease) && lease.ExpiresUtc > now;
            }
            return hold;
        }

        private static OpenCifsSharedFileKey KeyOf(FileStateObjectReference target)
        {
            return new OpenCifsSharedFileKey(target.ContainerId, unchecked((ulong)target.ObjectId));
        }

        private static FileStateObjectReference? TargetOf(OpenCifsSharedFileKey file)
        {
            return file.FileId > Int64.MaxValue ? null : new FileStateObjectReference(file.VolumeId, (long)file.FileId);
        }

        /// <summary>
        /// Whether SMB clients use a file in a way that keeps it from being delegated. The caller holds the gate.
        /// </summary>
        /// <param name="target">File.</param>
        /// <param name="write">A write delegation.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if so.</returns>
        internal async Task<bool> ForbidsDelegationAsync(FileStateObjectReference target, bool write, CancellationToken token)
        {
            return FileStateAcrossProtocols.ForbidsDelegation(await _Inner.GetFileStateAsync(new OpenCifsSharedFileKey(target.ContainerId, (ulong)target.ObjectId), token).ConfigureAwait(false), write);
        }

        private async Task<OpenCifsSharedFileState> ReadCompositeAsync(OpenCifsSharedFileKey file, CancellationToken token)
        {
            OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false);
            FileStateObjectReference? target = _Nfs == null ? null : TargetOf(file);
            return target == null ? state : FileStateAcrossProtocols.WithForeign(state, _Nfs!.LocksForSmb(target));
        }

        // Take the gate; when the change adds something a delegation is in the way of, with the file's delegations taken back first.
        private async Task EnterAsync(OpenCifsSharedFileKey file, Func<Task<bool>> adds, CancellationToken token)
        {
            FileStateObjectReference? target = TargetOf(file);
            while (true)
            {
                await _Nfs!.Gate.WaitAsync(token).ConfigureAwait(false);
                bool blocked = true;
                try
                {
                    blocked = Delegations != null && target != null && _Nfs.HasDelegationHere(target.ObjectId) && await adds().ConfigureAwait(false);
                    if (!blocked) return;
                }
                finally
                {
                    if (blocked) _Nfs.Gate.Release();
                }
                await Delegations!.RecallForStateAsync(target!, null, token).ConfigureAwait(false);
            }
        }

        // The caller holds the gate.
        private async Task<CifsReplaceOutcomeEnum> ReplaceAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, Dictionary<string, string>? names, CancellationToken token)
        {
            OpenCifsSharedFileState next = FileStateAcrossProtocols.WithoutForeign(replacement);
            FileStateObjectReference? target = TargetOf(expected.Key);
            if (target != null)
            {
                List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
                List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
                FileStateAcrossProtocols.Added(expected, next, locks, opens);
                string fileKey = FileSystemApiService.StateFileKey(target.ContainerId, target.ObjectId);
                foreach (OpenCifsSharedOpen open in opens)
                {
                    uint access = FileStateAcrossProtocols.AccessOf(open);
                    if (access != 0U && _Nfs!.RefusesSmbOpen(fileKey, access, ~open.ShareAccess & 7U)) return CifsReplaceOutcomeEnum.ShareConflict;
                }
                if (locks.Count > 0 && FileStateAcrossProtocols.Conflicts(locks, _Nfs!.LocksForSmb(target))) return CifsReplaceOutcomeEnum.Changed;
            }
            return await StoreAsync(expected, next, names, token).ConfigureAwait(false) ? CifsReplaceOutcomeEnum.Replaced : CifsReplaceOutcomeEnum.Changed;
        }

        private async Task<bool> StoreAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState next, Dictionary<string, string>? names, CancellationToken token)
        {
            // Read in the flow of the CREATE.
            string? client = CifsStateFlow.ClientName();
            // Noted first, so state is never held unlisted; the statistics forget a file whose state turns out empty.
            lock (_Lock)
            {
                _Files[expected.Key] = _Clock.GetUtcNow();
                if (next.Opens.Count > 0 || next.Locks.Count > 0) _Used.Add(expected.Key.ToString());
            }
            bool replaced = await _Inner.TryReplaceFileStateAsync(expected, next, token).ConfigureAwait(false);
            if (replaced) NoteSince(expected, next, names, client);
            if (!replaced || (next.Opens.Count == 0 && next.Locks.Count == 0)) await ReviewUseAsync(expected.Key, token).ConfigureAwait(false);
            return replaced;
        }

        private void NoteSince(OpenCifsSharedFileState expected, OpenCifsSharedFileState next, Dictionary<string, string>? names, string? client)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            lock (_Lock)
            {
                foreach (OpenCifsSharedOpen open in expected.Opens)
                {
                    if (next.FindOpen(open.OpenId) == null) _OpenSince.Remove(open.OpenId);
                }
                foreach (OpenCifsSharedOpen open in next.Opens)
                {
                    string? name = names == null ? client : names.GetValueOrDefault(open.OpenId);
                    _OpenSince.TryAdd(open.OpenId, new KeyValuePair<DateTimeOffset, string?>(now, name));
                }
            }
            foreach (OpenCifsSharedByteRangeLock held in next.Locks) _LockSince.TryAdd(held, new StrongBox<DateTimeOffset>(now));
        }

        // Forget the opens that ended with their instance.
        private async Task PruneSinceAsync(CancellationToken token)
        {
            HashSet<string> open = new HashSet<string>(StringComparer.Ordinal);
            foreach (OpenCifsSharedFileKey file in ListFiles())
            {
                foreach (OpenCifsSharedOpen held in (await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false)).Opens) open.Add(held.OpenId);
            }
            lock (_Lock)
            {
                foreach (string id in new List<string>(_OpenSince.Keys))
                {
                    if (!open.Contains(id)) _OpenSince.Remove(id);
                }
            }
        }

        // Note whether a file still has opens or locks, from the library's store.
        private async Task ReviewUseAsync(OpenCifsSharedFileKey file, CancellationToken token)
        {
            OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false);
            lock (_Lock)
            {
                if (state.Opens.Count > 0 || state.Locks.Count > 0) _Used.Add(file.ToString());
                else _Used.Remove(file.ToString());
            }
        }

        private async Task ReviewUsesAsync(CancellationToken token)
        {
            if (_Nfs != null) await _Nfs.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                foreach (OpenCifsSharedFileKey file in ListFiles())
                {
                    bool used;
                    lock (_Lock) used = _Used.Contains(file.ToString());
                    if (used) await ReviewUseAsync(file, token).ConfigureAwait(false);
                }
                await PruneSinceAsync(token).ConfigureAwait(false);
            }
            finally
            {
                if (_Nfs != null) _Nfs.Gate.Release();
            }
        }

        private List<OpenCifsSharedFileKey> ListFiles()
        {
            lock (_Lock)
            {
                return new List<OpenCifsSharedFileKey>(_Files.Keys);
            }
        }

        // Forget a file with no state left, unless it changed again since the caller read it.
        private void Forget(OpenCifsSharedFileKey file, DateTimeOffset asOf)
        {
            lock (_Lock)
            {
                DateTimeOffset changed;
                if (_Files.TryGetValue(file, out changed) && changed < asOf)
                {
                    _Files.Remove(file);
                    _DeleteBy.Remove(file.ToString());
                }
            }
        }

        private async Task RemoveAbandonedMarksAsync(CancellationToken token)
        {
            if (_Nfs != null) await _Nfs.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                foreach (OpenCifsSharedFileKey file in ListFiles())
                {
                    DateTimeOffset now = _Clock.GetUtcNow();
                    OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(file, token).ConfigureAwait(false);
                    if (state.IsEmpty)
                    {
                        Forget(file, now);
                        continue;
                    }
                    if (!state.IsDeletePending || state.Opens.Count > 0) continue;
                    lock (_Lock)
                    {
                        DateTimeOffset changed;
                        if (!_Files.TryGetValue(file, out changed) || now - changed <= _AbandonedDelete) continue;
                    }
                    if (await _Inner.TryReplaceFileStateAsync(state, state.WithDeletePending(false), token).ConfigureAwait(false)) Forget(file, now);
                }
            }
            finally
            {
                if (_Nfs != null) _Nfs.Gate.Release();
            }
        }

        #endregion
    }
}
