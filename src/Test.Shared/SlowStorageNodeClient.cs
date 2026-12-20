namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// A storage node whose answers a test holds back or refuses.
    /// </summary>
    public sealed class SlowStorageNodeClient : IStorageNodeClient
    {
        /// <summary>
        /// Runs before each read. Null: nothing.
        /// </summary>
        public Func<CancellationToken, Task>? BeforeRead { get; set; } = null;

        /// <summary>
        /// Runs before each write. Null: nothing.
        /// </summary>
        public Func<CancellationToken, Task>? BeforeWrite { get; set; } = null;

        /// <inheritdoc />
        public string Address => _Inner.Address;

        private readonly IStorageNodeClient _Inner;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The storage node.</param>
        public SlowStorageNodeClient(IStorageNodeClient inner)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <inheritdoc />
        public Task<StorageNodeStatus> GetStatusAsync(CancellationToken token = default)
        {
            return _Inner.GetStatusAsync(token);
        }

        /// <inheritdoc />
        public async Task<IShardWriter> OpenWriteAsync(ShardHead head, string? volumeId, bool deferFlush, CancellationToken token = default)
        {
            if (BeforeWrite != null) await BeforeWrite(token).ConfigureAwait(false);
            return await _Inner.OpenWriteAsync(head, volumeId, deferFlush, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ShardContent> OpenReadAsync(ShardId id, int firstChunk, int chunkCount, bool includeTrailer, CancellationToken token = default)
        {
            if (BeforeRead != null) await BeforeRead(token).ConfigureAwait(false);
            return await _Inner.OpenReadAsync(id, firstChunk, chunkCount, includeTrailer, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task DeleteAsync(ShardId id, CancellationToken token = default)
        {
            return _Inner.DeleteAsync(id, token);
        }

        /// <inheritdoc />
        public Task<List<ShardFlushResult>> FlushAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            return _Inner.FlushAsync(ids, token);
        }

        /// <inheritdoc />
        public Task<List<ShardVerifyResult>> VerifyAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            return _Inner.VerifyAsync(ids, token);
        }

        /// <inheritdoc />
        public Task<ShardInventoryPage> ListInventoryAsync(ShardInventoryQuery query, CancellationToken token = default)
        {
            return _Inner.ListInventoryAsync(query, token);
        }

        /// <inheritdoc />
        public Task<int> AcknowledgeFindingsAsync(IReadOnlyList<string> findingIds, CancellationToken token = default)
        {
            return _Inner.AcknowledgeFindingsAsync(findingIds, token);
        }

        /// <inheritdoc />
        public Task<StorageNodeRuntimeSettings> UpdateSettingsAsync(StorageNodeRuntimeSettings settings, CancellationToken token = default)
        {
            return _Inner.UpdateSettingsAsync(settings, token);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            // The harness owns the storage node.
        }
    }
}
