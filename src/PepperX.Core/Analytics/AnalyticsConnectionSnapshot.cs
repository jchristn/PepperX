namespace PepperX.Core.Analytics
{
    using PepperX.Core.Enums;

    /// <summary>
    /// Connection counters of one protocol taken by <see cref="AnalyticsRecorder.DrainConnections"/>: the current
    /// count, and the peak, opens, and closes since the previous drain.
    /// </summary>
    public sealed class AnalyticsConnectionSnapshot
    {
        #region Public-Members

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// Connections open now.
        /// </summary>
        public long Current { get; }

        /// <summary>
        /// Most connections open at once since the previous drain (exact, not sampled).
        /// </summary>
        public long Peak { get; }

        /// <summary>
        /// Connections opened since the previous drain.
        /// </summary>
        public long Opened { get; }

        /// <summary>
        /// Connections closed since the previous drain.
        /// </summary>
        public long Closed { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a snapshot.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="current">Connections open now.</param>
        /// <param name="peak">Peak since the previous drain.</param>
        /// <param name="opened">Opened since the previous drain.</param>
        /// <param name="closed">Closed since the previous drain.</param>
        public AnalyticsConnectionSnapshot(AnalyticsProtocolEnum protocol, long current, long peak, long opened, long closed)
        {
            Protocol = protocol;
            Current = current;
            Peak = peak;
            Opened = opened;
            Closed = closed;
        }

        #endregion
    }
}
