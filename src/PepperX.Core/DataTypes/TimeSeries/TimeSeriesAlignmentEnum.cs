namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// Bucket alignment of an aggregated range (<c>ALIGN</c>).
    /// </summary>
    public enum TimeSeriesAlignmentEnum
    {
        /// <summary>
        /// Aligned to 0 (no <c>ALIGN</c>).
        /// </summary>
        Default,
        /// <summary>
        /// Aligned to the query start (<c>start</c> or <c>-</c>).
        /// </summary>
        Start,
        /// <summary>
        /// Aligned to the query end (<c>end</c> or <c>+</c>).
        /// </summary>
        End,
        /// <summary>
        /// Aligned to an explicit timestamp.
        /// </summary>
        Timestamp
    }
}
