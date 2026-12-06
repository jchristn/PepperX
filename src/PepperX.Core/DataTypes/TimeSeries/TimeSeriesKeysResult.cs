namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;

    /// <summary>
    /// <c>TS.QUERYINDEX</c> and <c>TS.QUERYLABELS</c> result: sorted names.
    /// </summary>
    public sealed class TimeSeriesKeysResult
    {
        #region Public-Members

        /// <summary>
        /// Keys, label names, or label values, sorted.
        /// </summary>
        public List<string> Names { get; set; } = new List<string>();

        #endregion
    }
}
