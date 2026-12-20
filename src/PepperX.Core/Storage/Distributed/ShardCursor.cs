namespace PepperX.Core.Storage.Distributed
{
    using System;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// A shard that is read chunk by chunk.
    /// </summary>
    internal sealed class ShardCursor : IDisposable
    {
        internal ShardContent Content { get; }

        internal int NextChunk { get; set; }

        internal ShardCursor(ShardContent content, int firstChunk)
        {
            Content = content;
            NextChunk = firstChunk;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Content.Dispose();
        }
    }
}
