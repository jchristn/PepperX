namespace PepperX.Core.Analytics
{
    /// <summary>
    /// One stripe of one status-class slot of a series: <c>int</c> bucket counts for the time to first byte,
    /// total time, request size, and response size histograms in one array, and <c>long</c> totals in another.
    /// Updated with <c>Interlocked</c> by the recorder and drained with <c>Interlocked.Exchange</c>.
    /// </summary>
    internal sealed class AnalyticsStripe
    {
        #region Internal-Members

        internal const int TtfbOffset = 0;
        internal const int TotalOffset = AnalyticsHistogram.Buckets;
        internal const int RequestSizeOffset = TotalOffset + AnalyticsHistogram.Buckets;
        internal const int ResponseSizeOffset = RequestSizeOffset + AnalyticsSizeHistogram.Buckets;
        internal const int BucketCells = ResponseSizeOffset + AnalyticsSizeHistogram.Buckets;

        internal const int CountCell = 0;
        internal const int BytesInCell = 1;
        internal const int BytesOutCell = 2;
        internal const int TtfbSumCell = 3;
        internal const int TtfbMaxCell = 4;
        internal const int TotalSumCell = 5;
        internal const int TotalMaxCell = 6;
        internal const int BytesInMaxCell = 7;
        internal const int BytesOutMaxCell = 8;
        internal const int TotalCells = 9;

        /// <summary>
        /// Estimated heap bytes of one stripe: the object, the bucket array, and the totals array.
        /// </summary>
        internal const long EstimatedBytes = 32 + (24 + 4L * BucketCells) + (24 + 8L * TotalCells);

        internal readonly int[] Buckets = new int[BucketCells];
        internal readonly long[] Totals = new long[TotalCells];

        #endregion
    }
}
