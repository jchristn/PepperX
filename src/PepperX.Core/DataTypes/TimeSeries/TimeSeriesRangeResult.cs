namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;

    /// <summary>
    /// Rows of <c>TS.RANGE</c>, <c>TS.REVRANGE</c>, <c>TS.NRANGE</c>, <c>TS.NREVRANGE</c>, and <c>TS.READ</c>.
    /// </summary>
    public sealed class TimeSeriesRangeResult
    {
        #region Public-Members

        /// <summary>
        /// Rows after <c>COUNT</c>.
        /// </summary>
        public List<TimeSeriesRow> Rows { get; set; } = new List<TimeSeriesRow>();

        /// <summary>
        /// <c>TS.READ BLOCK</c> only: fewer than <c>min_count</c> samples are available, so the client should wait (the reply is null).
        /// </summary>
        public bool Pending { get; set; } = false;

        #endregion
    }
}
