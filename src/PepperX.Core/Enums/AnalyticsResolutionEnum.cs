namespace PepperX.Core.Enums
{
    /// <summary>
    /// Rollup tier of analytics data. Each value is the bucket width in minutes, which is also what the
    /// <c>tier</c> column of the analytics tables stores.
    /// </summary>
    public enum AnalyticsResolutionEnum
    {
        /// <summary>
        /// One-minute buckets (the hour range).
        /// </summary>
        Minute = 1,

        /// <summary>
        /// Fifteen-minute buckets (the day range).
        /// </summary>
        QuarterHour = 15,

        /// <summary>
        /// Sixty-minute buckets (the week range).
        /// </summary>
        Hour = 60,

        /// <summary>
        /// Six-hour buckets aligned to 00, 06, 12, and 18 UTC (the month range).
        /// </summary>
        SixHour = 360
    }
}
