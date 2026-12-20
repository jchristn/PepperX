namespace PepperX.StorageNode.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Volumes;

    /// <summary>
    /// A shard in the inventory.
    /// </summary>
    internal sealed class ShardRecord
    {
        internal static IComparer<ShardRecord> Order { get; } = Comparer<ShardRecord>.Create(Compare);

        internal ShardId Id { get; }

        internal IShardVolume? Volume { get; }

        internal long SizeBytes { get; }

        internal DateTime WrittenUtc { get; }

        /// <summary>
        /// Whether this process is known to have flushed the shard. Null when the shard was found by the scan at start.
        /// </summary>
        internal bool? IsFlushed { get; set; }

        internal ShardRecord(ShardId id, IShardVolume? volume, long sizeBytes, DateTime writtenUtc, bool? isFlushed)
        {
            Id = id;
            Volume = volume;
            SizeBytes = sizeBytes;
            WrittenUtc = writtenUtc;
            IsFlushed = isFlushed;
        }

        private static int Compare(ShardRecord? a, ShardRecord? b)
        {
            int order = String.CompareOrdinal(a!.Id.ExtentId, b!.Id.ExtentId);
            if (order == 0) order = a.Id.Index.CompareTo(b.Id.Index);
            return order != 0 ? order : a.Id.Generation.CompareTo(b.Id.Generation);
        }
    }
}
