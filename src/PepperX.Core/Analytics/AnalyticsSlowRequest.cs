namespace PepperX.Core.Analytics
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// One slow request (extra E6): a request whose total time reached <c>Analytics.SlowRequestThresholdMs</c>,
    /// captured at most <c>Analytics.SlowRequestMaxPerMinute</c> times a minute per node. The key is kept only
    /// with <c>Analytics.CaptureKeys</c>, as bytes (M24).
    /// </summary>
    public sealed class AnalyticsSlowRequest
    {
        #region Public-Members

        /// <summary>
        /// Identifier.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Node that served the request.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// When the request completed, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; set; } = AnalyticsProtocolEnum.Rest;

        /// <summary>
        /// Operation name.
        /// </summary>
        public string Operation { get; set; } = String.Empty;

        /// <summary>
        /// Container id, when known.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Container name as the request named it, when known (resolved to <see cref="ContainerId"/> before storage).
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Key bytes; null unless keys are captured and the request named one.
        /// </summary>
        public byte[]? ObjectKey { get; set; } = null;

        /// <summary>
        /// Status class.
        /// </summary>
        public AnalyticsStatusClassEnum StatusClass { get; set; } = AnalyticsStatusClassEnum.Success;

        /// <summary>
        /// HTTP or mapped status code; 0 for RESP.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// Time to first byte, microseconds.
        /// </summary>
        public long TtfbUs { get; set; } = 0;

        /// <summary>
        /// Total time, microseconds.
        /// </summary>
        public long TotalUs { get; set; } = 0;

        /// <summary>
        /// Request bytes.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response bytes.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Client name, when captured.
        /// </summary>
        public string? Client { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSlowRequest()
        {
        }

        #endregion
    }
}
