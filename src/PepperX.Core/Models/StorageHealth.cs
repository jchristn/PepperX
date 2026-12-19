namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Whether the data is safe, and the numbers behind the answer.
    /// </summary>
    public class StorageHealth
    {
        /// <summary>
        /// The answer.
        /// </summary>
        public StorageHealthStatusEnum Status { get; set; } = StorageHealthStatusEnum.Healthy;

        /// <summary>
        /// The answer in words.
        /// </summary>
        public string Summary { get; set; } = String.Empty;

        /// <summary>
        /// Mode of the cluster.
        /// </summary>
        public ServerModeEnum Mode { get; set; } = ServerModeEnum.Durable;

        /// <summary>
        /// When the numbers were counted.
        /// </summary>
        public DateTime ComputedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Storage nodes by state.
        /// </summary>
        public StorageHealthNodes StorageNodes { get; set; } = new StorageHealthNodes();

        /// <summary>
        /// Extents by how safe they are.
        /// </summary>
        public StorageHealthExtents Extents { get; set; } = new StorageHealthExtents();

        /// <summary>
        /// What is being rebuilt.
        /// </summary>
        public StorageHealthRepair Repair { get; set; } = new StorageHealthRepair();

        /// <summary>
        /// How far the search for damage is.
        /// </summary>
        public StorageHealthScrub Scrub { get; set; } = new StorageHealthScrub();

        /// <summary>
        /// Files that no database row names.
        /// </summary>
        public long OrphanShards { get; set; } = 0;

        /// <summary>
        /// Their size.
        /// </summary>
        public long OrphanBytes { get; set; } = 0;

        /// <summary>
        /// Space.
        /// </summary>
        public StorageHealthCapacity Capacity { get; set; } = new StorageHealthCapacity();
    }
}
