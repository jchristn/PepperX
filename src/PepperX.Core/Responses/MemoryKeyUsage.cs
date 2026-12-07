namespace PepperX.Core.Responses
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Serialization;

    /// <summary>
    /// One key in <c>GET /v1.0/admin/memory/top-keys</c>: what it costs in memory (the bytes <c>MEMORY USAGE</c>
    /// reports) and how recently it was used.
    /// </summary>
    public class MemoryKeyUsage : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// Container name.
        /// </summary>
        public string Container { get; set; } = String.Empty;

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
        /// Value type name (String, Hash, List, ...).
        /// </summary>
        public string ValueType { get; set; } = String.Empty;

        /// <summary>
        /// Accounted bytes of the entry (key, metadata, and value), as <c>MEMORY USAGE</c> reports.
        /// </summary>
        public long AccountedBytes { get; set; } = 0;

        /// <summary>
        /// Members of a structured value (1 for a string).
        /// </summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// Expiry, or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Seconds since the key was last accessed (<c>OBJECT IDLETIME</c>).
        /// </summary>
        public long IdleSeconds { get; set; } = 0;

        #endregion

        #region Private-Members

        private string? _KeyBase64 = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MemoryKeyUsage()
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
