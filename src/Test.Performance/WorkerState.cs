namespace Test.Performance
{
    using System;

    /// <summary>
    /// Per-worker state handed to a workload's operation: its connection, random source, and iteration count.
    /// </summary>
    public sealed class WorkerState
    {
        #region Public-Members

        /// <summary>Worker index, from zero.</summary>
        public int Index { get; set; } = 0;

        /// <summary>The worker's RESP connection, or null for REST-only workloads.</summary>
        public RespBenchConnection? Connection { get; set; } = null;

        /// <summary>Random source owned by this worker.</summary>
        public Random Random { get; set; } = new Random(1);

        /// <summary>Calls made so far by this worker.</summary>
        public long Iteration { get; set; } = 0;

        /// <summary>Error replies or failed requests counted by the operation itself.</summary>
        public long Errors { get; set; } = 0;

        /// <summary>Scratch buffer for operations that send binary values.</summary>
        public byte[] Scratch { get; set; } = new byte[4096];

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate worker state.
        /// </summary>
        public WorkerState()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A uniformly distributed id in [0, count).
        /// </summary>
        /// <param name="count">Upper bound.</param>
        /// <returns>Id.</returns>
        public long Uniform(long count)
        {
            return Random.NextInt64(Math.Max(1, count));
        }

        /// <summary>
        /// A skewed id in [0, count): low ids are much more likely (u cubed), a stand-in for a Zipfian cache key.
        /// </summary>
        /// <param name="count">Upper bound.</param>
        /// <returns>Id.</returns>
        public long Skewed(long count)
        {
            double u = Random.NextDouble();
            long id = (long)(count * u * u * u);
            return Math.Min(id, Math.Max(0, count - 1));
        }

        #endregion
    }
}
