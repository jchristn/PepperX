namespace PepperX.Core.Jobs
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// What a handler's step knows (FILE_PROTOCOLS_PLAN.md F27): the job as of its last save, the controller that holds it, and
    /// the epoch of its claim (a handler that writes the job itself, in the transaction of its batch, fences that write with it).
    /// </summary>
    public sealed class JobStepContext
    {
        #region Public-Members

        /// <summary>
        /// The job as of its last save (cursor, progress, payload).
        /// </summary>
        public Job Job { get; }

        /// <summary>
        /// The saved cursor, decoded, or null at the start.
        /// </summary>
        public byte[]? Cursor { get; }

        /// <summary>
        /// The controller that holds the job.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Epoch of the claim.
        /// </summary>
        public long LeaseEpoch { get; }

        /// <summary>
        /// Seconds a renewal of the lease lasts.
        /// </summary>
        public int LeaseSeconds { get; }

        /// <summary>
        /// A batch size that overrides the kind's setting for this step (tests and tools), or 0.
        /// </summary>
        public int BatchSize { get; }

        /// <summary>
        /// Steps this controller has run of the job since it claimed it.
        /// </summary>
        public int Step { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="job">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        /// <param name="leaseSeconds">Lease length.</param>
        /// <param name="batchSize">Batch size override, or 0.</param>
        /// <param name="step">Steps run since the claim.</param>
        public JobStepContext(Job job, string nodeId, long leaseEpoch, int leaseSeconds, int batchSize, int step)
        {
            Job = job ?? throw new ArgumentNullException(nameof(job));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            LeaseEpoch = leaseEpoch;
            LeaseSeconds = leaseSeconds;
            BatchSize = batchSize;
            Step = step;
            Cursor = String.IsNullOrEmpty(job.Cursor) ? null : Convert.FromBase64String(job.Cursor);
        }

        #endregion
    }
}
