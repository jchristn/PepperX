namespace Test.Performance
{
    using System;

    /// <summary>
    /// One soak interval: throughput, errors, latency, and memory at its end.
    /// </summary>
    public sealed class SoakSample
    {
        #region Public-Members

        /// <summary>Minutes since the soak started, at the end of the interval.</summary>
        public double Minute { get; set; } = 0;

        /// <summary>Operations per second in the interval.</summary>
        public double OpsPerSecond { get; set; } = 0;

        /// <summary>Errors in the interval.</summary>
        public long Errors { get; set; } = 0;

        /// <summary>Median latency in the interval, milliseconds.</summary>
        public double P50Ms { get; set; } = 0;

        /// <summary>99th percentile latency in the interval, milliseconds.</summary>
        public double P99Ms { get; set; } = 0;

        /// <summary>99.9th percentile latency in the interval, milliseconds.</summary>
        public double P999Ms { get; set; } = 0;

        /// <summary>Server-reported used memory (INFO used_memory), bytes.</summary>
        public long UsedMemoryBytes { get; set; } = 0;

        /// <summary>Process working set, bytes.</summary>
        public long RssBytes { get; set; } = 0;

        /// <summary>Managed heap size after the interval, bytes.</summary>
        public long HeapBytes { get; set; } = 0;

        /// <summary>Memory the GC has committed (heap plus free space it holds), bytes.</summary>
        public long CommittedBytes { get; set; } = 0;

        /// <summary>Keys evicted so far (Memory mode).</summary>
        public long EvictedKeys { get; set; } = 0;

        /// <summary>Keys in database 0.</summary>
        public long Keys { get; set; } = 0;

        /// <summary>Durable: snapshot lag in seconds on the first node (the oldest waiting value).</summary>
        public double? SnapshotLagSeconds { get; set; } = null;

        /// <summary>Durable: largest snapshot lag since start in seconds, over both nodes.</summary>
        public double? SnapshotMaxLagSeconds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a sample.
        /// </summary>
        public SoakSample()
        {
        }

        #endregion
    }
}
