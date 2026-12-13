namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Fields every analytics response carries: the mode, the aligned window, the tier read, whether data may be missing,
    /// and the nodes that contributed.
    /// </summary>
    public abstract class AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>The node's mode, <c>Durable</c> or <c>Memory</c>.</summary>
        public string? Mode { get; set; } = null;

        /// <summary>Start of the window, aligned to the bucket width.</summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>End of the window, aligned to the bucket width.</summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>Bucket width in minutes: 1, 15, 60, or 360.</summary>
        public int BucketMinutes { get; set; } = 0;

        /// <summary>Bucket width in seconds (<see cref="BucketMinutes"/> times 60), or zero when the server does not report it.</summary>
        public int BucketSeconds { get; set; } = 0;

        /// <summary>The tier that was read.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsResolutionEnum>))]
        public AnalyticsResolutionEnum? Resolution { get; set; } = null;

        /// <summary>True when a live node's last flush is older than two flush intervals, or when the window starts before the tier's retention.</summary>
        public bool Partial { get; set; } = false;

        /// <summary>Nodes that contributed.</summary>
        public List<AnalyticsNodeStatus> Nodes
        {
            get
            {
                return _Nodes;
            }
            set
            {
                _Nodes = value ?? new List<AnalyticsNodeStatus>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsNodeStatus> _Nodes = new List<AnalyticsNodeStatus>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty response.
        /// </summary>
        protected AnalyticsWindowResponse()
        {
        }

        #endregion
    }
}
