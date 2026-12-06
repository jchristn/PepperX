namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;

    /// <summary>
    /// <c>TS.MADD</c> result.
    /// </summary>
    public sealed class TimeSeriesMAddResult
    {
        #region Public-Members

        /// <summary>
        /// Outcomes in argument order.
        /// </summary>
        public List<TimeSeriesMAddOutcome> Outcomes { get; set; } = new List<TimeSeriesMAddOutcome>();

        #endregion
    }
}
