namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Everything about a time series except its samples: options, labels, rules, the source key of a compaction
    /// destination, and the counters RedisTimeSeries keeps on the series (<c>totalSamples</c>, <c>lastTimestamp</c>,
    /// <c>lastValue</c>). The reference operations read and update it; the engine persists it
    /// (<see cref="ITimeSeriesKeyspace.SaveAsync"/>). Durable maps it to <c>ts_meta</c>, <c>ts_labels</c>, and
    /// <c>ts_rules</c>. Not thread safe.
    /// </summary>
    public sealed class TimeSeriesMeta
    {
        #region Public-Members

        /// <summary>
        /// Default chunk size in bytes.
        /// </summary>
        public const long DefaultChunkSizeBytes = 4096;

        /// <summary>
        /// Retention in milliseconds; 0 keeps everything.
        /// </summary>
        public long RetentionMs { get; set; } = 0;

        /// <summary>
        /// Chunk size in bytes (multiple of 8 in [48, 1048576]).
        /// </summary>
        public long ChunkSizeBytes { get; set; } = DefaultChunkSizeBytes;

        /// <summary>
        /// Whether chunks are uncompressed (<c>ENCODING UNCOMPRESSED</c>).
        /// </summary>
        public bool Uncompressed { get; set; } = false;

        /// <summary>
        /// Duplicate policy, or null for none (the module default, <c>BLOCK</c>, applies; <c>TS.INFO</c> replies null).
        /// </summary>
        public TimeSeriesDuplicatePolicyEnum? DuplicatePolicy { get; set; } = null;

        /// <summary>
        /// <c>IGNORE</c> maximum time difference in milliseconds.
        /// </summary>
        public long IgnoreMaxTimeDiff { get; set; } = 0;

        /// <summary>
        /// <c>IGNORE</c> maximum value difference.
        /// </summary>
        public double IgnoreMaxValDiff { get; set; } = 0;

        /// <summary>
        /// Labels in the order given.
        /// </summary>
        public List<TimeSeriesLabel> Labels { get; set; } = new List<TimeSeriesLabel>();

        /// <summary>
        /// Compaction rules of this series as a source, in creation order.
        /// </summary>
        public List<CompactionRule> Rules { get; set; } = new List<CompactionRule>();

        /// <summary>
        /// Source key when this series is a compaction destination, else null.
        /// </summary>
        public string? SourceKey { get; set; } = null;

        /// <summary>
        /// Samples stored (before logical retention; Redis <c>totalSamples</c>).
        /// </summary>
        public long TotalSamples { get; set; } = 0;

        /// <summary>
        /// Timestamp of the newest sample (0 when empty).
        /// </summary>
        public long LastTimestamp { get; set; } = 0;

        /// <summary>
        /// Value of the newest sample (0 when empty).
        /// </summary>
        public double LastValue { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The oldest timestamp retention keeps: <c>lastTimestamp - retention</c> when retention is set and smaller
        /// than the last timestamp, else 0.
        /// </summary>
        /// <returns>Timestamp.</returns>
        public long RetentionStart()
        {
            if (RetentionMs > 0 && LastTimestamp > RetentionMs) return LastTimestamp - RetentionMs;
            return 0;
        }

        /// <summary>
        /// The rule writing to a destination, or null.
        /// </summary>
        /// <param name="destinationKey">Destination key.</param>
        /// <returns>Rule.</returns>
        public CompactionRule? GetRule(string destinationKey)
        {
            foreach (CompactionRule r in Rules)
            {
                if (String.Equals(r.DestinationKey, destinationKey, StringComparison.Ordinal)) return r;
            }
            return null;
        }

        /// <summary>
        /// A label value, or null.
        /// </summary>
        /// <param name="name">Label name (case sensitive).</param>
        /// <returns>Value.</returns>
        public string? GetLabel(string name)
        {
            foreach (TimeSeriesLabel l in Labels)
            {
                if (String.Equals(l.Name, name, StringComparison.Ordinal)) return l.Value;
            }
            return null;
        }

        /// <summary>
        /// A deep copy.
        /// </summary>
        /// <returns>Copy.</returns>
        public TimeSeriesMeta Clone()
        {
            TimeSeriesMeta copy = (TimeSeriesMeta)MemberwiseClone();
            copy.Labels = new List<TimeSeriesLabel>();
            foreach (TimeSeriesLabel l in Labels) copy.Labels.Add(new TimeSeriesLabel(l.Name, l.Value));
            copy.Rules = new List<CompactionRule>();
            foreach (CompactionRule r in Rules) copy.Rules.Add(r.Clone());
            return copy;
        }

        #endregion
    }
}
