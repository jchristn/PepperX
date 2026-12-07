namespace Test.Performance
{
    using System;
    using System.Diagnostics;

    /// <summary>
    /// A log-linear latency histogram with 1% resolution from 0.1 microseconds to about 100 seconds. Recording
    /// never allocates; each worker owns one and they are merged at the end. Not thread-safe.
    /// </summary>
    public sealed class LatencyHistogram
    {
        #region Public-Members

        /// <summary>Number of recorded samples.</summary>
        public long Count { get; private set; } = 0;

        /// <summary>Largest recorded latency in milliseconds.</summary>
        public double MaxMs { get; private set; } = 0;

        /// <summary>Sum of recorded latencies in milliseconds.</summary>
        public double TotalMs { get; private set; } = 0;

        #endregion

        #region Private-Members

        private static readonly double _LogBase = Math.Log(1.01);
        private static readonly double _TicksPerTenthMicrosecond = Stopwatch.Frequency / 10000000.0;
        private readonly long[] _Buckets = new long[2200];

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty histogram.
        /// </summary>
        public LatencyHistogram()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record the latency between two <see cref="Stopwatch.GetTimestamp"/> values.
        /// </summary>
        /// <param name="startTimestamp">Start.</param>
        /// <param name="endTimestamp">End.</param>
        public void RecordTicks(long startTimestamp, long endTimestamp)
        {
            double tenths = (endTimestamp - startTimestamp) / _TicksPerTenthMicrosecond;
            Record(tenths / 10000.0);
        }

        /// <summary>
        /// Record a latency in milliseconds.
        /// </summary>
        /// <param name="milliseconds">Latency.</param>
        public void Record(double milliseconds)
        {
            if (milliseconds < 0) milliseconds = 0;
            double tenths = milliseconds * 10000.0;
            int index = tenths <= 1 ? 0 : (int)Math.Ceiling(Math.Log(tenths) / _LogBase);
            if (index >= _Buckets.Length) index = _Buckets.Length - 1;
            _Buckets[index]++;
            Count++;
            TotalMs += milliseconds;
            if (milliseconds > MaxMs) MaxMs = milliseconds;
        }

        /// <summary>
        /// Add another histogram's samples to this one.
        /// </summary>
        /// <param name="other">Other histogram.</param>
        public void Merge(LatencyHistogram other)
        {
            if (other == null) return;
            for (int i = 0; i < _Buckets.Length; i++) _Buckets[i] += other._Buckets[i];
            Count += other.Count;
            TotalMs += other.TotalMs;
            if (other.MaxMs > MaxMs) MaxMs = other.MaxMs;
        }

        /// <summary>
        /// Latency at a percentile (upper edge of the bucket), in milliseconds.
        /// </summary>
        /// <param name="percentile">Percentile from 0 to 100.</param>
        /// <returns>Latency in milliseconds, or zero with no samples.</returns>
        public double Percentile(double percentile)
        {
            if (Count == 0) return 0;
            long rank = (long)Math.Ceiling(percentile / 100.0 * Count);
            if (rank < 1) rank = 1;
            long seen = 0;
            for (int i = 0; i < _Buckets.Length; i++)
            {
                seen += _Buckets[i];
                if (seen >= rank) return Math.Min(Math.Pow(1.01, i) / 10000.0, MaxMs);
            }
            return MaxMs;
        }

        /// <summary>
        /// Mean latency in milliseconds.
        /// </summary>
        /// <returns>Mean, or zero with no samples.</returns>
        public double Mean()
        {
            return Count == 0 ? 0 : TotalMs / Count;
        }

        #endregion
    }
}
