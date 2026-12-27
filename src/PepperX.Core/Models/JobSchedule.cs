namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Nodes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Recurring work (archive/FILE_PROTOCOLS_PLAN.md F27): a schedule enqueues an ordinary job of its kind every interval (or at each
    /// time its cron expression names), once for the whole cluster, and keeps the outcome of its last run.
    /// </summary>
    public class JobSchedule
    {
        /// <summary>
        /// Identifier, prefix jsc_.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Name, unique (for example <c>expiry-sweep</c>).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The kind of job each run is.
        /// </summary>
        public string Kind { get; set; } = String.Empty;

        /// <summary>
        /// What the schedule does.
        /// </summary>
        public string Description { get; set; } = String.Empty;

        /// <summary>
        /// Whether it fires.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Seconds between runs (measured from when the last run was enqueued); null when a cron expression sets the times.
        /// </summary>
        public int? IntervalSeconds { get; set; } = null;

        /// <summary>
        /// A five-field cron expression in UTC (minute, hour, day of month, month, day of week), or null.
        /// </summary>
        public string? Cron { get; set; } = null;

        /// <summary>
        /// Whether an operator changed the interval, cron expression, or enabled flag from the defaults its settings give (a
        /// changed schedule keeps the operator's values across restarts).
        /// </summary>
        public bool Overridden { get; set; } = false;

        /// <summary>
        /// The payload each run gets.
        /// </summary>
        public JsonObject? Payload { get; set; } = null;

        /// <summary>
        /// When it fires next.
        /// </summary>
        public DateTime NextRunUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When it last fired.
        /// </summary>
        public DateTime? LastRunUtc { get; set; } = null;

        /// <summary>
        /// The job its last firing enqueued.
        /// </summary>
        public string? LastJobId { get; set; } = null;

        /// <summary>
        /// How its last finished run ended (Completed, Failed, or Cancelled), or null when none has finished.
        /// </summary>
        public JobStateEnum? LastResult { get; set; } = null;

        /// <summary>
        /// The error of its last run that failed.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// When its last run finished.
        /// </summary>
        public DateTime? LastCompletedUtc { get; set; } = null;

        /// <summary>
        /// Times it fired.
        /// </summary>
        public long Runs { get; set; } = 0;

        /// <summary>
        /// Runs that failed.
        /// </summary>
        public long Failures { get; set; } = 0;

        /// <summary>
        /// Times it was due while its last run was still open (the run is not enqueued twice).
        /// </summary>
        public long Skipped { get; set; } = 0;

        /// <summary>
        /// Created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobSchedule()
        {
        }

        /// <summary>
        /// A member-wise copy (the payload is shared).
        /// </summary>
        /// <returns>Copy.</returns>
        public JobSchedule CloneShallow()
        {
            return (JobSchedule)MemberwiseClone();
        }
    }
}
