namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The rollup tier a response was read from.
    /// </summary>
    public enum AnalyticsResolutionEnum
    {
        /// <summary>1-minute buckets.</summary>
        Minute,

        /// <summary>15-minute buckets.</summary>
        QuarterHour,

        /// <summary>60-minute buckets.</summary>
        Hour,

        /// <summary>360-minute buckets.</summary>
        SixHour
    }
}
