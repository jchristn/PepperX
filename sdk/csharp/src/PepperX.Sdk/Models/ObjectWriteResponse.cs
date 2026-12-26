namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The result of writing (creating or replacing) an object.
    /// </summary>
    public class ObjectWriteResponse
    {
        #region Public-Members

        /// <summary>Identifier of the extent that now backs the key.</summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>The key when its bytes are valid UTF-8 text (<c>""</c> is the empty key); null for a binary key, which
        /// <see cref="KeyBase64"/> carries.</summary>
        public string? Key { get; set; } = String.Empty;

        /// <summary>Standard base64 of the key bytes when the key is not valid UTF-8; otherwise null.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>The key bytes, from <see cref="KeyBase64"/> when present and otherwise from <see cref="Key"/>;
        /// null when neither is set.</summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return PepperXKey.FromWire(Key, KeyBase64);
            }
        }

        /// <summary>Owning container identifier.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Payload size in bytes.</summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>Lowercase hex SHA-256 of the payload.</summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>Content type of the payload. May be null.</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>Whether the write replaced an existing object.</summary>
        public bool Replaced { get; set; } = false;

        /// <summary>UTC expiry, or null when the object never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Lowercase hex MD5 of the payload, when the server reports it.</summary>
        public string? Md5 { get; set; } = null;

        /// <summary>Type of the value written.</summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>The version ID the write created, or <c>"null"</c> in an unversioned or suspended container.</summary>
        public string VersionId { get; set; } = "null";

        /// <summary>Version of the value after the write; zero when the key was deleted.</summary>
        public long Version { get; set; } = 0;

        /// <summary>Member count of a structured value after the write.</summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// True when a structured write carried no members, so the key was deleted (Redis never keeps an empty
        /// hash, list, set, or sorted set).
        /// </summary>
        public bool Deleted { get; set; } = false;

        /// <summary>
        /// The object's file attributes after the write (object ID, mode, owner, group, link count, times, change counter,
        /// Windows attributes); null for a structured value or a server that does not report them.
        /// </summary>
        public FileAttributes? FileAttributes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty write response.
        /// </summary>
        public ObjectWriteResponse()
        {
        }

        #endregion
    }
}
