namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A preset analytics time range; each reads one rollup tier.
    /// </summary>
    public enum AnalyticsRangeEnum
    {
        /// <summary>The last hour in 1-minute buckets (60 points).</summary>
        Hour,

        /// <summary>The last day in 15-minute buckets (96 points).</summary>
        Day,

        /// <summary>The last week in 60-minute buckets (168 points).</summary>
        Week,

        /// <summary>The last 30 days in 360-minute buckets (120 points).</summary>
        Month
    }
}
