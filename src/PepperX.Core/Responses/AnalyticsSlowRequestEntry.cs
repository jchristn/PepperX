namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// A slow request (M25.6). The key follows the M24 <c>Key</c>/<c>KeyBase64</c> rule and appears only with <c>CaptureKeys</c>.
    /// </summary>
    public class AnalyticsSlowRequestEntry
    {
        #region Public-Members

        /// <summary>
        /// Id.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Node.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// When it completed.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; set; } = AnalyticsProtocolEnum.Rest;

        /// <summary>
        /// Operation.
        /// </summary>
        public string Operation { get; set; } = String.Empty;

        /// <summary>
        /// Container id.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Container name.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Object key; null when not captured or not valid UTF-8.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string? Key { get; set; } = null;

        /// <summary>
        /// Object key bytes as standard base64, present only when the key is not valid UTF-8 (M24.6).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64
        {
            get
            {
                return _KeyBase64 ?? RedisKeyJsonConverter.GetKeyBase64(Key);
            }
            set
            {
                _KeyBase64 = value;
            }
        }

        /// <summary>
        /// Status class.
        /// </summary>
        public AnalyticsStatusClassEnum StatusClass { get; set; } = AnalyticsStatusClassEnum.Success;

        /// <summary>
        /// HTTP status, or 0.
        /// </summary>
        public int StatusCode { get; set; } = 0;

        /// <summary>
        /// Time to first byte.
        /// </summary>
        public double TtfbMs { get; set; } = 0;

        /// <summary>
        /// Total time.
        /// </summary>
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// Request bytes.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response bytes.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Client address or library; null when not captured.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Client { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSlowRequestEntry()
        {
        }

        #endregion

        #region Private-Members

        private string? _KeyBase64 = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set <c>Key</c> and <c>KeyBase64</c> from key bytes per the M24 rule.
        /// </summary>
        /// <param name="key">Key bytes, or null for none.</param>
        public void SetKey(byte[]? key)
        {
            if (key == null)
            {
                Key = null;
                KeyBase64 = null;
                return;
            }
            Key = RedisKeyCodec.Decode(key);
            KeyBase64 = null;
        }

        #endregion
    }
}
