namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Options of <c>TS.CREATE</c>, <c>TS.ALTER</c>, and the create arguments of <c>TS.ADD</c>, <c>TS.INCRBY</c>, and <c>TS.DECRBY</c> (RedisTimeSeries <c>parseCreateArgs</c>); null means the option was not given.
    /// </summary>
    public sealed class TimeSeriesCreateOptions
    {
        #region Public-Members

        /// <summary>
        /// <c>RETENTION</c>.
        /// </summary>
        public long? RetentionMs { get; set; } = null;

        /// <summary>
        /// <c>CHUNK_SIZE</c>.
        /// </summary>
        public long? ChunkSizeBytes { get; set; } = null;

        /// <summary>
        /// <c>ENCODING</c> (true for <c>UNCOMPRESSED</c>).
        /// </summary>
        public bool? Uncompressed { get; set; } = null;

        /// <summary>
        /// <c>DUPLICATE_POLICY</c>.
        /// </summary>
        public TimeSeriesDuplicatePolicyEnum? DuplicatePolicy { get; set; } = null;

        /// <summary>
        /// Whether <c>IGNORE</c> was given.
        /// </summary>
        public bool HasIgnore { get; set; } = false;

        /// <summary>
        /// <c>IGNORE</c> maximum time difference.
        /// </summary>
        public long IgnoreMaxTimeDiff { get; set; } = 0;

        /// <summary>
        /// <c>IGNORE</c> maximum value difference.
        /// </summary>
        public double IgnoreMaxValDiff { get; set; } = 0;

        /// <summary>
        /// <c>LABELS</c> pairs in order.
        /// </summary>
        public List<TimeSeriesLabel>? Labels { get; set; } = null;

        /// <summary>
        /// The first argument error, raised only when the options are used (Redis parses them after checking the key for <c>TS.ADD</c>, <c>TS.INCRBY</c>, and <c>TS.DECRBY</c>).
        /// </summary>
        public string? Error { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Metadata for a new series with these options and the module defaults.
        /// </summary>
        /// <returns>Metadata.</returns>
        public TimeSeriesMeta ToMeta()
        {
            TimeSeriesMeta meta = new TimeSeriesMeta();
            meta.RetentionMs = RetentionMs ?? 0;
            meta.ChunkSizeBytes = ChunkSizeBytes ?? TimeSeriesMeta.DefaultChunkSizeBytes;
            meta.Uncompressed = Uncompressed ?? false;
            meta.DuplicatePolicy = DuplicatePolicy;
            meta.IgnoreMaxTimeDiff = HasIgnore ? IgnoreMaxTimeDiff : 0;
            meta.IgnoreMaxValDiff = HasIgnore ? IgnoreMaxValDiff : 0;
            if (Labels != null)
            {
                foreach (TimeSeriesLabel l in Labels) meta.Labels.Add(new TimeSeriesLabel(l.Name, l.Value));
            }
            return meta;
        }

        #endregion
    }
}
