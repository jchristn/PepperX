namespace Test.Performance
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One measured run of one S3 benchmark workload on one arm (S3_IMPROVEMENTS_PLAN.md S27).
    /// </summary>
    public sealed class S3BenchRow
    {
        #region Public-Members

        /// <summary>Arm name.</summary>
        public string Arm { get; set; } = "";

        /// <summary>Workload name.</summary>
        public string Workload { get; set; } = "";

        /// <summary>Run number, from 1.</summary>
        public int Run { get; set; } = 1;

        /// <summary>Closed-loop workers (1 for the large-object workloads).</summary>
        public int Workers { get; set; } = 1;

        /// <summary>Successful operations measured.</summary>
        public long Operations { get; set; } = 0;

        /// <summary>Failed operations.</summary>
        public long Errors { get; set; } = 0;

        /// <summary>The first failure, if any.</summary>
        public string? FirstError { get; set; } = null;

        /// <summary>Measured seconds (the sum of the timed operations for the large-object workloads).</summary>
        public double Seconds { get; set; } = 0;

        /// <summary>Operations per second.</summary>
        public double OpsPerSecond { get; set; } = 0;

        /// <summary>Payload MiB per second, for the large-object workloads; 0 otherwise.</summary>
        public double MiBPerSecond { get; set; } = 0;

        /// <summary>Median latency in milliseconds.</summary>
        public double P50Ms { get; set; } = 0;

        /// <summary>99th percentile latency in milliseconds.</summary>
        public double P99Ms { get; set; } = 0;

        /// <summary>Mean latency in milliseconds.</summary>
        public double MeanMs { get; set; } = 0;

        /// <summary>
        /// Per watched process (<c>pid=</c> on the arm, by label): the peak working set during the timed operation
        /// minus the working set just before it, in MiB.
        /// </summary>
        public Dictionary<string, double> PeakRssDeltaMiB { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

        /// <summary>Per watched process: the working set just before the timed operation, in MiB.</summary>
        public Dictionary<string, double> RssBeforeMiB { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

        /// <summary>Workload-specific extra figures, for example <c>CompleteMs</c> for multipart uploads.</summary>
        public Dictionary<string, double> Extra { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public S3BenchRow()
        {
        }

        #endregion
    }
}
