namespace PepperX.Core.Storage.Manifest
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// One manifest record (FILE_PROTOCOLS_PLAN.md FP1.5, design/files/MULTIPROTOCOL_STORAGE_LAYOUT.md 8.5): what a rebuild
    /// needs about an object that its extent headers cannot say. Records are queued in the transaction that commits the
    /// change and written to segments on the storage nodes afterwards. The highest <see cref="ChangeCounter"/> for a version
    /// row wins; between a record and an extent header of the same object, the higher change counter wins. Not thread safe.
    /// </summary>
    public class ManifestRecord
    {
        #region Public-Members

        /// <summary>
        /// What the record says.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter<ManifestRecordKindEnum>))]
        public ManifestRecordKindEnum Kind { get; set; } = ManifestRecordKindEnum.Object;

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// The version row (its extent identifier).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? VersionRowId { get; set; } = null;

        /// <summary>
        /// The object's change counter after the change (<see cref="Extent.Version"/>).
        /// </summary>
        public long ChangeCounter { get; set; } = 0;

        /// <summary>
        /// Release only: the object has no current version any more.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Deleted { get; set; } = false;

        /// <summary>
        /// The key, base64 (keys are binary).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// Links only: every live name of the object, each the base64 of the key's bytes, in byte order; else null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? NamesBase64 { get; set; } = null;

        /// <summary>
        /// Version ID (<c>"null"</c> outside an enabled container).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// Content form.
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter<ContentFormEnum>))]
        public ContentFormEnum ContentForm { get; set; } = ContentFormEnum.Extent;

        /// <summary>
        /// Logical size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Content type, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// SHA-256 of the content when known (inline), or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Sha256 { get; set; } = null;

        /// <summary>
        /// MD5 of the content when known, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Entity tag stored on the row, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Inline content, base64, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? InlineBase64 { get; set; } = null;

        /// <summary>
        /// Base64 of the freeform metadata object's JSON, for inline content and a piece list; the file of a whole extent has it in
        /// its header.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? MetadataObjectBase64 { get; set; } = null;

        /// <summary>
        /// The piece list, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ManifestPiece>? Pieces { get; set; } = null;

        /// <summary>
        /// The single extent of a <see cref="ContentFormEnum.Extent"/> version whose attributes changed, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FileExtentId { get; set; } = null;

        /// <summary>
        /// POSIX attributes when not the defaults, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PosixAttributes? Posix { get; set; } = null;

        /// <summary>
        /// Object attributes (user metadata and content headers), or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ObjectAttributes? Attributes { get; set; } = null;

        /// <summary>
        /// Labels, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? Labels { get; set; } = null;

        /// <summary>
        /// Tags, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? Tags { get; set; } = null;

        /// <summary>
        /// When the version was created.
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
        /// Expiry, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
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

        #endregion

        #region Private-Members

        // JSON is read with local times. They are kept as UTC, or writing them again would move them by the offset of the zone.
        private DateTime _CreatedUtc = DateTime.UtcNow;
        private DateTime? _ExpiresUtc = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty record.
        /// </summary>
        public ManifestRecord()
        {
        }

        /// <summary>
        /// The object record of a version row being committed.
        /// </summary>
        /// <param name="extent">The version row, with its object ID and change counter assigned.</param>
        /// <param name="pieces">Its pieces, or null.</param>
        /// <returns>Record.</returns>
        public static ManifestRecord ForVersion(Extent extent, IReadOnlyList<ContentPiece>? pieces)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            ManifestRecord record = new ManifestRecord
            {
                Kind = ManifestRecordKindEnum.Object,
                ObjectId = extent.ObjectId,
                ContainerId = extent.ContainerId,
                VersionRowId = extent.Id,
                ChangeCounter = extent.Version,
                KeyBase64 = PepperX.Core.DataTypes.RedisKeyCodec.ToBase64(extent.Key),
                VersionId = extent.VersionId,
                ContentForm = extent.ContentForm,
                SizeBytes = extent.SizeBytes,
                ContentType = extent.ContentType,
                Sha256 = String.IsNullOrEmpty(extent.Sha256) ? null : extent.Sha256,
                Md5 = extent.Md5,
                Etag = extent.Etag,
                InlineBase64 = extent.InlineContent != null ? Convert.ToBase64String(extent.InlineContent) : null,
                MetadataObjectBase64 = extent.MetadataObjectJson != null ? Convert.ToBase64String(extent.MetadataObjectJson) : null,
                FileExtentId = extent.ContentForm == ContentFormEnum.Extent ? (extent.FileExtentId ?? extent.Id) : null,
                Posix = PosixAttributes.CloneOrNull(extent.Posix),
                Attributes = ObjectAttributes.CloneOrNull(extent.Attributes),
                Labels = extent.LabelsIfAny != null && extent.LabelsIfAny.Count > 0 ? new List<string>(extent.LabelsIfAny) : null,
                Tags = extent.TagsIfAny != null && extent.TagsIfAny.Count > 0 ? new Dictionary<string, string>(extent.TagsIfAny) : null,
                CreatedUtc = extent.CreatedUtc,
                ExpiresUtc = extent.ExpiresUtc
            };
            if (pieces != null)
            {
                record.Pieces = new List<ManifestPiece>(pieces.Count);
                foreach (ContentPiece piece in pieces) record.Pieces.Add(ManifestPiece.From(piece));
            }
            return record;
        }

        #endregion
    }
}
