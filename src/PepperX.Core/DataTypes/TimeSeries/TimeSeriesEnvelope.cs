namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A time series as a value envelope (plan section 5.1): the series options, labels, rules (with their bucket
    /// state), the source key of a compaction destination, and the samples oldest first. Written and read by
    /// <see cref="TimeSeriesEnvelopeCodec"/> for the JSON envelope and the binary value snapshot.
    /// </summary>
    public sealed class TimeSeriesEnvelope : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc />
        public override ValueTypeEnum ValueType => ValueTypeEnum.TimeSeries;

        /// <summary>
        /// Options, labels, rules, and source key. <see cref="TimeSeriesMeta.TotalSamples"/>,
        /// <see cref="TimeSeriesMeta.LastTimestamp"/>, and <see cref="TimeSeriesMeta.LastValue"/> are derived from
        /// <see cref="Samples"/> when read.
        /// </summary>
        public TimeSeriesMeta Meta { get; set; } = new TimeSeriesMeta();

        /// <summary>
        /// Samples, oldest first, unique timestamps.
        /// </summary>
        public List<TimeSeriesSample> Samples { get; set; } = new List<TimeSeriesSample>();

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override long PresentCount() => Samples.Count;

        #endregion
    }
}
