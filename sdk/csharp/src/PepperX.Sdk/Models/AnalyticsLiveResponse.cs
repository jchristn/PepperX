namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Current state from <c>GET /v1.0/admin/analytics/live</c>, read now rather than from rollups. In Durable mode the
    /// connection counts are this node's live values plus the other nodes' latest samples.
    /// </summary>
    public class AnalyticsLiveResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>Open connections per protocol and node.</summary>
        public List<AnalyticsConnectionCount> Connections
        {
            get
            {
                return _Connections;
            }
            set
            {
                _Connections = value ?? new List<AnalyticsConnectionCount>();
            }
        }

        /// <summary>Object-event subscriptions on WebSocket connections.</summary>
        public long WebsocketSubscriptions { get; set; } = 0;

        /// <summary>RESP connections by client library.</summary>
        public List<AnalyticsClientGroup> RespClients
        {
            get
            {
                return _RespClients;
            }
            set
            {
                _RespClients = value ?? new List<AnalyticsClientGroup>();
            }
        }

        /// <summary>Multipart uploads in progress, at most <c>maxUploads</c>.</summary>
        public List<AnalyticsUploadInfo> MultipartUploads
        {
            get
            {
                return _MultipartUploads;
            }
            set
            {
                _MultipartUploads = value ?? new List<AnalyticsUploadInfo>();
            }
        }

        /// <summary>All multipart uploads in progress, including any past <c>maxUploads</c>.</summary>
        public long MultipartUploadCount { get; set; } = 0;

        /// <summary>Capacity now.</summary>
        public AnalyticsCapacityNow Capacity { get; set; } = new AnalyticsCapacityNow();

        #endregion

        #region Private-Members

        private List<AnalyticsConnectionCount> _Connections = new List<AnalyticsConnectionCount>();
        private List<AnalyticsClientGroup> _RespClients = new List<AnalyticsClientGroup>();
        private List<AnalyticsUploadInfo> _MultipartUploads = new List<AnalyticsUploadInfo>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsLiveResponse()
        {
        }

        #endregion
    }
}
