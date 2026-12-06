namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode node table: one row, the local node. A heartbeat from another node identifier replaces it,
    /// since a Memory store belongs to exactly one node.
    /// </summary>
    public sealed class MemoryNodeMethods : INodeMethods
    {
        #region Private-Members

        private readonly MemoryStore _Store;
        private readonly object _Sync = new object();
        private NodeRecord? _Node = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public MemoryNodeMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Insert or refresh the node row. The first insert keeps its start and creation times on refresh.
        /// </summary>
        /// <param name="node">Node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task UpsertHeartbeatAsync(NodeRecord node, CancellationToken token = default)
        {
            if (node == null) throw new ArgumentNullException(nameof(node));
            lock (_Sync)
            {
                if (_Node != null && String.Equals(_Node.Id, node.Id, StringComparison.Ordinal))
                {
                    _Node.Hostname = node.Hostname;
                    _Node.LastHeartbeatUtc = node.LastHeartbeatUtc;
                }
                else
                {
                    _Node = Copy(node);
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// The node row, if any.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zero or one node.</returns>
        public Task<IReadOnlyList<NodeRecord>> ListAsync(CancellationToken token = default)
        {
            List<NodeRecord> result = new List<NodeRecord>();
            lock (_Sync)
            {
                if (_Node != null) result.Add(Copy(_Node));
            }

            IReadOnlyList<NodeRecord> list = result;
            return Task.FromResult(list);
        }

        /// <summary>
        /// The node row when its heartbeat is older than the threshold.
        /// </summary>
        /// <param name="deadAfterSeconds">Threshold in seconds.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zero or one node.</returns>
        public Task<IReadOnlyList<NodeRecord>> ListDeadAsync(int deadAfterSeconds, CancellationToken token = default)
        {
            if (deadAfterSeconds < 1) deadAfterSeconds = 1;
            DateTime cutoff = _Store.Clock.UtcNow.AddSeconds(-deadAfterSeconds);
            List<NodeRecord> result = new List<NodeRecord>();
            lock (_Sync)
            {
                if (_Node != null && _Node.LastHeartbeatUtc < cutoff) result.Add(Copy(_Node));
            }

            IReadOnlyList<NodeRecord> list = result;
            return Task.FromResult(list);
        }

        /// <summary>
        /// Delete the node row when its identifier matches.
        /// </summary>
        /// <param name="nodeId">Node identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task DeleteAsync(string nodeId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            lock (_Sync)
            {
                if (_Node != null && String.Equals(_Node.Id, nodeId, StringComparison.Ordinal)) _Node = null;
            }

            return Task.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private static NodeRecord Copy(NodeRecord source)
        {
            return new NodeRecord
            {
                Id = source.Id,
                Hostname = source.Hostname,
                StartedUtc = source.StartedUtc,
                LastHeartbeatUtc = source.LastHeartbeatUtc,
                CreatedUtc = source.CreatedUtc
            };
        }

        #endregion
    }
}
