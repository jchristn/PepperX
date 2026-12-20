namespace PepperX.StorageNode.Core.Clients
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Services;

    /// <summary>
    /// Talks to a storage node in the same process, without a network, frames, or signatures. Thread-safe.
    /// </summary>
    public sealed class InProcessStorageNodeClient : IStorageNodeClient
    {
        /// <summary>
        /// Address of every storage node in the same process.
        /// </summary>
        public const string InProcessAddress = "in-process";

        /// <inheritdoc />
        public string Address => InProcessAddress;

        private readonly StorageNodeService _Service;

        /// <summary>
        /// Instantiate the client.
        /// </summary>
        /// <param name="service">Storage node. The caller disposes it.</param>
        /// <exception cref="ArgumentNullException"><paramref name="service"/> is null.</exception>
        public InProcessStorageNodeClient(StorageNodeService service)
        {
            _Service = service ?? throw new ArgumentNullException(nameof(service));
        }

        /// <inheritdoc />
        public Task<StorageNodeStatus> GetStatusAsync(CancellationToken token = default)
        {
            return Task.FromResult(_Service.GetStatus());
        }

        /// <inheritdoc />
        public Task<IShardWriter> OpenWriteAsync(ShardHead head, string? volumeId, bool deferFlush, CancellationToken token = default)
        {
            return Task.FromResult(_Service.OpenWrite(head, volumeId, deferFlush));
        }

        /// <inheritdoc />
        public Task<ShardContent> OpenReadAsync(ShardId id, int firstChunk, int chunkCount, bool includeTrailer, CancellationToken token = default)
        {
            return Task.FromResult(_Service.OpenReadChunks(id, firstChunk, chunkCount));
        }

        /// <inheritdoc />
        public Task DeleteAsync(ShardId id, CancellationToken token = default)
        {
            _Service.Delete(id);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<List<ShardFlushResult>> FlushAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            return _Service.FlushAsync(ids, token);
        }

        /// <inheritdoc />
        public Task<List<ShardVerifyResult>> VerifyAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            return _Service.VerifyAsync(ids, token);
        }

        /// <inheritdoc />
        public Task<ShardInventoryPage> ListInventoryAsync(ShardInventoryQuery query, CancellationToken token = default)
        {
            return Task.FromResult(_Service.ListInventory(query));
        }

        /// <inheritdoc />
        public Task<int> AcknowledgeFindingsAsync(IReadOnlyList<string> findingIds, CancellationToken token = default)
        {
            return Task.FromResult(_Service.AcknowledgeFindings(findingIds));
        }

        /// <inheritdoc />
        public Task<StorageNodeRuntimeSettings> UpdateSettingsAsync(StorageNodeRuntimeSettings settings, CancellationToken token = default)
        {
            return Task.FromResult(_Service.UpdateSettings(settings));
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
