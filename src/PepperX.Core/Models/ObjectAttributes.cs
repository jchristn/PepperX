namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// The per-object fields S3 clients rely on beyond the content type (S3_IMPROVEMENTS_PLAN.md S06, D2): user metadata
    /// (<c>x-amz-meta-*</c>), the standard content headers, the stored checksum, and the part layout of a multipart
    /// object. They are dedicated fields, kept apart from the freeform metadata object, and they belong to one version of
    /// an object, as its labels and tags do: a noncurrent version keeps its own. Only strings carry them (D9). A null
    /// <see cref="ObjectAttributes"/> on an extent, header, or record means the object has none of them, which is what
    /// every object written before they existed reads as. Not thread safe: a stored instance is replaced, never changed
    /// in place.
    /// </summary>
    public class ObjectAttributes
    {
        #region Public-Members

        /// <summary>
        /// User metadata: the name after <c>x-amz-meta-</c> (lowercase, as Amazon S3 stores it) to its value. Null when
        /// the object has none. At most <c>Storage.MaxUserMetadataBytes</c> UTF-8 bytes of names and values together;
        /// names beginning <c>pepperx-</c> are reserved for PepperX's own headers and refused.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? UserMetadata { get; set; } = null;

        /// <summary>
        /// <c>Content-Disposition</c>, as sent. Null when not set.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ContentDisposition { get; set; } = null;

        /// <summary>
        /// <c>Content-Encoding</c>, as sent. Null when not set.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ContentEncoding { get; set; } = null;

        /// <summary>
        /// <c>Content-Language</c>, as sent. Null when not set.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ContentLanguage { get; set; } = null;

        /// <summary>
        /// <c>Cache-Control</c>, as sent. Null when not set.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CacheControl { get; set; } = null;

        /// <summary>
        /// The <c>Expires</c> header, stored verbatim (Amazon S3 returns it as sent, even when it is not a valid date).
        /// Unrelated to the object's own expiry (<see cref="Extent.ExpiresUtc"/>). Null when not set.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ExpiresHeader { get; set; } = null;

        /// <summary>
        /// Algorithm of the stored checksum, or null when the object has none. Set together with
        /// <see cref="ChecksumValue"/> and <see cref="ChecksumType"/>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChecksumAlgorithmEnum? ChecksumAlgorithm { get; set; } = null;

        /// <summary>
        /// The stored checksum as Amazon S3 returns it: base64 of the digest, with a <c>-N</c> suffix for a
        /// <see cref="ChecksumTypeEnum.Composite"/> checksum. Null when the object has none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ChecksumValue { get; set; } = null;

        /// <summary>
        /// How the stored checksum was computed, or null when the object has none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChecksumTypeEnum? ChecksumType { get; set; } = null;

        /// <summary>
        /// The part layout of an object assembled by a multipart upload: the size in bytes of each part, in part
        /// order (part 1 first), summing to the object's size. Null for a single-part object, including every object
        /// completed before the layout was recorded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<long>? PartSizes { get; set; } = null;

        /// <summary>
        /// The checksum of each part (base64, the part's algorithm being <see cref="ChecksumAlgorithm"/>), in the order
        /// of <see cref="PartSizes"/>. Null when the parts carried no checksums; otherwise exactly as many entries as
        /// <see cref="PartSizes"/>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? PartChecksums { get; set; } = null;

        /// <summary>
        /// Number of parts in <see cref="PartSizes"/>; zero for a single-part object.
        /// </summary>
        [JsonIgnore]
        public int PartCount
        {
            get
            {
                return PartSizes == null ? 0 : PartSizes.Count;
            }
        }

        /// <summary>
        /// True when no field is set.
        /// </summary>
        [JsonIgnore]
        public bool IsEmpty
        {
            get
            {
                return (UserMetadata == null || UserMetadata.Count == 0)
                    && ContentDisposition == null
                    && ContentEncoding == null
                    && ContentLanguage == null
                    && CacheControl == null
                    && ExpiresHeader == null
                    && ChecksumAlgorithm == null
                    && ChecksumValue == null
                    && ChecksumType == null
                    && (PartSizes == null || PartSizes.Count == 0)
                    && (PartChecksums == null || PartChecksums.Count == 0);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty set of attributes.
        /// </summary>
        public ObjectAttributes()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Return <paramref name="attributes"/>, or null when it is null or empty, so an object with no attributes is
        /// always stored as null.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <returns>The same instance, or null.</returns>
        public static ObjectAttributes? NullIfEmpty(ObjectAttributes? attributes)
        {
            if (attributes == null || attributes.IsEmpty) return null;
            return attributes;
        }

        /// <summary>
        /// A deep copy.
        /// </summary>
        /// <returns>The copy.</returns>
        public ObjectAttributes Clone()
        {
            return new ObjectAttributes
            {
                UserMetadata = UserMetadata != null ? new Dictionary<string, string>(UserMetadata, StringComparer.Ordinal) : null,
                ContentDisposition = ContentDisposition,
                ContentEncoding = ContentEncoding,
                ContentLanguage = ContentLanguage,
                CacheControl = CacheControl,
                ExpiresHeader = ExpiresHeader,
                ChecksumAlgorithm = ChecksumAlgorithm,
                ChecksumValue = ChecksumValue,
                ChecksumType = ChecksumType,
                PartSizes = PartSizes != null ? new List<long>(PartSizes) : null,
                PartChecksums = PartChecksums != null ? new List<string>(PartChecksums) : null
            };
        }

        /// <summary>
        /// A deep copy of <paramref name="attributes"/>, or null when it is null or empty.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <returns>The copy, or null.</returns>
        public static ObjectAttributes? CloneOrNull(ObjectAttributes? attributes)
        {
            if (attributes == null || attributes.IsEmpty) return null;
            return attributes.Clone();
        }

        /// <summary>
        /// The attributes a copy that produces a single-part object keeps (S3 <c>CopyObject</c>, restoring a version
        /// as the current version): user metadata, content headers, and a <see cref="ChecksumTypeEnum.FullObject"/>
        /// checksum, which still describes the same bytes. The part layout and a
        /// <see cref="ChecksumTypeEnum.Composite"/> checksum describe the source's parts, so they are dropped, as the
        /// multipart ETag is.
        /// </summary>
        /// <param name="attributes">Source attributes, or null.</param>
        /// <returns>A new instance, or null when nothing is kept.</returns>
        public static ObjectAttributes? ForSinglePartCopy(ObjectAttributes? attributes)
        {
            if (attributes == null) return null;
            ObjectAttributes copy = attributes.Clone();
            copy.PartSizes = null;
            copy.PartChecksums = null;
            if (copy.ChecksumType != ChecksumTypeEnum.FullObject)
            {
                copy.ChecksumAlgorithm = null;
                copy.ChecksumValue = null;
                copy.ChecksumType = null;
            }
            return NullIfEmpty(copy);
        }

        /// <summary>
        /// The attributes a single-part copy keeps when its metadata is replaced (S3 <c>CopyObject</c> with
        /// <c>x-amz-metadata-directive: REPLACE</c>): only a <see cref="ChecksumTypeEnum.FullObject"/> checksum, which
        /// still describes the copied bytes. The user metadata and content headers come from the request instead.
        /// </summary>
        /// <param name="attributes">Source attributes, or null.</param>
        /// <returns>A new instance, or null when nothing is kept.</returns>
        public static ObjectAttributes? ForMetadataReplace(ObjectAttributes? attributes)
        {
            ObjectAttributes? copy = ForSinglePartCopy(attributes);
            if (copy == null) return null;
            copy.UserMetadata = null;
            copy.ContentDisposition = null;
            copy.ContentEncoding = null;
            copy.ContentLanguage = null;
            copy.CacheControl = null;
            copy.ExpiresHeader = null;
            return NullIfEmpty(copy);
        }

        /// <summary>
        /// The attributes kept when an object's bytes change in place (<c>APPEND</c>, <c>SETRANGE</c>, <c>INCR</c>, and
        /// the other in-place string commands, which keep labels and tags too): user metadata and content headers.
        /// The checksum and the part layout no longer describe the bytes, so they are dropped.
        /// </summary>
        /// <param name="attributes">Prior attributes, or null.</param>
        /// <returns>A new instance, or null when nothing is kept.</returns>
        public static ObjectAttributes? ForChangedPayload(ObjectAttributes? attributes)
        {
            if (attributes == null) return null;
            ObjectAttributes copy = attributes.Clone();
            copy.PartSizes = null;
            copy.PartChecksums = null;
            copy.ChecksumAlgorithm = null;
            copy.ChecksumValue = null;
            copy.ChecksumType = null;
            return NullIfEmpty(copy);
        }

        /// <summary>
        /// Size of the user metadata as Amazon S3 counts it against its 2 KB limit: the UTF-8 bytes of every name and
        /// value.
        /// </summary>
        /// <returns>Bytes; zero when there is none.</returns>
        public int UserMetadataBytes()
        {
            if (UserMetadata == null) return 0;
            int total = 0;
            foreach (KeyValuePair<string, string> entry in UserMetadata)
            {
                total += Encoding.UTF8.GetByteCount(entry.Key);
                total += entry.Value == null ? 0 : Encoding.UTF8.GetByteCount(entry.Value);
            }
            return total;
        }

        /// <summary>
        /// Bytes Memory mode accounts for these attributes against <c>Storage.Memory.MaxMemoryBytes</c>: 64, each string
        /// at twice its length plus 24, each user metadata entry at twice its name and value lengths plus 48, and each
        /// part at 8 plus its checksum.
        /// </summary>
        /// <returns>Bytes.</returns>
        public long AccountedBytes()
        {
            long total = 64;
            total += StringBytes(ContentDisposition);
            total += StringBytes(ContentEncoding);
            total += StringBytes(ContentLanguage);
            total += StringBytes(CacheControl);
            total += StringBytes(ExpiresHeader);
            total += StringBytes(ChecksumValue);
            if (UserMetadata != null)
            {
                foreach (KeyValuePair<string, string> entry in UserMetadata)
                    total += ((entry.Key.Length + (entry.Value == null ? 0 : entry.Value.Length)) * 2L) + 48;
            }
            if (PartSizes != null) total += 24 + (PartSizes.Count * 8L);
            if (PartChecksums != null)
            {
                total += 24;
                foreach (string checksum in PartChecksums) total += StringBytes(checksum);
            }
            return total;
        }

        /// <summary>
        /// Memory-mode accounted bytes of <paramref name="attributes"/> (<see cref="AccountedBytes()"/>), or zero when it
        /// is null.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <returns>Bytes.</returns>
        public static long AccountedBytes(ObjectAttributes? attributes)
        {
            return attributes == null ? 0 : attributes.AccountedBytes();
        }

        #endregion

        #region Private-Methods

        private static long StringBytes(string? value)
        {
            return value == null ? 0 : (value.Length * 2L) + 24;
        }

        #endregion
    }
}
