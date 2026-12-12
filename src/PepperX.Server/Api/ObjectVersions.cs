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
        /// Read one structured version as its envelope (S3_VERSIONING_PLAN.md D10, V25), exactly as a read of the current
        /// value renders it (body, MD5 ETag, member count, truncation), when the version is a structured value; null when
        /// it is a string (the caller opens it with <see cref="OpenAsync"/>). A delete marker is
        /// <see cref="ApiErrorEnum.MethodNotAllowed"/> (405) and an unknown version <see cref="ApiErrorEnum.NoSuchVersion"/>
        /// (404), both as a <see cref="VersionNotReadableException"/>.
        /// </summary>
        /// <param name="reads">Read service.</param>
        /// <param name="dataTypes">Data-type service, or null on a node without structured values.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="offset">Members to skip.</param>
        /// <param name="count">Members to return, or null.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The structured read, or null for a string version.</returns>
        /// <exception cref="VersionNotReadableException">The version does not exist or is a delete marker.</exception>
        /// <exception cref="PepperXException">The version is structured and the node has no data-type engine (501).</exception>
        public static async Task<StructuredValueRead?> ReadStructuredAsync(ObjectReadService reads, DataTypeService? dataTypes, string container, string key, string versionId, long offset, long? count, CommandSourceEnum source, CancellationToken token)
        {
            (StructuredValueRead? value, ObjectMetadata _) = await ReadStructuredWithMetadataAsync(reads, dataTypes, container, key, versionId, offset, count, source, token).ConfigureAwait(false);
            return value;
        }

        /// <summary>
        /// <see cref="ReadStructuredAsync"/>, also returning the version's metadata (its <c>CreatedUtc</c> is the
        /// <c>Last-Modified</c> a conditional read compares, S12.5).
        /// </summary>
        /// <param name="reads">Read service.</param>
        /// <param name="dataTypes">Data-type service, or null on a node without structured values.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="offset">Members to skip.</param>
        /// <param name="count">Members to return, or null.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The structured read (null for a string version) and the version's metadata.</returns>
        /// <exception cref="VersionNotReadableException">The version does not exist or is a delete marker.</exception>
        /// <exception cref="PepperXException">The version is structured and the node has no data-type engine (501).</exception>
        public static async Task<(StructuredValueRead? Value, ObjectMetadata Metadata)> ReadStructuredWithMetadataAsync(ObjectReadService reads, DataTypeService? dataTypes, string container, string key, string versionId, long offset, long? count, CommandSourceEnum source, CancellationToken token)
        {
            if (reads == null) throw new ArgumentNullException(nameof(reads));
            ObjectMetadata metadata = await MetadataAsync(reads, container, key, versionId, token).ConfigureAwait(false);
            if (metadata.IsDeleteMarker) throw VersionNotReadableException.Marker(key, versionId);
            if (metadata.ValueType == ValueTypeEnum.String) return (null, metadata);
            if (dataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Structured values are not available on this node.");
            StructuredValueRead? value = await dataTypes.ReadValueVersionAsync(container, key, versionId, offset, count, source, token).ConfigureAwait(false);
            if (value == null) throw VersionNotReadableException.Unknown(key, versionId);
            if (value.Body == null) return (null, metadata);
            return (value, metadata);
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
        /// Update the metadata of an object, or with a version ID of one version of it (REST, WebSockets, and MCP). The
        /// current version takes every change. A noncurrent version takes labels and tags only, in place; changing its
        /// metadata object is a bad request. An unknown version is <see cref="ApiErrorEnum.NoSuchVersion"/> (404) and a
        /// delete marker, which has no metadata to change, is <see cref="ApiErrorEnum.MethodNotAllowed"/> (405).
        /// </summary>
        /// <param name="reads">Read service.</param>
        /// <param name="writes">Write service.</param>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="request">Metadata update.</param>
        /// <param name="versionId">Version ID, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result; its <c>VersionId</c> names the version updated.</returns>
        /// <exception cref="ArgumentNullException">A service or the request is null.</exception>
        /// <exception cref="VersionNotReadableException">The version does not exist or is a delete marker.</exception>
        /// <exception cref="ArgumentException">The request changes the metadata object of a noncurrent version.</exception>
        public static async Task<ObjectWriteResponse> UpdateMetadataAsync(ObjectReadService reads, ObjectWriteService writes, string container, string key, UpdateMetadataRequest request, string? versionId, CancellationToken token)
        {
            if (reads == null) throw new ArgumentNullException(nameof(reads));
            if (writes == null) throw new ArgumentNullException(nameof(writes));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (versionId == null) return await writes.UpdateMetadataAsync(container, key, request, token).ConfigureAwait(false);

            ObjectMetadata version = await MetadataAsync(reads, container, key, versionId, token).ConfigureAwait(false);
            if (version.IsDeleteMarker) throw VersionNotReadableException.Marker(key, versionId);
            if (!version.IsLatest && (request.Object != null || request.ClearObject))
                throw new ArgumentException("Version '" + versionId + "' is noncurrent: only its labels and tags can change, not its metadata object.");
            return await writes.UpdateMetadataAsync(container, key, request, versionId, token).ConfigureAwait(false);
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
}
