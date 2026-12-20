namespace PepperX.StorageNode.Core.Clients
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// What a controller asks of one storage node, over the network or in its own process. Every method throws a
    /// <see cref="StorageNodeException"/> when the storage node refuses, fails, or does not answer. Thread-safe.
    /// </summary>
    public interface IStorageNodeClient : IDisposable
    {
        /// <summary>
        /// Where the storage node is: a URL, or <c>in-process</c>.
        /// </summary>
        string Address { get; }

        /// <summary>
        /// Ask for the state of the storage node.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>State.</returns>
        Task<StorageNodeStatus> GetStatusAsync(CancellationToken token = default);

        /// <summary>
        /// Start to write a shard.
        /// </summary>
        /// <param name="head">What the shard is.</param>
        /// <param name="volumeId">Volume, or null to let the storage node choose.</param>
        /// <param name="deferFlush">Whether the shard reaches the disk only with <see cref="FlushAsync"/>.</param>
        /// <param name="token">Cancels the whole write.</param>
        /// <returns>Writer.</returns>
        Task<IShardWriter> OpenWriteAsync(ShardHead head, string? volumeId, bool deferFlush, CancellationToken token = default);

        /// <summary>
        /// Open chunks of a shard.
        /// </summary>
        /// <param name="id">Shard.</param>
        /// <param name="firstChunk">First chunk.</param>
        /// <param name="chunkCount">Number of chunks. Below 0 means all up to the end, 0 only the description.</param>
        /// <param name="includeTrailer">Whether the description needs the trailer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The chunks, and the description of the shard.</returns>
        Task<ShardContent> OpenReadAsync(ShardId id, int firstChunk, int chunkCount, bool includeTrailer, CancellationToken token = default);

        /// <summary>
        /// Delete a shard.
        /// </summary>
        /// <param name="id">Shard.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. It also succeeds when the shard was not there.</returns>
        Task DeleteAsync(ShardId id, CancellationToken token = default);

        /// <summary>
        /// Put shards on disk that were written with a deferred flush.
        /// </summary>
        /// <param name="ids">Shards, 1000 at most.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One result for each shard, in order.</returns>
        Task<List<ShardFlushResult>> FlushAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default);

        /// <summary>
        /// Read shards in full and check them.
        /// </summary>
        /// <param name="ids">Shards, 1000 at most.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One result for each shard, in order.</returns>
        Task<List<ShardVerifyResult>> VerifyAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default);

        /// <summary>
        /// List shards.
        /// </summary>
        /// <param name="query">Which ones.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        Task<ShardInventoryPage> ListInventoryAsync(ShardInventoryQuery query, CancellationToken token = default);

        /// <summary>
        /// Drop findings that have been recorded.
        /// </summary>
        /// <param name="findingIds">Findings, 1000 at most.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of findings dropped.</returns>
        Task<int> AcknowledgeFindingsAsync(IReadOnlyList<string> findingIds, CancellationToken token = default);

        /// <summary>
        /// Change settings while the storage node runs.
        /// </summary>
        /// <param name="settings">Settings. Null ones stay as they are.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings after the change.</returns>
        Task<StorageNodeRuntimeSettings> UpdateSettingsAsync(StorageNodeRuntimeSettings settings, CancellationToken token = default);
    }
}
