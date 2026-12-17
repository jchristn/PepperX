namespace Test.Performance
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The results of one round of the script benchmark: one launch of the servers of one group of arms.
    /// </summary>
    public sealed class ScriptBenchRound
    {
        #region Public-Members

        /// <summary>Group of arms, such as <c>memory-regression</c>.</summary>
        public string Group { get; set; } = String.Empty;

        /// <summary>Round, from 1.</summary>
        public int Round { get; set; } = 1;

        /// <summary>When the round started, ISO 8601, UTC.</summary>
        public string StartedUtc { get; set; } = String.Empty;

        /// <summary>Worker connections of workloads that do not set their own number.</summary>
        public int Connections { get; set; } = 0;

        /// <summary>Warmup before each measurement, in seconds.</summary>
        public int WarmupSeconds { get; set; } = 0;

        /// <summary>Length of each measurement, in seconds.</summary>
        public int DurationSeconds { get; set; } = 0;

        /// <summary>Dataset scale.</summary>
        public double Scale { get; set; } = 1.0;

        /// <summary>What the servers said about themselves.</summary>
        public Dictionary<string, object> Environment { get; set; } = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>One entry per workload and arm, in the order in which they ran.</summary>
        public List<TargetRunResult> Runs { get; set; } = new List<TargetRunResult>();

        /// <summary>Round trips to PostgreSQL per call; only in the group <c>durable-roundtrips</c>.</summary>
        public List<ScriptRoundTripRow> RoundTrips { get; set; } = new List<ScriptRoundTripRow>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ScriptBenchRound()
        {
        }

        #endregion
    }
}
