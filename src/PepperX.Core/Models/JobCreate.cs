namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Nodes;

    /// <summary>
    /// What a new job is (FILE_PROTOCOLS_PLAN.md F27). With a purpose key, a create while an open job of the kind has the same key
    /// returns that job instead.
    /// </summary>
    public class JobCreate
    {
        /// <summary>
        /// Kind (required).
        /// </summary>
        public string Kind { get; set; } = String.Empty;

        /// <summary>
        /// What the job is for, unique among the open jobs of its kind, or null.
        /// </summary>
        public string? PurposeKey { get; set; } = null;

        /// <summary>
        /// Work with a lower number goes first.
        /// </summary>
        public int Priority { get; set; } = 100;

        /// <summary>
        /// The job that this one is a part of.
        /// </summary>
        public string? ParentJobId { get; set; } = null;

        /// <summary>
        /// The schedule whose run this is.
        /// </summary>
        public string? ScheduleId { get; set; } = null;

        /// <summary>
        /// Tenant scope.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Container scope.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Object scope.
        /// </summary>
        public long? ObjectId { get; set; } = null;

        /// <summary>
        /// Node scope.
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// The kind's parameters.
        /// </summary>
        public JsonObject? Payload { get; set; } = null;

        /// <summary>
        /// What its units count.
        /// </summary>
        public string? Unit { get; set; } = null;

        /// <summary>
        /// Units in all, when known.
        /// </summary>
        public long UnitsTotal { get; set; } = 0;

        /// <summary>
        /// Bytes in all, when known.
        /// </summary>
        public long BytesTotal { get; set; } = 0;

        /// <summary>
        /// The job does not run before this time (null: at once).
        /// </summary>
        public DateTime? NotBeforeUtc { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobCreate()
        {
        }
    }
}
