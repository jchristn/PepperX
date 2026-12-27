namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;

    /// <summary>
    /// One object in a backup's metadata export (D37): its identity and metadata as they were when the backup was
    /// taken, and the extent the backup references for it. For a string the extent is the object's own extent; for
    /// a structured value it is the snapshot extent written (or found current) at backup time.
    /// </summary>
    public class BackupObjectRecord : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// Container identifier when the backup was taken.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Container name when the backup was taken.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Object key. In the export it is JSON null for a key that is not valid UTF-8, whose bytes are in
        /// <see cref="KeyBase64"/> (M24-06).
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
        /// The key's bytes in standard base64 when the key is not valid UTF-8; absent for a text key. Restore and
        /// <c>rehydrate --from-backup</c> prefer it to <see cref="Key"/>.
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
        /// The extent the backup references: the string's extent or the structured value's snapshot.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// For a structured value, the live extent the snapshot was taken from; null for a string.
        /// </summary>
        public string? LiveExtentId { get; set; } = null;

        /// <summary>
        /// The extent that owns the file (the referenced extent itself, or the one a restored object shares).
        /// </summary>
        public string FileExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Driver-relative location of the file.
        /// </summary>
        public string StorageLocation { get; set; } = String.Empty;

        /// <summary>
        /// Storage driver that holds the file. Null in a backup taken before storage nodes existed: the driver that new extents are
        /// written with.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StorageDriverTypeEnum? StorageDriver { get; set; } = null;

        /// <summary>
        /// Value type.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// Payload bytes (a string's size, or a structured value's member bytes).
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Bytes of the referenced file's payload (for a structured value, the snapshot's encoded size).
        /// </summary>
        public long FileBytes { get; set; } = 0;

        /// <summary>
        /// Lowercase hex SHA-256 of the referenced file's payload.
        /// </summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>
        /// Lowercase hex MD5 of a string's payload, or null.
        /// </summary>
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Persisted multipart ETag, or null.
        /// </summary>
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Content type, or null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Whether the object carries a freeform metadata object (stored in its file's header).
        /// </summary>
        public bool HasMetadataObject { get; set; } = false;

        /// <summary>
        /// Labels.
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
        /// Tags.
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
        /// UTC creation time of the object.
        /// </summary>
        public DateTime CreatedUtc
        {
            get
            {
                return _CreatedUtc;
            }
            set
            {
                _CreatedUtc = ObjectExpiry.ToUtc(value);
            }
        }

        /// <summary>
        /// Absolute UTC expiry, or null.
        /// </summary>
        public DateTime? ExpiresUtc
        {
            get
            {
                return _ExpiresUtc;
            }
            set
            {
                _ExpiresUtc = value.HasValue ? ObjectExpiry.ToUtc(value.Value) : null;
            }
        }

        /// <summary>
        /// The key's change counter when the backup was taken.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// Members of a structured value; zero for a string.
        /// </summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// Accounted member bytes of a structured value; zero for a string.
        /// </summary>
        public long MemberBytes { get; set; } = 0;

        /// <summary>
        /// Encoding hint, or null.
        /// </summary>
        public string? EncodingHint { get; set; } = null;

        /// <summary>
        /// Object versioning (V5): the version ID (<c>"null"</c> for the null version).
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// Object versioning (V5): the version order number when the backup was taken (newer is larger); zero in an
        /// export written before versioning.
        /// </summary>
        public long VersionSequence { get; set; } = 0;

        /// <summary>
        /// Object versioning (V5): the version's state (<see cref="ExtentStateEnum.Active"/> for the current version,
        /// <see cref="ExtentStateEnum.Noncurrent"/>, or <see cref="ExtentStateEnum.DeleteMarker"/>).
        /// </summary>
        public ExtentStateEnum State { get; set; } = ExtentStateEnum.Active;

        /// <summary>
        /// Object versioning (V5): true for a delete marker (no file, no payload).
        /// </summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>
        /// Object versioning (V5): UTC time a noncurrent version became noncurrent, or null.
        /// </summary>
        public DateTime? NoncurrentSinceUtc
        {
            get
            {
                return _NoncurrentSinceUtc;
            }
            set
            {
                _NoncurrentSinceUtc = value.HasValue ? ObjectExpiry.ToUtc(value.Value) : null;
            }
        }

        /// <summary>
        /// The object's user metadata, content headers, checksum, and part layout (S06) when the backup was taken, or
        /// null (not written) when it had none. A record from a backup taken before they existed reads as null, so its
        /// restore gives an object without them.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ObjectAttributes? Attributes { get; set; } = null;

        /// <summary>
        /// The object's ID (archive/FILE_PROTOCOLS_PLAN.md, "Identity"), or 0 (not written) in a record taken before 0.7.0.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// How the version's content is stored, or null (not written) for one whole extent, the form of every record taken
        /// before 0.7.0. A version with another form has no file of its own: its bytes are read through its row.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ContentFormEnum? ContentForm { get; set; } = null;

        /// <summary>
        /// The object's file attributes when the record was taken (archive/FILE_PROTOCOLS_PLAN.md FP1.9), or null (not written) for
        /// the defaults and in a record taken before 0.7.0. A restore or clone gives the object these attributes.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PosixAttributes? Posix { get; set; } = null;

        /// <summary>
        /// The bytes of an inline version (<see cref="ContentForm"/> Inline), in an export of format version 2 or later, or
        /// null (not written) otherwise. A restore into a database that has no row for the version reads them from here.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public byte[]? InlineContent { get; set; } = null;

        /// <summary>
        /// The piece list of a piece-list version (<see cref="ContentForm"/> Pieces), in an export of format version 2 or
        /// later, or null (not written) otherwise. The backup references every data extent named here, and a restore into a
        /// database that has no row for the version reads the bytes through this list.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<BackupPieceRecord>? Pieces { get; set; } = null;

        /// <summary>
        /// The freeform metadata object as UTF-8 JSON of an inline or piece-list version, which has no file whose header could
        /// hold it (archive/FILE_PROTOCOLS_PLAN.md FP4.9), or null (not written) otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public byte[]? MetadataObjectJson { get; set; } = null;

        /// <summary>
        /// The object's other names in its container (hard links, archive/FILE_PROTOCOLS_PLAN.md FP4.6), as full keys, in an export of
        /// format version 3 or later, or null (not written) for an object with one name. A restore of the record gives the
        /// restored object these names too, so a hard-linked file comes back as one object with every name.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Links { get; set; } = null;

        /// <summary>
        /// The pieces of a piece-list string a Memory-mode snapshot holds, each over the immutable in-memory payload it reads
        /// (archive/FILE_PROTOCOLS_PLAN.md FP4.5): the snapshot shares the bytes, as it shares a whole string's payload. Never
        /// serialized; null otherwise.
        /// </summary>
        [JsonIgnore]
        internal IReadOnlyList<ContentPiece>? HeldPieces { get; set; } = null;

        /// <summary>
        /// True when the record carries what a restore needs without the version's row: always for a whole-extent or
        /// structured record, and for an inline or piece-list record only with its content in the export.
        /// </summary>
        [JsonIgnore]
        public bool IsSelfContained
        {
            get
            {
                if (!ContentForm.HasValue || ContentForm.Value == ContentFormEnum.Extent) return true;
                if (ContentForm.Value == ContentFormEnum.Inline) return InlineContent != null;
                if (ContentForm.Value == ContentFormEnum.Pieces) return Pieces != null || HeldPieces != null;
                return true;
            }
        }

        #endregion

        #region Private-Members

        private string _Key = String.Empty;
        private string? _KeyBase64 = null;

        // JSON is read with local times. They are kept as UTC, or writing them again would move them by the offset of the zone.
        private DateTime _CreatedUtc = DateTime.UtcNow;
        private DateTime? _ExpiresUtc = null;
        private DateTime? _NoncurrentSinceUtc = null;
        private List<string> _Labels = new List<string>();
        private Dictionary<string, string> _Tags = new Dictionary<string, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty record.
        /// </summary>
        public BackupObjectRecord()
        {
        }

        /// <summary>
        /// Build a record from an extent row (a string's own extent, or a structured value's live row with the
        /// snapshot fields filled in by the caller).
        /// </summary>
        /// <param name="extent">Row.</param>
        /// <param name="containerName">Container name.</param>
        /// <returns>Record.</returns>
        public static BackupObjectRecord FromExtent(Extent extent, string containerName)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            return new BackupObjectRecord
            {
                ContainerId = extent.ContainerId,
                ContainerName = containerName ?? String.Empty,
                Key = extent.Key,
                ExtentId = extent.Id,
                FileExtentId = extent.FileExtentId ?? extent.Id,
                StorageLocation = extent.StorageLocation,
                StorageDriver = extent.StorageDriver,
                ValueType = extent.ValueType,
                SizeBytes = extent.SizeBytes,
                FileBytes = extent.SizeBytes,
                Sha256 = extent.Sha256,
                Md5 = extent.Md5,
                Etag = extent.Etag,
                ContentType = extent.ContentType,
                HasMetadataObject = extent.HasMetadataObject,
                Labels = new List<string>(extent.Labels),
                Tags = new Dictionary<string, string>(extent.Tags),
                CreatedUtc = extent.CreatedUtc,
                ExpiresUtc = extent.ExpiresUtc,
                Version = extent.Version,
                MemberCount = extent.MemberCount,
                MemberBytes = extent.MemberBytes,
                EncodingHint = extent.EncodingHint,
                VersionId = extent.VersionId,
                VersionSequence = extent.VersionSequence,
                State = extent.State == ExtentStateEnum.Noncurrent || extent.State == ExtentStateEnum.DeleteMarker ? extent.State : ExtentStateEnum.Active,
                IsDeleteMarker = extent.IsDeleteMarker,
                NoncurrentSinceUtc = extent.NoncurrentSinceUtc,
                Attributes = ObjectAttributes.CloneOrNull(extent.Attributes),
                ObjectId = extent.ObjectId,
                ContentForm = extent.ContentForm == ContentFormEnum.Extent ? null : extent.ContentForm,
                Posix = extent.Posix?.Clone(),
                MetadataObjectJson = extent.MetadataObjectJson
            };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The records of an object with several names (hard links), one for each name, each knowing the others.
        /// </summary>
        /// <param name="record">The object's record.</param>
        /// <param name="names">Every name of the object.</param>
        /// <returns>One record per name; the record itself, unchanged, when there are fewer than two names.</returns>
        internal static List<BackupObjectRecord> ForNames(BackupObjectRecord record, IReadOnlyCollection<string> names)
        {
            if (names.Count < 2) return new List<BackupObjectRecord> { record };
            List<BackupObjectRecord> records = new List<BackupObjectRecord>(names.Count);
            foreach (string name in names)
            {
                BackupObjectRecord one = (BackupObjectRecord)record.MemberwiseClone();
                one.Key = name;
                one.Links = new List<string>(names);
                one.Links.Remove(name);
                records.Add(one);
            }
            return records;
        }

        /// <summary>
        /// Apply <see cref="KeyBase64"/> in preference to <see cref="Key"/> once a record is read.
        /// </summary>
        void IJsonOnDeserialized.OnDeserialized()
        {
            _Key = RedisKeyJsonConverter.ResolveKey(_Key, _KeyBase64) ?? String.Empty;
            _KeyBase64 = null;
        }

        #endregion
    }
}
