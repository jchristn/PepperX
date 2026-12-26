namespace PepperX.Core.Responses
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Result of writing (creating or replacing) an object.
    /// </summary>
    public class ObjectWriteResponse : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the extent that now backs the key.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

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
        /// Owning container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Payload size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Lowercase hex SHA-256 of the payload.
        /// </summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>
        /// Lowercase hex MD5 of the payload (the content hash used to derive the S3 ETag). May be null.
        /// </summary>
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Content type of the payload. May be null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Whether the write replaced an existing object (true) or created a new one (false).
        /// </summary>
        public bool Replaced { get; set; } = false;

        /// <summary>
        /// The value's data type.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// The key's version after the write.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// Absolute UTC expiry of the written object, or null when it never expires. Reflects the container
        /// default time-to-live when the write did not specify an expiry.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// The value's member count after a structured write (zero for a string).
        /// </summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// True when a structured write had no members, so the key was deleted instead of stored, as Redis never
        /// keeps an empty hash, list, set, or sorted set (D12).
        /// </summary>
        public bool Deleted { get; set; } = false;

        /// <summary>
        /// The object's file attributes after the write (object ID, mode, owner, group, link count, times, change counter, Windows
        /// attributes), or null for a structured value.
        /// </summary>
        public FileAttributes? FileAttributes { get; set; } = null;

        /// <summary>
        /// The version ID of the version the write created (D6): a generated 32-character ID in a container with
        /// versioning enabled, or <c>"null"</c> (<see cref="Constants.NullVersionId"/>, the default) in an unversioned
        /// or suspended container. Never null or empty; a null or empty assignment is coerced to <c>"null"</c>.
        /// </summary>
        public string VersionId
        {
            get
            {
                return _VersionId;
            }
            set
            {
                _VersionId = String.IsNullOrEmpty(value) ? Constants.NullVersionId : value;
            }
        }

        #endregion

        #region Private-Members

        private string? _KeyBase64 = null;
        private string _VersionId = Constants.NullVersionId;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an object write response.
        /// </summary>
        public ObjectWriteResponse()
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
