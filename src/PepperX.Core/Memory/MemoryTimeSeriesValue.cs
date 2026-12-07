namespace PepperX.Core.Memory
{
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;

    /// <summary>
    /// A time series. The engine owns the series object and reports its shape with <see cref="SetSize"/>.
    /// Accounted bytes: 16 per sample, 64 per chunk, the label bytes, and 96 per compaction rule.
    /// </summary>
    public sealed class MemoryTimeSeriesValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.TimeSeries;

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return MemoryAccountant.TimeSeriesBytes(_Samples, _Chunks, _LabelBytes, _Rules);
            }
        }

        /// <summary>
        /// Sample count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _Samples;
            }
        }

        /// <summary>
        /// The series metadata (options, labels, rules, counters), or null for a value built only to test accounting.
        /// </summary>
        public TimeSeriesMeta? Meta { get; set; } = null;

        /// <summary>
        /// The series samples in chunks, or null for a value built only to test accounting.
        /// </summary>
        public TimeSeriesMemoryStore? Samples { get; set; } = null;

        #endregion

        #region Private-Members

        private long _Samples = 0;
        private long _Chunks = 0;
        private long _LabelBytes = 0;
        private long _Rules = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty series value.
        /// </summary>
        public MemoryTimeSeriesValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report the series' shape.
        /// </summary>
        /// <param name="samples">Samples.</param>
        /// <param name="chunks">Chunks.</param>
        /// <param name="labelBytes">Label bytes (name and value lengths times two).</param>
        /// <param name="rules">Compaction rules.</param>
        public void SetSize(long samples, long chunks, long labelBytes, long rules)
        {
            _Samples = samples < 0 ? 0 : samples;
            _Chunks = chunks < 0 ? 0 : chunks;
            _LabelBytes = labelBytes < 0 ? 0 : labelBytes;
            _Rules = rules < 0 ? 0 : rules;
        }

        /// <summary>
        /// Recompute the shape from <see cref="Meta"/> and <see cref="Samples"/>, so <see cref="ValueBytes"/> equals
        /// <see cref="TimeSeriesAccounting.Bytes"/> of the series.
        /// </summary>
        public void Refresh()
        {
            if (Meta == null || Samples == null) return;
            long rules = Meta.Rules.Count;
            long labelBytes = TimeSeriesAccounting.Bytes(Meta, 0, 0) - rules * TimeSeriesAccounting.BytesPerRule;
            SetSize(Samples.SampleCount, Samples.Chunks.Count, labelBytes, rules);
        }

        #endregion
    }
}
