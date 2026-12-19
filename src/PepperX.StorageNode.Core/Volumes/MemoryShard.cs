namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Generic;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// A shard in memory.
    /// </summary>
    internal sealed class MemoryShard
    {
        internal ShardDescription Description { get; }

        internal IReadOnlyList<byte[]> Chunks { get; }

        internal uint[] Crcs { get; }

        internal long SizeBytes { get; }

        internal DateTime WrittenUtc { get; } = DateTime.UtcNow;

        internal MemoryShard(ShardDescription description, IReadOnlyList<byte[]> chunks, uint[] crcs, long sizeBytes)
        {
            Description = description;
            Chunks = chunks;
            Crcs = crcs;
            SizeBytes = sizeBytes;
        }
    }
}
