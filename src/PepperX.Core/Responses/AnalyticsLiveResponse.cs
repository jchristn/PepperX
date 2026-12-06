namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/live</c> (M25.6): read now rather than from rollups.
    /// </summary>
    public class AnalyticsLiveResponse
    {
        #region Public-Members

        /// <summary>
        /// <c>Memory</c> or <c>Durable</c>.
        /// </summary>
        public string Mode { get; set; } = "Memory";

        /// <summary>
        /// Nodes.
        /// </summary>
        public List<AnalyticsNodeStatus> Nodes { get; set; } = new List<AnalyticsNodeStatus>();

        /// <summary>
        /// When the values were read.
        /// </summary>
        public DateTime AsOfUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Connections per protocol and node.
        /// </summary>
        public List<AnalyticsConnectionCount> Connections { get; set; } = new List<AnalyticsConnectionCount>();

        /// <summary>
        /// WebSocket event subscriptions on this node.
        /// </summary>
        public long WebsocketSubscriptions { get; set; } = 0;

        /// <summary>
        /// RESP clients on this node by library.
        /// </summary>
        public List<AnalyticsClientGroup> RespClients { get; set; } = new List<AnalyticsClientGroup>();

        /// <summary>
        /// Open multipart uploads, oldest first, at most <c>maxUploads</c>.
        /// </summary>
        public List<AnalyticsUploadInfo> MultipartUploads { get; set; } = new List<AnalyticsUploadInfo>();

        /// <summary>
        /// Open multipart uploads.
        /// </summary>
        public long MultipartUploadCount { get; set; } = 0;

        /// <summary>
        /// Capacity now.
        /// </summary>
        public AnalyticsCapacityNow Capacity { get; set; } = new AnalyticsCapacityNow();

        /// <summary>
        /// Request history bytes (Memory; null in Durable).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? RequestHistoryBytes { get; set; } = null;

        /// <summary>
        /// Analytics store bytes (Memory; null in Durable).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? AnalyticsBytes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLiveResponse()
        {
        }

        #endregion
    }
}
