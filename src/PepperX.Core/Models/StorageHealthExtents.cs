namespace PepperX.Core.Models
{
    /// <summary>
    /// Extents by how safe they are. The classes do not overlap.
    /// </summary>
    public class StorageHealthExtents
    {
        /// <summary>
        /// All extents, those of the system included.
        /// </summary>
        public long Total { get; set; } = 0;

        /// <summary>
        /// Extents with all their shards.
        /// </summary>
        public long FullyProtected { get; set; } = 0;

        /// <summary>
        /// Extents that miss a shard and can still lose one.
        /// </summary>
        public long Degraded { get; set; } = 0;

        /// <summary>
        /// Extents that should survive a loss and no longer can.
        /// </summary>
        public long AtRisk { get; set; } = 0;

        /// <summary>
        /// Extents that cannot be read now.
        /// </summary>
        public long Unavailable { get; set; } = 0;

        /// <summary>
        /// Those of the unavailable extents that no storage node can bring back: too few of their shards are left, retired storage nodes and volumes not counted.
        /// </summary>
        public long Lost { get; set; } = 0;

        /// <summary>
        /// Extents that are kept once, because their policy says so.
        /// </summary>
        public long SingleCopy { get; set; } = 0;

        /// <summary>
        /// Extents that were written with another policy, or another version of it, than their container has now.
        /// </summary>
        public long OlderLayout { get; set; } = 0;

        /// <summary>
        /// Size of the extents that are not fully protected.
        /// </summary>
        public long DegradedBytes { get; set; } = 0;

        /// <summary>
        /// Size of the extents at risk.
        /// </summary>
        public long AtRiskBytes { get; set; } = 0;

        /// <summary>
        /// Size of the extents that cannot be read.
        /// </summary>
        public long UnavailableBytes { get; set; } = 0;

        /// <summary>
        /// Size of the extents that are lost.
        /// </summary>
        public long LostBytes { get; set; } = 0;

        /// <summary>
        /// Shards that wait to be removed from their storage nodes.
        /// </summary>
        public long PendingShardDeletes { get; set; } = 0;

        /// <summary>
        /// Shards found damaged and not repaired yet.
        /// </summary>
        public long CorruptShards { get; set; } = 0;
    }
}
