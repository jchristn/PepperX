namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A schedule as the code that owns it defines it (archive/FILE_PROTOCOLS_PLAN.md F27): its defaults, which an operator's changes
    /// override.
    /// </summary>
    public class JobScheduleDefinition
    {
        /// <summary>
        /// Name, unique.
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
        /// Default seconds between runs (null when a default cron expression is given).
        /// </summary>
        public int? IntervalSeconds { get; set; } = null;

        /// <summary>
        /// Default cron expression.
        /// </summary>
        public string? Cron { get; set; } = null;

        /// <summary>
        /// Whether it fires by default.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// The payload each run gets.
        /// </summary>
        public JsonObject? Payload { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobScheduleDefinition()
        {
        }
    }
}
