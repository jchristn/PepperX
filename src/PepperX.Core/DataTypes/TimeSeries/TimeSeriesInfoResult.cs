namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>TS.INFO</c> result, in the field order Redis replies.
    /// </summary>
    public sealed class TimeSeriesInfoResult
    {
        #region Public-Members

        /// <summary>
        /// <c>totalSamples</c> (samples within retention).
        /// </summary>
        public long TotalSamples { get; set; } = 0;

        /// <summary>
        /// <c>memoryUsage</c> (accounted bytes in PepperX).
        /// </summary>
        public long MemoryUsage { get; set; } = 0;

        /// <summary>
        /// <c>firstTimestamp</c>.
        /// </summary>
        public long FirstTimestamp { get; set; } = 0;

        /// <summary>
        /// <c>lastTimestamp</c>.
        /// </summary>
        public long LastTimestamp { get; set; } = 0;

        /// <summary>
        /// <c>retentionTime</c>.
        /// </summary>
        public long RetentionTime { get; set; } = 0;

        /// <summary>
        /// <c>chunkCount</c>.
        /// </summary>
        public long ChunkCount { get; set; } = 0;

        /// <summary>
        /// <c>chunkSize</c>.
        /// </summary>
        public long ChunkSize { get; set; } = 0;

        /// <summary>
        /// <c>chunkType</c> is <c>uncompressed</c>.
        /// </summary>
        public bool Uncompressed { get; set; } = false;

        /// <summary>
        /// <c>duplicatePolicy</c>, or null.
        /// </summary>
        public TimeSeriesDuplicatePolicyEnum? DuplicatePolicy { get; set; } = null;

        /// <summary>
        /// <c>labels</c>.
        /// </summary>
        public List<TimeSeriesLabel> Labels { get; set; } = new List<TimeSeriesLabel>();

        /// <summary>
        /// <c>sourceKey</c>, or null.
        /// </summary>
        public string? SourceKey { get; set; } = null;

        /// <summary>
        /// <c>rules</c> in creation order.
        /// </summary>
        public List<CompactionRule> Rules { get; set; } = new List<CompactionRule>();

        /// <summary>
        /// <c>ignoreMaxTimeDiff</c>.
        /// </summary>
        public long IgnoreMaxTimeDiff { get; set; } = 0;

        /// <summary>
        /// <c>ignoreMaxValDiff</c>.
        /// </summary>
        public double IgnoreMaxValDiff { get; set; } = 0;

        /// <summary>
        /// Whether the <c>DEBUG</c> fields are replied.
        /// </summary>
        public bool Debug { get; set; } = false;

        /// <summary>
        /// <c>keySelfName</c> (DEBUG).
        /// </summary>
        public string KeySelfName { get; set; } = String.Empty;

        /// <summary>
        /// <c>Chunks</c> (DEBUG).
        /// </summary>
        public List<TimeSeriesChunkInfo> Chunks { get; set; } = new List<TimeSeriesChunkInfo>();

        #endregion
    }
}
