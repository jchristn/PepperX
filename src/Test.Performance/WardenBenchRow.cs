namespace Test.Performance
{
    /// <summary>
    /// One measured workload on one arm of the Warden benchmark.
    /// </summary>
    public sealed class WardenBenchRow
    {
        /// <summary>Arm name.</summary>
        public string Arm { get; set; } = "";

        /// <summary>Workload name.</summary>
        public string Workload { get; set; } = "";

        /// <summary>Run number, from 1.</summary>
        public int Run { get; set; } = 1;

        /// <summary>Concurrent workers.</summary>
        public int Workers { get; set; } = 1;

        /// <summary>Operations completed in the measured window (commands, for pipelined RESP).</summary>
        public long Operations { get; set; } = 0;

        /// <summary>Failed operations in the measured window.</summary>
        public long Errors { get; set; } = 0;

        /// <summary>First error message seen, if any.</summary>
        public string? FirstError { get; set; } = null;

        /// <summary>Measured seconds.</summary>
        public double Seconds { get; set; } = 0;

        /// <summary>Operations per second.</summary>
        public double OpsPerSecond { get; set; } = 0;

        /// <summary>Median latency of one call (one batch, for pipelined RESP), in milliseconds.</summary>
        public double P50Ms { get; set; } = 0;

        /// <summary>99th percentile latency of one call, in milliseconds.</summary>
        public double P99Ms { get; set; } = 0;

        /// <summary>Mean latency of one call, in milliseconds.</summary>
        public double MeanMs { get; set; } = 0;

        /// <summary>Throughput in MiB/s, for the large-object workloads; zero otherwise.</summary>
        public double MiBPerSecond { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenBenchRow()
        {
        }
    }
}
