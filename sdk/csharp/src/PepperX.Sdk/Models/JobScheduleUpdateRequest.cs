namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A change to a job schedule. Fields left null keep their values. Give at least one field; <see cref="IntervalSeconds"/>
    /// and <see cref="Cron"/> not both; <see cref="Reset"/> alone.
    /// </summary>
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
        /// A five-field cron expression in UTC (minute, hour, day of month, month, day of week). Clears an interval.
        /// </summary>
        public string? Cron { get; set; } = null;

        /// <summary>
        /// Return the schedule to the defaults its settings give (the other fields must be null).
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
