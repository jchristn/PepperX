namespace PepperX.Core.Analytics
{
    using System;

    /// <summary>
    /// The rows of one bucket of one tier written by one node: series detail rows, container rows, dimension
    /// counts, and top-key sketches, held in an <see cref="AnalyticsMinuteRollup"/> (whose bucket is the tier
    /// bucket's start). Cube rows are not held; stores build them on write.
    /// </summary>
    public sealed class AnalyticsStoredBucket
    {
        #region Public-Members

        /// <summary>
        /// Tier: bucket width in minutes.
        /// </summary>
        public int Tier { get; }

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketUtc { get; }

        /// <summary>
        /// Node that wrote the bucket.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// The rows.
        /// </summary>
        public AnalyticsMinuteRollup Rows { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tier">Bucket width in minutes.</param>
        /// <param name="bucketUtc">Bucket start, UTC.</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="rows">Rows.</param>
        public AnalyticsStoredBucket(int tier, DateTime bucketUtc, string nodeId, AnalyticsMinuteRollup rows)
        {
            Tier = tier;
            BucketUtc = DateTime.SpecifyKind(bucketUtc, DateTimeKind.Utc);
            NodeId = nodeId ?? String.Empty;
            Rows = rows ?? throw new ArgumentNullException(nameof(rows));
        }

        #endregion
    }
}
