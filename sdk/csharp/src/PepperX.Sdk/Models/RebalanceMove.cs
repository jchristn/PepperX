namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// One shard that a rebalance plan moves.
    /// </summary>
    public class RebalanceMove
    {
        /// <summary>
        /// Identifier, prefix rbm_.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The plan.
        /// </summary>
        public string PlanId { get; set; } = String.Empty;

        /// <summary>
        /// The extent.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Index of the shard.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Where it is.
        /// </summary>
        public string SourceVolumeId { get; set; } = String.Empty;

        /// <summary>
        /// Where it goes.
        /// </summary>
        public string DestinationVolumeId { get; set; } = String.Empty;

        /// <summary>
        /// Size of the shard.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// State.
        /// </summary>
        public RebalanceMoveStateEnum State { get; set; } = RebalanceMoveStateEnum.Pending;

        /// <summary>
        /// Why it failed.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Why it failed, as a code: PolicyUnsatisfiable, InsufficientStorage, SourceUnavailable, ExtentCorrupt, InternalError, or the error that a storage node gave.
        /// </summary>
        public string? ErrorCode { get; set; } = null;

        /// <summary>
        /// Numbers that belong to the code: PolicyName, FailureDomainLevel, RequiredDomains, AvailableDomains.
        /// </summary>
        public Dictionary<string, JsonElement>? ErrorContext { get; set; } = null;

        /// <summary>
        /// When it was planned.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When it last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
