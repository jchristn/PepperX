namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// How a sample with an existing timestamp is handled (<c>DUPLICATE_POLICY</c>, <c>ON_DUPLICATE</c>).
    /// </summary>
    public enum TimeSeriesDuplicatePolicyEnum
    {
        /// <summary>
        /// Reject the sample (<c>BLOCK</c>).
        /// </summary>
        Block,
        /// <summary>
        /// Keep the existing value (<c>FIRST</c>).
        /// </summary>
        First,
        /// <summary>
        /// Replace with the new value (<c>LAST</c>).
        /// </summary>
        Last,
        /// <summary>
        /// Keep the smaller value (<c>MIN</c>).
        /// </summary>
        Min,
        /// <summary>
        /// Keep the larger value (<c>MAX</c>).
        /// </summary>
        Max,
        /// <summary>
        /// Add the new value to the existing one (<c>SUM</c>).
        /// </summary>
        Sum
    }
}
