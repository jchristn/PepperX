namespace PepperX.StorageNode.Core.Models
{
    using System;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// A shard that a scrub or a read found damaged or gone. It is reported until a controller acknowledges it.
    /// </summary>
    public class ShardFinding
    {
        /// <summary>
        /// Identifier.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// What is wrong.
        /// </summary>
        public FindingKindEnum Kind { get; set; } = FindingKindEnum.Corrupt;

        /// <summary>
        /// Extent.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Shard index.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Shard generation.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// Volume.
        /// </summary>
        public string VolumeId { get; set; } = String.Empty;

        /// <summary>
        /// What was found, for people.
        /// </summary>
        public string Detail { get; set; } = String.Empty;

        /// <summary>
        /// When it was found, in UTC.
        /// </summary>
        public DateTime FoundUtc { get; set; } = DateTime.UtcNow;
    }
}
