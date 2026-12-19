namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// Work that controllers share out among them to keep the data safe.
    /// </summary>
    public class StorageJob
    {
        /// <summary>
        /// Identifier, prefix job_.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The job that this one is a part of.
        /// </summary>
        public string? ParentJobId { get; set; } = null;

        /// <summary>
        /// What it does.
        /// </summary>
        public StorageJobKindEnum Kind { get; set; } = StorageJobKindEnum.Repair;

        /// <summary>
        /// Why it exists.
        /// </summary>
        public StorageJobReasonEnum Reason { get; set; } = StorageJobReasonEnum.OperatorRequest;

        /// <summary>
        /// State.
        /// </summary>
        public StorageJobStateEnum State { get; set; } = StorageJobStateEnum.Queued;

        /// <summary>
        /// Work with a lower number goes first. For a repair, the shards that the extent can still lose.
        /// </summary>
        public int Priority { get; set; } = 0;

        /// <summary>
        /// The storage node that it is about.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// The volume that it is about.
        /// </summary>
        public string? VolumeId { get; set; } = null;

        /// <summary>
        /// The container that it is about.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// The policy that it applies.
        /// </summary>
        public string? PolicyId { get; set; } = null;

        /// <summary>
        /// The plan that it executes.
        /// </summary>
        public string? RebalancePlanId { get; set; } = null;

        /// <summary>
        /// The extent that it is about.
        /// </summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>
        /// The controller that works on it, or last did.
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// Extents to handle.
        /// </summary>
        public long TotalExtents { get; set; } = 0;

        /// <summary>
        /// Extents done.
        /// </summary>
        public long CompletedExtents { get; set; } = 0;

        /// <summary>
        /// Extents given up.
        /// </summary>
        public long FailedExtents { get; set; } = 0;

        /// <summary>
        /// Bytes to handle.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes done.
        /// </summary>
        public long CompletedBytes { get; set; } = 0;

        /// <summary>
        /// Share that is done, 0 to 100.
        /// </summary>
        public double Progress { get; set; } = 0;

        /// <summary>
        /// Times that it was tried.
        /// </summary>
        public int Attempts { get; set; } = 0;

        /// <summary>
        /// Why it failed, or why it waits.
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
        /// When it is tried again.
        /// </summary>
        public DateTime? NextAttemptUtc { get; set; } = null;

        /// <summary>
        /// When it was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When a controller first took it.
        /// </summary>
        public DateTime? StartedUtc { get; set; } = null;

        /// <summary>
        /// When it ended.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// When it last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
