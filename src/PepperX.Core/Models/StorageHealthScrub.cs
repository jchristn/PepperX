namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// How far the search for damage is.
    /// </summary>
    public class StorageHealthScrub
    {
        /// <summary>
        /// When the volume that has waited longest was last read in full.
        /// </summary>
        public DateTime? OldestCompletedUtc { get; set; } = null;

        /// <summary>
        /// Bytes read by the scrubs in progress.
        /// </summary>
        public long BytesVerified { get; set; } = 0;

        /// <summary>
        /// Bytes that they read in all.
        /// </summary>
        public long BytesTotal { get; set; } = 0;

        /// <summary>
        /// Damaged and missing shards that are not repaired yet.
        /// </summary>
        public long UnresolvedFindings { get; set; } = 0;
    }
}
