namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A storage job as the database has it, with what only controllers need.
    /// </summary>
    public class StorageJobRow
    {
        /// <summary>
        /// What clients see.
        /// </summary>
        public StorageJob Job { get; set; } = new StorageJob();

        /// <summary>
        /// Container whose extents are protected anew. Null: not only one container.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// A purge takes only files that were last written before this time.
        /// </summary>
        public DateTime? OlderThanUtc { get; set; } = null;

        /// <summary>
        /// Last extent that was looked at while the work was planned. Null: not started.
        /// </summary>
        public string? PlanAfter { get; set; } = null;

        /// <summary>
        /// Whether every extent of the job is known.
        /// </summary>
        public bool IsPlanned { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StorageJobRow()
        {
        }
    }
}
