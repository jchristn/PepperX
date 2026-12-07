namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Capacity read now (M25.6). Mode-specific fields are null in the other mode.
    /// </summary>
    public class AnalyticsCapacityNow
    {
        #region Public-Members

        /// <summary>
        /// Extent volume size (Durable).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? DiskTotalBytes { get; set; } = null;

        /// <summary>
        /// Extent volume free bytes (Durable).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? DiskFreeBytes { get; set; } = null;

        /// <summary>
        /// Database size (Durable).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? DatabaseBytes { get; set; } = null;

        /// <summary>
        /// <c>MaxMemoryBytes</c> (Memory; 0 for unbounded).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? MemoryLimitBytes { get; set; } = null;

        /// <summary>
        /// Accounted bytes (Memory).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? MemoryUsedBytes { get; set; } = null;

        /// <summary>
        /// Logical bytes stored.
        /// </summary>
        public long LogicalBytes { get; set; } = 0;

        /// <summary>
        /// Containers.
        /// </summary>
        public long ContainerCount { get; set; } = 0;

        /// <summary>
        /// Objects (keys in Memory mode).
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsCapacityNow()
        {
        }

        #endregion
    }
}
