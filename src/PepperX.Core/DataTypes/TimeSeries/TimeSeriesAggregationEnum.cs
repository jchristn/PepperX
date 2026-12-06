namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// An aggregation type of <c>AGGREGATION</c>, <c>TS.CREATERULE</c>, and <c>REDUCE</c>, in RedisTimeSeries order.
    /// </summary>
    public enum TimeSeriesAggregationEnum
    {
        /// <summary>
        /// Arithmetic mean (<c>avg</c>).
        /// </summary>
        Avg,
        /// <summary>
        /// Sum (<c>sum</c>).
        /// </summary>
        Sum,
        /// <summary>
        /// Minimum (<c>min</c>).
        /// </summary>
        Min,
        /// <summary>
        /// Maximum (<c>max</c>).
        /// </summary>
        Max,
        /// <summary>
        /// Maximum minus minimum (<c>range</c>).
        /// </summary>
        Range,
        /// <summary>
        /// Number of non-NaN samples (<c>count</c>).
        /// </summary>
        Count,
        /// <summary>
        /// Value of the oldest sample (<c>first</c>).
        /// </summary>
        First,
        /// <summary>
        /// Value of the newest sample (<c>last</c>).
        /// </summary>
        Last,
        /// <summary>
        /// Population standard deviation (<c>std.p</c>).
        /// </summary>
        StdP,
        /// <summary>
        /// Sample standard deviation (<c>std.s</c>).
        /// </summary>
        StdS,
        /// <summary>
        /// Population variance (<c>var.p</c>).
        /// </summary>
        VarP,
        /// <summary>
        /// Sample variance (<c>var.s</c>).
        /// </summary>
        VarS,
        /// <summary>
        /// Time-weighted average (<c>twa</c>).
        /// </summary>
        Twa,
        /// <summary>
        /// Number of NaN samples (<c>countNaN</c>).
        /// </summary>
        CountNan,
        /// <summary>
        /// Number of samples, NaN included (<c>countAll</c>).
        /// </summary>
        CountAll
    }
}
