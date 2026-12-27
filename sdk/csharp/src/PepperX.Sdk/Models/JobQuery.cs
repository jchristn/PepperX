namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which jobs to list. Null filters match everything. Without <see cref="ParentJobId"/>, only jobs that are not a part
    /// of another are listed.
    /// </summary>
    public class JobQuery : EnumerationQuery
    {
        /// <summary>
        /// Only jobs of this kind (for example <c>Backup</c>, <c>Clone</c>, <c>ContainerDelete</c>, <c>Rename</c>, <c>Repair</c>).
        /// </summary>
        public string? Kind { get; set; } = null;

        /// <summary>
        /// Only jobs in this state.
        /// </summary>
        public JobStateEnum? State { get; set; } = null;

        /// <summary>
        /// Only jobs about this container (its name).
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Only jobs of this tenant.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Only the parts of this job.
        /// </summary>
        public string? ParentJobId { get; set; } = null;

        /// <summary>
        /// Only the runs of this schedule (prefix <c>jsc_</c>).
        /// </summary>
        public string? ScheduleId { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobQuery()
        {
        }
    }
}
