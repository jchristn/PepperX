namespace PepperX.StorageNode.Core.Volumes
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// One place where a storage node keeps shards. The storage node keeps the inventory and decides who may write what; a volume only
    /// stores. Thread-safe for different shards.
    /// </summary>
    internal interface IShardVolume : IDisposable
    {
        string VolumeId { get; }

        string Path { get; }

        VolumeHealthEnum Health { get; }

        string? HealthReason { get; }

        long ErrorCount { get; }

        long CapacityBytes { get; }

        long FreeBytes { get; }

        long ReservedBytes { get; }

        /// <summary>
        /// See whether the disk is still there, and change the health when it has gone or has come back.
        /// </summary>
        /// <returns>False when it is gone.</returns>
        bool CheckPresence();

        /// <summary>
        /// Every shard on the volume.
        /// </summary>
        IEnumerable<ShardInventoryEntry> Scan(CancellationToken token);

        /// <summary>
        /// Start a shard. <paramref name="published"/> runs when the shard is in place, before its flush.
        /// </summary>
        IShardWriter Create(ShardHead head, bool deferFlush, Action<ShardInventoryEntry> published, Action<bool> ended);

        /// <summary>
        /// Open a range of a shard, given the size of its chunks. A count below 0 means up to the end. Returns null when the shard is not there.
        /// </summary>
        ShardContent? Open(ShardId id, Func<int, long> offsetOf, Func<int, long> countOf);

        /// <summary>
        /// Put a shard that was written without a flush on disk.
        /// </summary>
        Task FlushAsync(IReadOnlyList<ShardId> ids, Action<ShardId, Exception?> done, CancellationToken token);

        bool Delete(ShardId id);

        void CountError(string reason, bool isWriteError);
    }
}
