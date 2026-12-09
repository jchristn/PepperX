namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What <see cref="IAnalyticsStore.ReadBucketsAsync"/> reads: one tier, a window of bucket starts
    /// (<see cref="FromUtc"/> inclusive, <see cref="ToUtc"/> exclusive), optionally one node, and which kinds of
    /// rows to fill.
    /// </summary>
    public sealed class AnalyticsBucketQuery
    {
        #region Public-Members

        /// <summary>
        /// Tier: bucket width in minutes.
        /// </summary>
        public int Tier { get; set; } = 1;

        /// <summary>
        /// First bucket start, inclusive.
        /// </summary>
        public DateTime FromUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Last bucket start, exclusive.
        /// </summary>
        public DateTime ToUtc { get; set; } = DateTime.MaxValue;

        /// <summary>
        /// Only this node's rows; null for every node.
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// Only container rows and top keys of these container ids; null for every container. Series and
        /// dimension rows are not kept per container and are not filtered.
        /// </summary>
        public List<string>? ContainerIds { get; set; } = null;

        /// <summary>
        /// Fill series detail rows.
        /// </summary>
        public bool Series { get; set; } = true;

        /// <summary>
        /// Fill container rows.
        /// </summary>
        public bool Containers { get; set; } = false;

        /// <summary>
        /// Fill dimension counts.
        /// </summary>
        public bool Dimensions { get; set; } = false;

        /// <summary>
        /// Fill top keys.
        /// </summary>
        public bool TopKeys { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsBucketQuery()
        {
        }

        #endregion
    }
}
