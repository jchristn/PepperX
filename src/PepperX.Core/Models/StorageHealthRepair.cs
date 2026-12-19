namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// What is being rebuilt.
    /// </summary>
    public class StorageHealthRepair
    {
        /// <summary>
        /// When the shards of a storage node that is down start to be rebuilt.
        /// </summary>
        public DateTime? StartsUtc { get; set; } = null;

        /// <summary>
        /// Why nothing is rebuilt automatically.
        /// </summary>
        public string? PausedReason { get; set; } = null;

        /// <summary>
        /// Why extents that miss a shard cannot be repaired now.
        /// </summary>
        public string? BlockedReason { get; set; } = null;

        /// <summary>
        /// Extents being repaired now.
        /// </summary>
        public long ActiveJobs { get; set; } = 0;

        /// <summary>
        /// Extents that miss a shard.
        /// </summary>
        public long ExtentsRemaining { get; set; } = 0;

        /// <summary>
        /// Their size.
        /// </summary>
        public long BytesRemaining { get; set; } = 0;

        /// <summary>
        /// Bytes repaired per second, over the last minute.
        /// </summary>
        public long BytesPerSecond { get; set; } = 0;

        /// <summary>
        /// When the repair ends at that rate.
        /// </summary>
        public DateTime? EstimatedCompletionUtc { get; set; } = null;
    }
}
