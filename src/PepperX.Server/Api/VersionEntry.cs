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
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;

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
}
