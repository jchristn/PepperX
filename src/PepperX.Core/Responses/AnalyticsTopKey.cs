namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// A frequently accessed key (M25.6). The key follows the M24 <c>Key</c>/<c>KeyBase64</c> rule.
    /// </summary>
    public class AnalyticsTopKey
    {
        #region Public-Members

        /// <summary>
        /// Container id.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Object key; null when not valid UTF-8.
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
        /// Estimated accesses (sampled, scaled by the sample rate).
        /// </summary>
        public long EstimatedCount { get; set; } = 0;

        /// <summary>
        /// Most the estimate can overcount.
        /// </summary>
        public long ErrorBound { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsTopKey()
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
