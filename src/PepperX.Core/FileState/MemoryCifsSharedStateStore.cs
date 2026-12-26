namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;

    /// <summary>
    /// <see cref="IClusterCifsStateStore"/> for Memory mode (FILE_PROTOCOLS_PLAN.md F6): the OpenCIFS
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

        #endregion

        #region Private-Members

        private readonly OpenCifsInMemorySharedStateStore _Inner;
        private readonly TimeProvider _Clock;
        private readonly object _Lock = new object();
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
                ids = new List<string>(_Instances.Keys);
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
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ExpireInstancesAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<string> expired = await _Inner.ExpireInstancesAsync(cancellationToken).ConfigureAwait(false);
            lock (_Lock)
            {
                foreach (string id in expired) _Instances.Remove(id);
            }
            return expired;
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedFileState> GetFileStateAsync(OpenCifsSharedFileKey file, CancellationToken cancellationToken)
        {
            return _Inner.GetFileStateAsync(file, cancellationToken);
        }

        /// <inheritdoc />
        public Task<bool> TryReplaceFileStateAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, CancellationToken cancellationToken)
        {
            return _Inner.TryReplaceFileStateAsync(expected, replacement, cancellationToken);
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
            OpenCifsSharedFileState state = await _Inner.GetFileStateAsync(new OpenCifsSharedFileKey(containerId, unchecked((ulong)objectId)), token).ConfigureAwait(false);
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
        public Task<FileStateStatistics> ReadStatisticsAsync(CancellationToken token)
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
            return Task.FromResult(stats);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }

        #endregion
    }
}
