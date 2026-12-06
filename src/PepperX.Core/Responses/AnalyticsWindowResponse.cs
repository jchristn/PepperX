namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Fields every analytics response except <c>live</c> carries (M25.6): mode, the aligned window, bucket width, resolution, nodes, and whether the window is partial.
    /// </summary>
    public abstract class AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// <c>Memory</c> or <c>Durable</c>.
        /// </summary>
        public string Mode { get; set; } = "Memory";

        /// <summary>
        /// Window start, aligned to the bucket width.
        /// </summary>
        public DateTime FromUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Window end, exclusive, aligned to the bucket width (the end of the open bucket for preset ranges).
        /// </summary>
        public DateTime ToUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Bucket width in seconds.
        /// </summary>
        public int BucketSeconds { get; set; } = 60;

        /// <summary>
        /// Bucket width in minutes (same width as <see cref="BucketSeconds"/>).
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Resolution of the tier read.
        /// </summary>
        public AnalyticsResolutionEnum Resolution { get; set; } = AnalyticsResolutionEnum.Minute;

        /// <summary>
        /// Nodes whose rows were read.
        /// </summary>
        public List<AnalyticsNodeStatus> Nodes { get; set; } = new List<AnalyticsNodeStatus>();

        /// <summary>
        /// True when a live node has not flushed for two flush intervals, or the window starts before the tier's retention.
        /// </summary>
        public bool Partial { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        protected AnalyticsWindowResponse()
        {
        }

        #endregion
    }
}
