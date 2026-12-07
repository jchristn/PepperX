namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One request over <c>Analytics.SlowRequestThresholdMs</c>. Keys appear only while <c>Analytics.CaptureKeys</c> is on.
    /// </summary>
    public class AnalyticsSlowRequest
    {
        #region Public-Members

        /// <summary>Entry identifier.</summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>Node that served the request.</summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>When the request finished.</summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>Protocol.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsProtocolEnum>))]
        public AnalyticsProtocolEnum? Protocol { get; set; } = null;

        /// <summary>Operation name.</summary>
        public string Operation { get; set; } = String.Empty;

        /// <summary>Container, when known.</summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>The key when it is text; null when the key is binary (see <see cref="KeyBase64"/>).</summary>
        public string? Key { get; set; } = null;

        /// <summary>The key bytes in standard base64 when the key is not text; null otherwise.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>Status class.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsStatusClassEnum>))]
        public AnalyticsStatusClassEnum? StatusClass { get; set; } = null;

        /// <summary>HTTP status code, or the mapped status for RESP, WebSockets, and MCP.</summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>Time to first byte in milliseconds.</summary>
        public double TtfbMs { get; set; } = 0;

        /// <summary>Total time in milliseconds.</summary>
        public double TotalMs { get; set; } = 0;

        /// <summary>Bytes received.</summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>Bytes sent.</summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>Client name, while <c>Analytics.CaptureClients</c> is on.</summary>
        public string? Client { get; set; } = null;

        /// <summary>
        /// The key as bytes: decoded from <see cref="KeyBase64"/> when set, otherwise the UTF-8 bytes of <see cref="Key"/>;
        /// null when neither is present (for example while CaptureKeys is off).
        /// </summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return AnalyticsKeyHelper.ToBytes(Key, KeyBase64);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsSlowRequest()
        {
        }

        #endregion
    }
}
