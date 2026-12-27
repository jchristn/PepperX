namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Filters for a list of jobs (archive/FILE_PROTOCOLS_PLAN.md F27). Ordering is by creation time (CreatedDescending by default);
    /// paging by <c>MaxResults</c> and <c>ContinuationToken</c>.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class JobQuery : EnumerationQuery
    {
        /// <summary>
        /// Only jobs of this kind.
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
        /// Only the parts of this job. Without it, only jobs that are not a part of another are listed.
        /// </summary>
        public string? ParentJobId { get; set; } = null;

        /// <summary>
        /// Only the runs of this schedule.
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
