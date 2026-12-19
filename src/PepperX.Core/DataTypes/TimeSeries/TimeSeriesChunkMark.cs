namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;

    /// <summary>
    /// What a <see cref="TimeSeriesChunk"/> needs to go back to where it was: its list of samples and how many it held, its size,
    /// and the state of its encoder. Taking it costs nothing: a chunk only appends to its list, or puts a new list in its place.
    /// </summary>
    internal sealed class TimeSeriesChunkMark
    {
        #region Internal-Members

        /// <summary>
        /// The list of samples.
        /// </summary>
        internal List<TimeSeriesSample> Samples { get; set; } = new List<TimeSeriesSample>();

        /// <summary>
        /// Samples in it then.
        /// </summary>
        internal int Count { get; set; } = 0;

        /// <summary>
        /// Size of the chunk.
        /// </summary>
        internal long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Bits written by the encoder.
        /// </summary>
        internal ulong BitIndex { get; set; } = 0;

        /// <summary>
        /// Timestamp of the last sample encoded.
        /// </summary>
        internal ulong PrevTimestamp { get; set; } = 0;

        /// <summary>
        /// Last timestamp delta encoded.
        /// </summary>
        internal long PrevDelta { get; set; } = 0;

        /// <summary>
        /// Bits of the last value encoded.
        /// </summary>
        internal ulong PrevValueBits { get; set; } = 0;

        /// <summary>
        /// Leading zeros of the last value block.
        /// </summary>
        internal int PrevLeading { get; set; } = 0;

        /// <summary>
        /// Trailing zeros of the last value block.
        /// </summary>
        internal int PrevTrailing { get; set; } = 0;

        #endregion
    }
}
