namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;

    /// <summary>
    /// A key opened by <see cref="ITimeSeriesKeyspace.OpenAsync"/>: whether it is missing, holds another type, or
    /// holds a series, and for a series its metadata and samples. The reference operations change
    /// <see cref="Meta"/> and the samples in place and call <see cref="ITimeSeriesKeyspace.SaveAsync"/>.
    /// </summary>
    public sealed class TimeSeriesHandle
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// What the key holds.
        /// </summary>
        public TimeSeriesKeyStatusEnum Status { get; set; } = TimeSeriesKeyStatusEnum.Missing;

        /// <summary>
        /// Metadata (null unless <see cref="Status"/> is a series).
        /// </summary>
        public TimeSeriesMeta? Meta { get; set; } = null;

        /// <summary>
        /// Samples (null unless <see cref="Status"/> is a series).
        /// </summary>
        public ITimeSeriesSampleStore? Store { get; set; } = null;

        /// <summary>
        /// Engine state carried with the handle (for example the Memory value or the Durable extent id).
        /// </summary>
        public object? EngineState { get; set; } = null;

        /// <summary>
        /// Whether the key holds a series.
        /// </summary>
        public bool IsSeries => Status == TimeSeriesKeyStatusEnum.Series && Meta != null && Store != null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The metadata of a series handle.
        /// </summary>
        /// <returns>Metadata.</returns>
        public TimeSeriesMeta RequireMeta()
        {
            return Meta ?? throw new InvalidOperationException("The handle does not hold a series.");
        }

        /// <summary>
        /// The samples of a series handle.
        /// </summary>
        /// <returns>Store.</returns>
        public ITimeSeriesSampleStore RequireStore()
        {
            return Store ?? throw new InvalidOperationException("The handle does not hold a series.");
        }

        #endregion
    }
}
