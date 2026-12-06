namespace PepperX.Core.Enums
{
    /// <summary>
    /// Ordering of the analytics breakdown view (<c>orderBy</c> query parameter).
    /// </summary>
    public enum AnalyticsOrderByEnum
    {
        /// <summary>
        /// By request count, descending.
        /// </summary>
        Count = 0,

        /// <summary>
        /// By error count, descending.
        /// </summary>
        Errors = 1,

        /// <summary>
        /// By error rate, descending.
        /// </summary>
        ErrorRate = 2,

        /// <summary>
        /// By p99 latency, descending.
        /// </summary>
        P99 = 3,

        /// <summary>
        /// By bytes in plus bytes out, descending.
        /// </summary>
        Bytes = 4
    }
}
