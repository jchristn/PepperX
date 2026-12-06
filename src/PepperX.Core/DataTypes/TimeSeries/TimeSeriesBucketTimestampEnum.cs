namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// Which timestamp an aggregated bucket reports (<c>BUCKETTIMESTAMP</c>).
    /// </summary>
    public enum TimeSeriesBucketTimestampEnum
    {
        /// <summary>
        /// The bucket start (<c>start</c> or <c>-</c>, the default).
        /// </summary>
        Start,
        /// <summary>
        /// The bucket end (<c>end</c> or <c>+</c>).
        /// </summary>
        End,
        /// <summary>
        /// The bucket middle (<c>mid</c> or <c>~</c>).
        /// </summary>
        Mid
    }
}
