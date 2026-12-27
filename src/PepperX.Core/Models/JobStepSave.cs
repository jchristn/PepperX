namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Nodes;

    /// <summary>
    /// What a controller writes to a job it holds after a step (archive/FILE_PROTOCOLS_PLAN.md F27): the cursor, progress, and payload,
    /// fenced by the lease epoch it claimed. Renews the lease.
    /// </summary>
    public class JobStepSave
    {
        /// <summary>
        /// Job.
        /// </summary>
        public string JobId { get; set; } = String.Empty;

        /// <summary>
        /// The controller that holds it.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// The lease epoch of its claim.
        /// </summary>
        public long LeaseEpoch { get; set; } = 0;

        /// <summary>
        /// Seconds the renewed lease lasts.
        /// </summary>
        public int LeaseSeconds { get; set; } = 30;

        /// <summary>
        /// Whether <see cref="Cursor"/> replaces the saved cursor (null clears it).
        /// </summary>
        public bool SetCursor { get; set; } = false;

        /// <summary>
        /// The new cursor.
        /// </summary>
        public byte[]? Cursor { get; set; } = null;

        /// <summary>
        /// Units done in the step.
        /// </summary>
        public long UnitsDone { get; set; } = 0;

        /// <summary>
        /// Units in all, when the step learned it.
        /// </summary>
        public long? UnitsTotal { get; set; } = null;

        /// <summary>
        /// Bytes done in the step.
        /// </summary>
        public long BytesDone { get; set; } = 0;

        /// <summary>
        /// Bytes in all, when the step learned it.
        /// </summary>
        public long? BytesTotal { get; set; } = null;

        /// <summary>
        /// A new payload, or null to keep it.
        /// </summary>
        public JsonObject? Payload { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobStepSave()
        {
        }
    }
}
