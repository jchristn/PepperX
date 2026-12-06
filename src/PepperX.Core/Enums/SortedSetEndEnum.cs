namespace PepperX.Core.Enums
{
    /// <summary>
    /// The low or high end of a sorted set.
    /// </summary>
    public enum SortedSetEndEnum
    {
        /// <summary>
        /// Lowest scores first (<c>MIN</c>, <c>ZPOPMIN</c>).
        /// </summary>
        Min,

        /// <summary>
        /// Highest scores first (<c>MAX</c>, <c>ZPOPMAX</c>).
        /// </summary>
        Max
    }
}
