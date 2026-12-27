namespace Test.Shared
{
    using System;

    /// <summary>
    /// One step a <see cref="CounterJobHandler"/> ran.
    /// </summary>
    public sealed class CounterJobStep
    {
        #region Public-Members

        /// <summary>
        /// Job.
        /// </summary>
        public string JobId { get; }

        /// <summary>
        /// Step (the cursor it started from).
        /// </summary>
        public int Step { get; }

        /// <summary>
        /// Controller that ran it.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Lease epoch it ran under.
        /// </summary>
        public long Epoch { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="step">Step.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="epoch">Lease epoch.</param>
        public CounterJobStep(string jobId, int step, string nodeId, long epoch)
        {
            JobId = jobId ?? throw new ArgumentNullException(nameof(jobId));
            Step = step;
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            Epoch = epoch;
        }

        #endregion
    }
}
