namespace PepperX.Core.Analytics
{
    /// <summary>
    /// One stripe of a container accumulator (<see cref="AnalyticsContainerHandle"/>): the totals and the total-time
    /// histogram recorded on one processor stripe. Updated with <c>Interlocked</c> by the recorder and drained with
    /// <c>Interlocked.Exchange</c>, like a series stripe (<see cref="AnalyticsStripe"/>).
    /// </summary>
    internal sealed class AnalyticsContainerStripe
    {
        #region Internal-Members

        internal const int CountCell = 0;
        internal const int ErrorCell = 1;
        internal const int BytesInCell = 2;
        internal const int BytesOutCell = 3;
        internal const int TotalSumCell = 4;
        internal const int TotalMaxCell = 5;
        internal const int ServerErrorCell = 6;
        internal const int TotalCells = 7;

        /// <summary>
        /// Estimated heap bytes of one stripe.
        /// </summary>
        internal const long EstimatedBytes = 32 + (24 + 8L * TotalCells) + (24 + 4L * AnalyticsHistogram.Buckets);

        internal readonly long[] Totals = new long[TotalCells];
        internal readonly int[] TotalBuckets = new int[AnalyticsHistogram.Buckets];

        #endregion
    }
}
