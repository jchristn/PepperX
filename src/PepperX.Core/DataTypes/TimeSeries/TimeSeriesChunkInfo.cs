namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// One chunk as <c>TS.INFO DEBUG</c> describes it.
    /// </summary>
    public sealed class TimeSeriesChunkInfo
    {
        #region Public-Members

        /// <summary>
        /// First timestamp, or -1 for an empty chunk.
        /// </summary>
        public long StartTimestamp { get; set; } = -1;

        /// <summary>
        /// Last timestamp, or -1 for an empty chunk.
        /// </summary>
        public long EndTimestamp { get; set; } = -1;

        /// <summary>
        /// Number of samples.
        /// </summary>
        public long Samples { get; set; } = 0;

        /// <summary>
        /// Size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Bytes per sample as Redis computes it (a float, 0 for an empty chunk).
        /// </summary>
        public double BytesPerSample => Samples == 0 ? 0 : (double)((float)SizeBytes / Samples);

        #endregion
    }
}
