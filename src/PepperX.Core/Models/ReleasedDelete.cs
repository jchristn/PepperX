namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A backup or snapshot that was deleted: the extents it alone kept, and the job that frees them.
    /// </summary>
    public sealed class ReleasedDelete
    {
        #region Public-Members

        /// <summary>
        /// Extents to reclaim. The job finds them again by their state if the controller dies.
        /// </summary>
        public IReadOnlyList<Extent> Released { get; }

        /// <summary>
        /// The clean-up job, or null when the store cannot create it with the delete (Memory mode).
        /// </summary>
        public JobCreateResult? Job { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="released">Extents to reclaim.</param>
        /// <param name="job">The clean-up job, or null.</param>
        public ReleasedDelete(IReadOnlyList<Extent> released, JobCreateResult? job)
        {
            Released = released ?? throw new ArgumentNullException(nameof(released));
            Job = job;
        }

        #endregion
    }
}
