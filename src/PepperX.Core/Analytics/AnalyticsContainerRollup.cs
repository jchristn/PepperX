namespace PepperX.Core.Analytics
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Aggregated records of one container and protocol over one bucket: one row of
    /// <c>analytics_container_rollups</c> before the store adds the tier, bucket time, and node id.
    /// </summary>
    public sealed class AnalyticsContainerRollup
    {
        #region Public-Members

        /// <summary>
        /// Container id, or <c>(other)</c>.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// Number of requests.
        /// </summary>
        public long RequestCount { get; set; } = 0;

        /// <summary>
        /// Requests with a client or server error.
        /// </summary>
        public long ErrorCount { get; set; } = 0;

        /// <summary>
        /// Requests among <see cref="ErrorCount"/> that were server errors; the rest were client errors.
        /// </summary>
        public long ServerErrorCount { get; set; } = 0;

        /// <summary>
        /// Request bytes received.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response bytes sent.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Total time, in microseconds (<c>total_sum_us</c> is <c>Total.Sum</c>).
        /// </summary>
        public AnalyticsHistogram Total { get; } = new AnalyticsHistogram();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty rollup.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="protocol">Protocol.</param>
        public AnalyticsContainerRollup(string containerId, AnalyticsProtocolEnum protocol)
        {
            ContainerId = containerId ?? throw new ArgumentNullException(nameof(containerId));
            Protocol = protocol;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add another rollup's counts and histogram into this one.
        /// </summary>
        /// <param name="other">Rollup to add.</param>
        public void Merge(AnalyticsContainerRollup other)
        {
            ArgumentNullException.ThrowIfNull(other);
            RequestCount += other.RequestCount;
            ErrorCount += other.ErrorCount;
            ServerErrorCount += other.ServerErrorCount;
            BytesIn += other.BytesIn;
            BytesOut += other.BytesOut;
            Total.Merge(other.Total);
        }

        /// <summary>
        /// Copy the rollup.
        /// </summary>
        /// <returns>A copy.</returns>
        public AnalyticsContainerRollup Clone()
        {
            AnalyticsContainerRollup copy = new AnalyticsContainerRollup(ContainerId, Protocol);
            copy.Merge(this);
            return copy;
        }

        #endregion
    }
}
