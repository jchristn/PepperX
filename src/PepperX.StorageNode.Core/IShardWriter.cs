namespace PepperX.StorageNode.Core
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// Writes one shard. Nothing can be read before <see cref="CompleteAsync"/> has succeeded, and disposing a writer that was not completed
    /// leaves nothing behind. Not thread-safe.
    /// </summary>
    public interface IShardWriter : IAsyncDisposable
    {
        /// <summary>
        /// Write one chunk of the body. Every chunk but the last has the size that the head gives.
        /// </summary>
        /// <param name="chunk">Chunk. It may be reused when the task has completed.</param>
        /// <param name="crc32c">CRC32C of the chunk. The storage node checks it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="StorageNodeException">The storage node refused or failed.</exception>
        Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, uint crc32c, CancellationToken token = default);

        /// <summary>
        /// Finish the shard and make it readable. Unless the flush was deferred, it is on disk when this returns.
        /// </summary>
        /// <param name="trailerJson">Trailer, as UTF-8 JSON.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was written.</returns>
        /// <exception cref="StorageNodeException">The storage node refused or failed.</exception>
        Task<ShardWriteResult> CompleteAsync(ReadOnlyMemory<byte> trailerJson, CancellationToken token = default);
    }
}
