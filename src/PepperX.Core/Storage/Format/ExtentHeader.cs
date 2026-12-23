namespace PepperX.Core.Storage.Format
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;

    /// <summary>
    /// The self-describing header of an extent file. It carries everything needed to rebuild the extent's
    /// database row and its labels, tags, and freeform metadata object, so a database can be fully rehydrated
    /// from raw storage.
    /// </summary>
    public class ExtentHeader : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// Extent identifier.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Owning container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Owning container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Object key (the key string, <see cref="PepperX.Core.DataTypes.RedisKeyCodec"/>). Written as JSON null for
        /// a key that is not valid UTF-8, whose bytes travel in <see cref="KeyBase64"/> (M24-06).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key
        {
            get
            {
                return _Key;
            }
            set
            {
                _Key = value ?? String.Empty;
            }
        }

        /// <summary>
        /// The key's bytes in standard base64 when the key is not valid UTF-8; absent (null) for a text key. A
        /// reader prefers it to <see cref="Key"/>. Additive to the PXE1 header: files written before it carry only
        /// <c>Key</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64
        {
            get
            {
                return _KeyBase64 ?? RedisKeyJsonConverter.GetKeyBase64(_Key);
            }
            set
            {
                _KeyBase64 = value;
            }
        }

        /// <summary>
        /// Content type of the payload. May be null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Payload size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Lowercase hex SHA-256 of the payload.
        /// </summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>
        /// Lowercase hex MD5 of the payload (the content hash used to derive the S3 ETag). May be null
        /// for extents written before MD5 was recorded.
        /// </summary>
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Persisted S3 ETag for a multipart-assembled object (<c>digest-N</c>). Null for single-part
        /// objects. Stored in the header so a full rebuild restores it.
        /// </summary>
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Labels attached to the extent. Never null.
        /// </summary>
        public List<string> Labels
        {
            get
            {
                return _Labels;
            }
            set
            {
                _Labels = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Tags attached to the extent. Never null.
        /// </summary>
        public Dictionary<string, string> Tags
        {
            get
            {
                return _Tags;
            }
            set
            {
                _Tags = value ?? new Dictionary<string, string>();
            }
        }

        /// <summary>
        /// Freeform JSON metadata object or array. May be null.
        /// </summary>
        public object? Object { get; set; } = null;

        /// <summary>
        /// Absolute UTC expiry stamped at write time, or null when the object was written without one.
        /// Additive to the PXE1 header: readers that predate it ignore the field, and files that predate it
        /// read as null. A later expiry change is recorded in an <see cref="PepperX.Core.Storage.ExtentExpiryRecord"/> sidecar,
        /// which overrides this value.
        /// </summary>
        public DateTime? ExpiresUtc
        {
            get
            {
                return _ExpiresUtc;
            }
            set
            {
                // JSON deserialization yields a local-kind value for a timestamp with an offset; comparisons
                // against DateTime.UtcNow ignore Kind, so normalize here or a live object can look expired.
                _ExpiresUtc = value.HasValue ? PepperX.Core.Models.ObjectExpiry.ToUtc(value.Value) : (DateTime?)null;
            }
        }

        /// <summary>
        /// UTC creation timestamp.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The value's type (version 2). Version 1 files are strings and read as <see cref="ValueTypeEnum.String"/>.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// The key's version when the file was written (version 2), or 0.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// Member count of a structured value (version 2), or 0.
        /// </summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// Accounted member bytes of a structured value (version 2), or 0.
        /// </summary>
        public long MemberBytes { get; set; } = 0;

        /// <summary>
        /// Informational encoding hint, or null.
        /// </summary>
        public string? EncodingHint { get; set; } = null;

        /// <summary>
        /// For a structured-value snapshot (one extent per snapshot, D37), the live value's extent identifier; the
        /// snapshot's own identifier is <see cref="ExtentId"/>. Null for strings and for snapshots written before
        /// v0.2.0 M8A, whose file was named after the live extent.
        /// </summary>
        public string? SourceExtentId { get; set; } = null;

        /// <summary>
        /// Object versioning (V5): the version ID of the object version this file holds (a generated ID in an enabled
        /// container, <c>"null"</c> in a suspended one), so rehydration can rebuild version chains. Null (not written)
        /// for a file written in an unversioned container, which reads as the <c>"null"</c> version.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// The object's user metadata, content headers, checksum, and part layout (S06), so rehydration rebuilds them.
        /// Null (not written) when the object has none. Additive to the PXE1 header: a file written before it reads as
        /// null, and a node that predates it ignores the property (unknown JSON properties are skipped).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PepperX.Core.Models.ObjectAttributes? Attributes { get; set; } = null;

        /// <summary>
        /// The object's stable identity (OQ9), so a rebuild keeps object IDs (NFS file handles and SMB file IDs). Zero (not
        /// written) in a file written before 0.7.0, which a rebuild gives a new object ID.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// What the file holds: one object version's whole content, or a data extent that only pieces name. Null (not
        /// written) means <see cref="ExtentRoleEnum.Object"/>, which is what every file written before 0.7.0 holds.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        [JsonConverter(typeof(JsonStringEnumConverter<ExtentRoleEnum>))]
        public ExtentRoleEnum? Role { get; set; } = null;

        /// <summary>
        /// The object's POSIX attributes when they differ from the defaults (0644, owner and group 0), so a rebuild restores
        /// them. Null (not written) for the defaults. The change counter is <see cref="Version"/>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PepperX.Core.Models.PosixAttributes? Posix { get; set; } = null;

        /// <summary>
        /// Format version of the file: set from the file's prefix when read; written as
        /// <see cref="ExtentFormatConstants.StringFormatVersion"/> for strings and
        /// <see cref="ExtentFormatConstants.FormatVersion"/> for structured values.
        /// </summary>
        public int FormatVersion { get; set; } = ExtentFormatConstants.StringFormatVersion;

        #endregion

        #region Private-Members

        private DateTime? _ExpiresUtc = null;
        private string _Key = String.Empty;
        private string? _KeyBase64 = null;

        private List<string> _Labels = new List<string>();
        private Dictionary<string, string> _Tags = new Dictionary<string, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty extent header.
        /// </summary>
        public ExtentHeader()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply <see cref="KeyBase64"/> in preference to <see cref="Key"/> once a header is read.
        /// </summary>
        void IJsonOnDeserialized.OnDeserialized()
        {
            _Key = RedisKeyJsonConverter.ResolveKey(_Key, _KeyBase64) ?? String.Empty;
            _KeyBase64 = null;
        }

        #endregion
    }
}
