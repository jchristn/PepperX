namespace PepperX.StorageNode.Core.Format
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Chunks of a shard in memory. The reference keeps the bytes of a deleted shard until the last reader closes.
    /// </summary>
    internal sealed class MemoryChunkSource : ChunkSource
    {
        internal override bool NeedsBuffer => false;

        private readonly IReadOnlyList<byte[]> _Chunks;

        internal MemoryChunkSource(IReadOnlyList<byte[]> chunks)
        {
            _Chunks = chunks;
        }

        internal override ReadOnlyMemory<byte> Read(int index, int length, byte[] buffer)
        {
            return _Chunks[index].AsMemory(0, length);
        }

        public override void Dispose()
        {
        }
    }
}
