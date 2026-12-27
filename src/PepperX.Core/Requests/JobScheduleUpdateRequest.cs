namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Change a schedule (archive/FILE_PROTOCOLS_PLAN.md F27). Fields left null keep their values; <c>Reset</c> returns the schedule to
    /// the defaults its settings give.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class JobScheduleUpdateRequest
    {
        /// <summary>
        /// Whether it fires.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Seconds between runs, 1 to 2592000 (30 days). Clears a cron expression.
        /// </summary>
        public int? IntervalSeconds { get; set; } = null;

        /// <summary>
        /// A five-field cron expression in UTC. Clears an interval.
        /// </summary>
        public string? Cron { get; set; } = null;

        /// <summary>
        /// Return to the defaults (other fields must be null).
        /// </summary>
        public bool Reset { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobScheduleUpdateRequest()
        {
        }
    }
}
