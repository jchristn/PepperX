namespace PepperX.Core.Responses
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Serialization;

    /// <summary>
    /// The result of setting, changing, or clearing an object's expiry.
    /// </summary>
    public class ObjectExpiryResponse : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Object key; <c>""</c> is the empty key (D40). Written as JSON null for a key that is not valid UTF-8, whose
        /// bytes are then in <see cref="KeyBase64"/> (M24.6).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The key's bytes in standard base64 when the key is not valid UTF-8; absent for a text key (M24.6).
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
        /// Backing extent identifier. The extent is unchanged by an expiry update.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Whether the change was applied. False when a condition was not met.
        /// </summary>
        public bool Applied { get; set; } = false;

        /// <summary>
        /// The expiry before the call, or null if there was none.
        /// </summary>
        public DateTime? PreviousExpiresUtc { get; set; } = null;

        /// <summary>
        /// The expiry after the call, or null if the object never expires.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Private-Members

        private string? _KeyBase64 = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty response.
        /// </summary>
        public ObjectExpiryResponse()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply <see cref="KeyBase64"/> in preference to <see cref="Key"/> once the object is read (M24.6).
        /// </summary>
        void IJsonOnDeserialized.OnDeserialized()
        {
            Key = RedisKeyJsonConverter.ResolveKey(Key, _KeyBase64) ?? String.Empty;
            _KeyBase64 = null;
        }

        #endregion
    }
}
