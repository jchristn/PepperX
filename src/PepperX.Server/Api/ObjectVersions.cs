namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;

    /// <summary>
    /// Object versioning on the REST, WebSocket, and MCP surfaces (S3_VERSIONING_PLAN.md V9, V10, and the Appendix REST
    /// contract): version ID parsing, version reads that answer delete markers and unknown versions, and the JSON
    /// shapes every protocol returns.
    /// </summary>
    public static class ObjectVersions
    {
        #region Public-Members

        /// <summary>
        /// Response header naming the version a write created, a read returned, or a delete created or removed
        /// (<c>null</c> for a null version).
        /// </summary>
        public const string VersionIdHeader = "x-pepperx-version-id";

        /// <summary>
        /// Response header, <c>true</c> when the version a delete created or removed, or a read named, is a delete marker.
        /// </summary>
        public const string DeleteMarkerHeader = "x-pepperx-delete-marker";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read an optional version ID argument: absent or empty is none; <c>null</c> names the null version; anything
        /// else must be a generated version ID.
        /// </summary>
        /// <param name="value">The argument as given.</param>
        /// <returns>The version ID, or null when none was given.</returns>
        /// <exception cref="ArgumentException">The value is neither <c>null</c> nor a generated version ID.</exception>
        public static string? Parse(string? value)
        {
            if (String.IsNullOrEmpty(value)) return null;
            if (VersionIdGenerator.IsNullVersion(value) || VersionIdGenerator.IsValid(value)) return value;
            throw new ArgumentException("Invalid version ID '" + value + "': give a version ID from a listing or a write, or null for the null version.");
        }

        /// <summary>
        /// Parse a requested versioning state.
        /// </summary>
        /// <param name="state">State name: <c>Enabled</c> or <c>Suspended</c> (<c>Unversioned</c> parses, and is refused by
        /// the service once the container has been versioned).</param>
        /// <returns>The state.</returns>
        /// <exception cref="ArgumentException">The state is missing or not a versioning state.</exception>
        public static ContainerVersioningStateEnum ParseState(string? state)
        {
            if (String.IsNullOrWhiteSpace(state)) throw new ArgumentException("State is required: Enabled or Suspended.");
            ContainerVersioningStateEnum parsed;
            if (!Enum.TryParse(state.Trim(), true, out parsed) || !Enum.IsDefined(parsed) || Int32.TryParse(state.Trim(), out _))
                throw new ArgumentException("State '" + state + "' is not a versioning state: use Enabled or Suspended.");
            return parsed;
        }

        /// <summary>
        /// Open one version of an object for reading, answering what is not readable: an unknown version is
        /// <see cref="ApiErrorEnum.NoSuchVersion"/> (404) and a delete marker is <see cref="ApiErrorEnum.MethodNotAllowed"/>
        /// (405), both as a <see cref="VersionNotReadableException"/>.
        /// </summary>
        /// <param name="reads">Read service.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="offset">Optional payload byte offset.</param>
        /// <param name="count">Optional byte count.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The read handle; the caller disposes it.</returns>
        /// <exception cref="VersionNotReadableException">The version does not exist or is a delete marker.</exception>
        public static async Task<ObjectReadHandle> OpenAsync(ObjectReadService reads, string container, string key, string versionId, long? offset, long? count, CancellationToken token)
        {
            if (reads == null) throw new ArgumentNullException(nameof(reads));
            ObjectReadHandle? handle = await reads.ReadVersionAsync(container, key, versionId, offset, count, token).ConfigureAwait(false);
            if (handle == null)
            {
                ObjectMetadata? metadata = await reads.ReadVersionMetadataAsync(container, key, versionId, token).ConfigureAwait(false);
                if (metadata != null && metadata.IsDeleteMarker) throw VersionNotReadableException.Marker(key, versionId);
                throw VersionNotReadableException.Unknown(key, versionId);
            }

            if (handle.Extent.IsDeleteMarker || handle.Extent.State == ExtentStateEnum.DeleteMarker)
            {
                await handle.DisposeAsync().ConfigureAwait(false);
                throw VersionNotReadableException.Marker(key, versionId);
            }

            return handle;
        }

        /// <summary>
        /// Read one version's metadata. A delete marker's metadata is returned (with <c>IsDeleteMarker</c> true); the
        /// caller decides whether a marker is an answer (metadata) or an error (a read of its bytes).
        /// </summary>
        /// <param name="reads">Read service.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata.</returns>
        /// <exception cref="VersionNotReadableException">The key has no version with that ID (404).</exception>
        public static async Task<ObjectMetadata> MetadataAsync(ObjectReadService reads, string container, string key, string versionId, CancellationToken token)
        {
            if (reads == null) throw new ArgumentNullException(nameof(reads));
            ObjectMetadata? metadata = await reads.ReadVersionMetadataAsync(container, key, versionId, token).ConfigureAwait(false);
            if (metadata == null) throw VersionNotReadableException.Unknown(key, versionId);
            return metadata;
        }

        /// <summary>
        /// The version page every protocol returns for a version listing (Appendix: REST contract).
        /// </summary>
        /// <param name="result">The engine's page.</param>
        /// <param name="onlyKey">When given, keep only the versions of this one key (the listing was made with the key as
        /// its prefix). The key sorts before every longer key it prefixes, so its versions come first: once a page
        /// reaches another key, the key's versions are complete and the filtered page is not truncated.</param>
        /// <returns>The page.</returns>
        public static VersionPage ToPage(ObjectVersionEnumerationResult result, string? onlyKey = null)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            VersionPage page = new VersionPage
            {
                Prefix = result.Prefix,
                Delimiter = result.Delimiter,
                KeyMarker = result.KeyMarker,
                VersionIdMarker = result.VersionIdMarker,
                NextKeyMarker = result.NextKeyMarker,
                NextVersionIdMarker = result.NextVersionIdMarker,
                MaxResults = result.MaxResults,
                IsTruncated = result.IsTruncated,
                CommonPrefixes = onlyKey == null ? new List<string>(result.CommonPrefixes) : new List<string>()
            };

            bool passedKey = false;
            foreach (ObjectVersion version in result.Versions)
            {
                if (onlyKey != null && !String.Equals(version.Key, onlyKey, StringComparison.Ordinal))
                {
                    passedKey = true;
                    continue;
                }
                page.Versions.Add(VersionEntry.From(version));
            }

            if (onlyKey != null && (passedKey || result.CommonPrefixes.Count > 0))
            {
                page.IsTruncated = false;
                page.NextKeyMarker = null;
                page.NextVersionIdMarker = null;
            }

            return page;
        }

        #endregion
    }

    /// <summary>
    /// A version that cannot be read: unknown (404 <c>NoSuchVersion</c>) or a delete marker (405
    /// <c>MethodNotAllowed</c>, with <c>x-pepperx-delete-marker: true</c> on REST).
    /// </summary>
    public sealed class VersionNotReadableException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// True when the version is a delete marker.
        /// </summary>
        public bool IsDeleteMarker { get; }

        /// <summary>
        /// The version ID asked for.
        /// </summary>
        public string VersionId { get; }

        #endregion

        #region Constructors-and-Factories

        private VersionNotReadableException(ApiErrorEnum error, int status, string message, bool isDeleteMarker, string versionId)
            : base(error, status, message)
        {
            IsDeleteMarker = isDeleteMarker;
            VersionId = versionId;
        }

        /// <summary>
        /// The key has no version with the ID.
        /// </summary>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <returns>The exception.</returns>
        public static VersionNotReadableException Unknown(string key, string versionId)
        {
            return new VersionNotReadableException(ApiErrorEnum.NoSuchVersion, 404, "Object '" + Display(key) + "' has no version '" + versionId + "'.", false, versionId);
        }

        /// <summary>
        /// The version is a delete marker, which has no content.
        /// </summary>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <returns>The exception.</returns>
        public static VersionNotReadableException Marker(string key, string versionId)
        {
            return new VersionNotReadableException(ApiErrorEnum.MethodNotAllowed, 405, "Version '" + versionId + "' of object '" + Display(key) + "' is a delete marker and has no content.", true, versionId);
        }

        #endregion

        #region Private-Methods

        private static string Display(string key)
        {
            return PepperX.Core.DataTypes.RedisKeyCodec.IsText(key) ? key : "base64:" + PepperX.Core.DataTypes.RedisKeyCodec.ToBase64(key);
        }

        #endregion
    }

    /// <summary>
    /// A container's versioning state, as <c>GET</c> and <c>PUT /v1.0/containers/{container}/versioning</c> carry it.
    /// </summary>
    public sealed class VersioningStateBody
    {
        /// <summary>
        /// <c>Unversioned</c>, <c>Enabled</c>, or <c>Suspended</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? State { get; set; } = null;

        /// <summary>
        /// The state of a container.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>The body.</returns>
        public static VersioningStateBody From(ContainerResponse container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            return new VersioningStateBody { State = container.VersioningState.ToString() };
        }
    }

    /// <summary>
    /// A container's version retention, as <c>GET</c> and <c>PUT /v1.0/containers/{container}/retention</c> carry it. A
    /// <c>PUT</c> replaces all three values; null clears a number.
    /// </summary>
    public sealed class RetentionBody
    {
        /// <summary>
        /// Days after which a noncurrent version is removed (1 to 36500), or null for never.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? NoncurrentVersionExpirationDays { get; set; } = null;

        /// <summary>
        /// Newest noncurrent versions of each key always kept (1 to 100), or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>
        /// Remove a delete marker that is the only remaining version of its key.
        /// </summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>
        /// The retention of a container.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>The body.</returns>
        public static RetentionBody From(ContainerResponse container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            return new RetentionBody
            {
                NoncurrentVersionExpirationDays = container.NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = container.NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = container.ExpiredObjectDeleteMarkerCleanup
            };
        }

        /// <summary>
        /// Validate and convert to the stored settings.
        /// </summary>
        /// <returns>Settings.</returns>
        /// <exception cref="ArgumentException">A value is out of range.</exception>
        public ContainerRetentionSettings ToSettings()
        {
            if (NoncurrentVersionExpirationDays.HasValue
                && (NoncurrentVersionExpirationDays.Value < ContainerRetentionSettings.MinNoncurrentVersionExpirationDays || NoncurrentVersionExpirationDays.Value > ContainerRetentionSettings.MaxNoncurrentVersionExpirationDays))
                throw new ArgumentException("NoncurrentVersionExpirationDays must be from " + ContainerRetentionSettings.MinNoncurrentVersionExpirationDays + " to " + ContainerRetentionSettings.MaxNoncurrentVersionExpirationDays + ", or null.");
            if (NewerNoncurrentVersions.HasValue
                && (NewerNoncurrentVersions.Value < ContainerRetentionSettings.MinNewerNoncurrentVersions || NewerNoncurrentVersions.Value > ContainerRetentionSettings.MaxNewerNoncurrentVersions))
                throw new ArgumentException("NewerNoncurrentVersions must be from " + ContainerRetentionSettings.MinNewerNoncurrentVersions + " to " + ContainerRetentionSettings.MaxNewerNoncurrentVersions + ", or null.");
            return new ContainerRetentionSettings
            {
                NoncurrentVersionExpirationDays = NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = ExpiredObjectDeleteMarkerCleanup
            };
        }
    }

    /// <summary>
    /// A version listing request (<c>POST .../versions/enumerate</c>, the WebSocket <c>ObjectVersionList</c> body).
    /// </summary>
    public sealed class VersionListRequest
    {
        /// <summary>
        /// Only keys that start with this prefix.
        /// </summary>
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// Roll keys up to the first occurrence of this delimiter after the prefix into <c>CommonPrefixes</c>.
        /// </summary>
        public string? Delimiter { get; set; } = null;

        /// <summary>
        /// Start after this key (the previous page's <c>NextKeyMarker</c>).
        /// </summary>
        public string? KeyMarker { get; set; } = null;

        /// <summary>
        /// With <see cref="KeyMarker"/>, start after this version of that key (the previous page's
        /// <c>NextVersionIdMarker</c>).
        /// </summary>
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>
        /// Versions and common prefixes per page, 1 to 1000; default 1000.
        /// </summary>
        public int? MaxResults { get; set; } = null;

        /// <summary>
        /// Convert to the engine query.
        /// </summary>
        /// <returns>The query.</returns>
        /// <exception cref="ArgumentException">MaxResults is out of range, or VersionIdMarker is given without KeyMarker.</exception>
        public ObjectVersionEnumerationQuery ToQuery()
        {
            if (MaxResults.HasValue && (MaxResults.Value < 1 || MaxResults.Value > ObjectVersionEnumerationQuery.MaxPageSize))
                throw new ArgumentException("MaxResults must be from 1 to " + ObjectVersionEnumerationQuery.MaxPageSize + ".");
            if (!String.IsNullOrEmpty(VersionIdMarker) && String.IsNullOrEmpty(KeyMarker))
                throw new ArgumentException("VersionIdMarker needs KeyMarker.");
            ObjectVersionEnumerationQuery query = new ObjectVersionEnumerationQuery
            {
                Prefix = String.IsNullOrEmpty(Prefix) ? null : Prefix,
                Delimiter = String.IsNullOrEmpty(Delimiter) ? null : Delimiter,
                KeyMarker = String.IsNullOrEmpty(KeyMarker) ? null : KeyMarker,
                VersionIdMarker = String.IsNullOrEmpty(VersionIdMarker) ? null : VersionIdMarker
            };
            if (MaxResults.HasValue) query.MaxResults = MaxResults.Value;
            return query;
        }
    }

    /// <summary>
    /// One page of a container's versions and delete markers (Appendix: REST contract). <c>Versions</c> is the last
    /// member.
    /// </summary>
    public sealed class VersionPage
    {
        /// <summary>
        /// The prefix asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Prefix { get; set; } = null;

        /// <summary>
        /// The delimiter asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Delimiter { get; set; } = null;

        /// <summary>
        /// The key marker asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? KeyMarker { get; set; } = null;

        /// <summary>
        /// The version ID marker asked for, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? VersionIdMarker { get; set; } = null;

        /// <summary>
        /// The key marker of the next page, or null on the last page.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? NextKeyMarker { get; set; } = null;

        /// <summary>
        /// The version ID marker of the next page, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? NextVersionIdMarker { get; set; } = null;

        /// <summary>
        /// Entries per page.
        /// </summary>
        public int MaxResults { get; set; } = ObjectVersionEnumerationQuery.MaxPageSize;

        /// <summary>
        /// True when there is another page.
        /// </summary>
        public bool IsTruncated { get; set; } = false;

        /// <summary>
        /// Keys rolled up by the delimiter.
        /// </summary>
        public List<string> CommonPrefixes { get; set; } = new List<string>();

        /// <summary>
        /// Versions and delete markers in key order (byte order of the UTF-8 key), newest first within a key.
        /// </summary>
        public List<VersionEntry> Versions { get; set; } = new List<VersionEntry>();
    }

    /// <summary>
    /// One version or delete marker in a version page.
    /// </summary>
    public sealed class VersionEntry
    {
        /// <summary>
        /// Object key; JSON null for a key that is not valid UTF-8, whose bytes are then in <see cref="KeyBase64"/>.
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The key's bytes in base64 when the key is not valid UTF-8; absent otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// Version ID, or <c>null</c> (the string) for a null version.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// True for the newest version of the key.
        /// </summary>
        public bool IsLatest { get; set; } = false;

        /// <summary>
        /// True for a delete marker.
        /// </summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>
        /// Payload size in bytes; zero for a delete marker.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// ETag (the payload's MD5, or <c>hex-N</c> for a multipart object); null for a delete marker.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Lowercase hex SHA-256 of the payload; null for a delete marker.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Sha256 { get; set; } = null;

        /// <summary>
        /// Content type, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Data type name (<c>String</c>, <c>Hash</c>, ...).
        /// </summary>
        public string ValueType { get; set; } = ValueTypeEnum.String.ToString();

        /// <summary>
        /// The version's position in its key's version order (larger is newer).
        /// </summary>
        public long VersionSequence { get; set; } = 0;

        /// <summary>
        /// UTC time the version was written.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time the version became noncurrent, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? NoncurrentSinceUtc { get; set; } = null;

        /// <summary>
        /// Expiry of a current version, or null; absent when null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Build an entry from the engine's version.
        /// </summary>
        /// <param name="version">Version.</param>
        /// <returns>Entry.</returns>
        public static VersionEntry From(ObjectVersion version)
        {
            if (version == null) throw new ArgumentNullException(nameof(version));
            bool marker = version.IsDeleteMarker;
            return new VersionEntry
            {
                Key = version.Key,
                KeyBase64 = RedisKeyJsonConverter.GetKeyBase64(version.Key),
                VersionId = version.VersionId,
                IsLatest = version.IsLatest,
                IsDeleteMarker = marker,
                SizeBytes = marker ? 0 : version.SizeBytes,
                Etag = marker ? null : (version.Etag ?? version.Md5),
                Sha256 = marker || String.IsNullOrEmpty(version.Sha256) ? null : version.Sha256,
                ContentType = marker ? null : version.ContentType,
                ValueType = version.ValueType.ToString(),
                VersionSequence = version.VersionSequence,
                CreatedUtc = version.LastModifiedUtc,
                NoncurrentSinceUtc = version.NoncurrentSinceUtc,
                ExpiresUtc = version.ExpiresUtc
            };
        }
    }

    /// <summary>
    /// The answer to a restore: version <see cref="SourceVersionId"/> of <see cref="Key"/> was copied to the new current
    /// version <see cref="VersionId"/>.
    /// </summary>
    public sealed class RestoreVersionResult
    {
        /// <summary>
        /// Object key; JSON null for a key that is not valid UTF-8 (see <see cref="KeyBase64"/>).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The key's bytes in base64 when the key is not valid UTF-8; absent otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// The version copied.
        /// </summary>
        public string SourceVersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// The new current version.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// Build a result.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="sourceVersionId">Version copied.</param>
        /// <param name="versionId">New version.</param>
        /// <returns>Result.</returns>
        public static RestoreVersionResult Create(string key, string sourceVersionId, string versionId)
        {
            return new RestoreVersionResult
            {
                Key = key,
                KeyBase64 = RedisKeyJsonConverter.GetKeyBase64(key),
                SourceVersionId = sourceVersionId,
                VersionId = String.IsNullOrEmpty(versionId) ? Constants.NullVersionId : versionId
            };
        }
    }
}
