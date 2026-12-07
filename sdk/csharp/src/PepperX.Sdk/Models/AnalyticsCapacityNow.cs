namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Capacity read at the moment of the request. Mode-specific fields are null in the other mode.
    /// </summary>
    public class AnalyticsCapacityNow
    {
        #region Public-Members

        /// <summary>Size of this node's extent volume (Durable).</summary>
        public long? DiskTotalBytes { get; set; } = null;

        /// <summary>Free space on this node's extent volume (Durable).</summary>
        public long? DiskFreeBytes { get; set; } = null;

        /// <summary>Size of the PostgreSQL database (Durable).</summary>
        public long? DatabaseBytes { get; set; } = null;

        /// <summary>The memory limit (Memory).</summary>
        public long? MemoryLimitBytes { get; set; } = null;

        /// <summary>Memory accounted to data (Memory).</summary>
        public long? MemoryUsedBytes { get; set; } = null;

        /// <summary>Logical bytes stored across containers.</summary>
        public long LogicalBytes { get; set; } = 0;

        /// <summary>Containers.</summary>
        public long ContainerCount { get; set; } = 0;

        /// <summary>Objects (keys).</summary>
        public long ObjectCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsCapacityNow()
        {
        }

        #endregion
    }
}
