namespace Test.Performance
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The outcome of one workload run against one target.
    /// </summary>
    public sealed class TargetRunResult
    {
        #region Public-Members

        /// <summary>Workload name.</summary>
        public string Workload { get; set; } = String.Empty;

        /// <summary>Target name.</summary>
        public string Target { get; set; } = String.Empty;

        /// <summary>Target mode.</summary>
        public string Mode { get; set; } = String.Empty;

        /// <summary>Run number, from one.</summary>
        public int Run { get; set; } = 1;

        /// <summary>Connections used by the workers.</summary>
        public int Connections { get; set; } = 0;

        /// <summary>Operations (or deliveries) completed in the measured window.</summary>
        public long Operations { get; set; } = 0;

        /// <summary>Errors in the measured window (error replies, failed requests, consumer errors).</summary>
        public long Errors { get; set; } = 0;

        /// <summary>Most recent error text, if any.</summary>
        public string? LastError { get; set; } = null;

        /// <summary>Measured window in seconds.</summary>
        public double DurationSeconds { get; set; } = 0;

        /// <summary>Throughput.</summary>
        public double OpsPerSecond
        {
            get
            {
                return DurationSeconds <= 0 ? 0 : Operations / DurationSeconds;
            }
        }

        /// <summary>Latency samples.</summary>
        public long Samples { get; set; } = 0;

        /// <summary>Median latency in milliseconds.</summary>
        public double P50Ms { get; set; } = 0;

        /// <summary>90th percentile latency in milliseconds.</summary>
        public double P90Ms { get; set; } = 0;

        /// <summary>99th percentile latency in milliseconds.</summary>
        public double P99Ms { get; set; } = 0;

        /// <summary>99.9th percentile latency in milliseconds.</summary>
        public double P999Ms { get; set; } = 0;

        /// <summary>Largest latency in milliseconds.</summary>
        public double MaxMs { get; set; } = 0;

        /// <summary>Bytes allocated in this process per operation (in-process targets; includes the load generator's own share).</summary>
        public double? AllocatedBytesPerOp { get; set; } = null;

        /// <summary>Gen 0 collections in the window (in-process targets).</summary>
        public int? Gen0 { get; set; } = null;

        /// <summary>Gen 1 collections in the window (in-process targets).</summary>
        public int? Gen1 { get; set; } = null;

        /// <summary>Gen 2 collections in the window (in-process targets).</summary>
        public int? Gen2 { get; set; } = null;

        /// <summary>Server-reported dataset memory (INFO used_memory) after the run, in bytes.</summary>
        public long? UsedMemoryBytes { get; set; } = null;

        /// <summary>Server process resident memory after the run, in bytes (INFO used_memory_rss, or this process).</summary>
        public long? RssBytes { get; set; } = null;

        /// <summary>Server CPU seconds used in the measured window (cgroup accounting), or null when not tracked.</summary>
        public double? ServerCpuSeconds { get; set; } = null;

        /// <summary>
        /// CPU seconds this process used in the measured window (client and in-process server together), or null for
        /// an external target. Read from the process, so it works where cgroup accounting is not available.
        /// </summary>
        public double? ProcessCpuSeconds { get; set; } = null;

        /// <summary>Process CPU microseconds per operation, from <see cref="ProcessCpuSeconds"/>.</summary>
        public double? ProcessCpuMicrosecondsPerOp
        {
            get
            {
                return ProcessCpuSeconds.HasValue && Operations > 0 ? ProcessCpuSeconds.Value * 1000000.0 / Operations : null;
            }
        }

        /// <summary>Average server cores busy in the measured window.</summary>
        public double? ServerCores
        {
            get
            {
                return ServerCpuSeconds.HasValue && DurationSeconds > 0 ? ServerCpuSeconds.Value / DurationSeconds : null;
            }
        }

        /// <summary>Server CPU seconds per million operations: the efficiency figure, independent of core count.</summary>
        public double? CpuSecondsPerMillionOps
        {
            get
            {
                return ServerCpuSeconds.HasValue && Operations > 0 ? ServerCpuSeconds.Value * 1000000.0 / Operations : null;
            }
        }

        /// <summary>Server container memory charge (cgroup memory.current) after the run, in bytes.</summary>
        public long? ServerMemoryBytes { get; set; } = null;

        /// <summary>Open-loop target rate in calls per second, or zero for closed loop.</summary>
        public double OfferedRate { get; set; } = 0;

        /// <summary>Seconds spent loading the dataset.</summary>
        public double SetupSeconds { get; set; } = 0;

        /// <summary>Correctness check failure, or null when it passed or there was none.</summary>
        public string? VerifyFailure { get; set; } = null;

        /// <summary>Workload-defined figures.</summary>
        public Dictionary<string, double> Metrics { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a result.
        /// </summary>
        public TargetRunResult()
        {
        }

        #endregion
    }
}
