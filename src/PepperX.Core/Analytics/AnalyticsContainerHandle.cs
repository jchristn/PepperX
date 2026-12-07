namespace PepperX.Core.Analytics
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A recorder container accumulator: one container and protocol, holding a count, an error count, bytes in
    /// and out, and a total-time histogram. Smaller than a series and not striped. Resolved through
    /// <see cref="AnalyticsRecorder.GetContainer(string, AnalyticsProtocolEnum)"/> (RESP caches it per connection) and valid for the life of its
    /// recorder.
    /// </summary>
    public sealed class AnalyticsContainerHandle
    {
        #region Public-Members

        /// <summary>
        /// Container id, or <c>(other)</c> for the overflow accumulator.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// True for the per-protocol <c>(other)</c> accumulator that takes everything past the container cap.
        /// </summary>
        public bool IsOverflow { get; }

        #endregion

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
        /// Estimated heap bytes of one accumulator, excluding the container id string.
        /// </summary>
        internal const long EstimatedBytes = 48 + (24 + 8L * TotalCells) + (24 + 4L * AnalyticsHistogram.Buckets) + 64;

        internal readonly long[] Totals = new long[TotalCells];
        internal readonly int[] TotalBuckets = new int[AnalyticsHistogram.Buckets];

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsContainerHandle(string containerId, AnalyticsProtocolEnum protocol, bool isOverflow)
        {
            ContainerId = containerId;
            Protocol = protocol;
            IsOverflow = isOverflow;
        }

        #endregion
    }
}
