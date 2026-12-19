namespace PepperX.Core.Models
{
    using PepperX.Core.Enums;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Which storage jobs to list. Null filters match everything.
    /// </summary>
    public class StorageJobQuery
    {
        /// <summary>
        /// Page, order, and creation times.
        /// </summary>
        public EnumerationQuery Page { get; set; } = new EnumerationQuery();

        /// <summary>
        /// Kind of the work.
        /// </summary>
        public StorageJobKindEnum? Kind { get; set; } = null;

        /// <summary>
        /// State.
        /// </summary>
        public StorageJobStateEnum? State { get; set; } = null;

        /// <summary>
        /// Storage node that the work is about.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// Name of the container that the work is about.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// List the single extents of this job. Null: jobs that belong to no other job.
        /// </summary>
        public string? ParentJobId { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StorageJobQuery()
        {
        }
    }
}
