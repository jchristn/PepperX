namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Text;

    /// <summary>
    /// Accounted size of a time series value (plan section 3.3): 16 bytes per sample, 64 per chunk, the UTF-8
    /// bytes of every label name and value, and 96 per compaction rule. <c>TS.INFO</c> reports it as
    /// <c>memoryUsage</c>. Durable counts the chunks Memory mode would hold.
    /// </summary>
    public static class TimeSeriesAccounting
    {
        #region Public-Members

        /// <summary>
        /// Bytes per sample.
        /// </summary>
        public const long BytesPerSample = 16;

        /// <summary>
        /// Bytes per chunk.
        /// </summary>
        public const long BytesPerChunk = 64;

        /// <summary>
        /// Bytes per compaction rule.
        /// </summary>
        public const long BytesPerRule = 96;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        /// <param name="meta">Metadata (labels and rules).</param>
        /// <param name="samples">Samples stored.</param>
        /// <param name="chunks">Chunks.</param>
        /// <returns>Bytes.</returns>
        public static long Bytes(TimeSeriesMeta meta, long samples, long chunks)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            long bytes = samples * BytesPerSample + chunks * BytesPerChunk + meta.Rules.Count * BytesPerRule;
            foreach (TimeSeriesLabel l in meta.Labels)
            {
                bytes += Encoding.UTF8.GetByteCount(l.Name);
                if (l.Value != null) bytes += Encoding.UTF8.GetByteCount(l.Value);
            }
            return bytes;
        }

        #endregion
    }
}
