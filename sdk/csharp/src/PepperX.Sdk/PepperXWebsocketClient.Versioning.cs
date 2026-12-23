namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.CompilerServices;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Object versioning over WebSockets: the <c>ContainerVersioning*</c>, <c>ContainerRetention*</c>,
    /// <c>ObjectVersionList</c>, and <c>ObjectVersionRestore</c> operations, and <c>VersionId</c> on object reads,
    /// metadata, and deletes. See the Versioning section of docs/WEBSOCKETS_API.md.
    /// </summary>
    public sealed partial class PepperXWebsocketClient
    {
        #region Public-Methods-Versioning

        /// <summary>
        /// Read a container's versioning state (<c>ContainerVersioningRead</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The versioning state.</returns>
        /// <exception cref="PepperXException">The container does not exist (404).</exception>
        public async Task<ContainerVersioningStateEnum> ReadContainerVersioningAsync(string container, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerVersioningRead, container, null, null, token).ConfigureAwait(false);
            return Require<VersioningStateBody>(response).State;
        }

        /// <summary>
        /// Enable or suspend a container's versioning (<c>ContainerVersioningUpdate</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="state"><see cref="ContainerVersioningStateEnum.Enabled"/> or
        /// <see cref="ContainerVersioningStateEnum.Suspended"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The state now in effect.</returns>
        /// <exception cref="InvalidVersioningTransitionException"><see cref="ContainerVersioningStateEnum.Unversioned"/>
        /// was asked for after the container had been versioned (400).</exception>
        public async Task<ContainerVersioningStateEnum> SetContainerVersioningAsync(string container, ContainerVersioningStateEnum state, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerVersioningUpdate, container, null, new VersioningStateBody { State = state }, token).ConfigureAwait(false);
            return Require<VersioningStateBody>(response).State;
        }

        /// <summary>
        /// Read a container's version retention (<c>ContainerRetentionRead</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The retention settings.</returns>
        public async Task<ContainerRetentionSettings> ReadContainerRetentionAsync(string container, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerRetentionRead, container, null, null, token).ConfigureAwait(false);
            return Require<ContainerRetentionSettings>(response);
        }

        /// <summary>
        /// Replace a container's version retention (<c>ContainerRetentionUpdate</c>). All three values are replaced; a
        /// null number clears it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="retention">The new settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored settings.</returns>
        /// <exception cref="PepperXException">A value is out of range (400).</exception>
        public async Task<ContainerRetentionSettings> SetContainerRetentionAsync(string container, ContainerRetentionSettings retention, CancellationToken token = default)
        {
            if (retention == null) throw new ArgumentNullException(nameof(retention));
            Dictionary<string, object?> body = new Dictionary<string, object?>
            {
                { "NoncurrentVersionExpirationDays", retention.NoncurrentVersionExpirationDays },
                { "NewerNoncurrentVersions", retention.NewerNoncurrentVersions },
                { "ExpiredObjectDeleteMarkerCleanup", retention.ExpiredObjectDeleteMarkerCleanup }
            };
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerRetentionUpdate, container, null, body, token).ConfigureAwait(false);
            return Require<ContainerRetentionSettings>(response);
        }

        /// <summary>
        /// List one page of a container's object versions and delete markers (<c>ObjectVersionList</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="query">Prefix, delimiter, markers, and page size; null for the first page of everything.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public Task<ObjectVersionPage> ListObjectVersionsAsync(string container, ObjectVersionQuery? query = null, CancellationToken token = default)
        {
            return ListVersionsCoreAsync(container, null, null, query, token);
        }

        /// <summary>
        /// List one page of the versions and delete markers of one key (<c>ObjectVersionList</c> with <c>Key</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="query">Markers and page size; null for the first page.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public Task<ObjectVersionPage> ListKeyVersionsAsync(string container, string key, ObjectVersionQuery? query = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ListVersionsCoreAsync(container, key, null, query, token);
        }

        /// <summary>
        /// List one page of the versions and delete markers of one key (<c>ObjectVersionList</c> with <c>Key</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>.</param>
        /// <param name="query">Markers and page size; null for the first page.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        public Task<ObjectVersionPage> ListKeyVersionsAsync(string container, byte[] key, ObjectVersionQuery? query = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ListVersionsCoreAsync(container, keyText, keyBase64, query, token);
        }

        /// <summary>
        /// Enumerate every version and delete marker that matches the query, following
        /// <see cref="ObjectVersionPage.NextKeyMarker"/> and <see cref="ObjectVersionPage.NextVersionIdMarker"/> across
        /// pages. Common prefixes are not returned.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="query">Prefix, delimiter, starting markers, and page size; null for everything. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The versions, in listing order.</returns>
        public async IAsyncEnumerable<ObjectVersion> AllObjectVersionsAsync(string container, ObjectVersionQuery? query = null, [EnumeratorCancellation] CancellationToken token = default)
        {
            ObjectVersionQuery page = new ObjectVersionQuery
            {
                Prefix = query?.Prefix,
                Delimiter = query?.Delimiter,
                KeyMarker = query?.KeyMarker,
                VersionIdMarker = query?.VersionIdMarker,
                MaxResults = query?.MaxResults
            };

            while (true)
            {
                ObjectVersionPage result = await ListObjectVersionsAsync(container, page, token).ConfigureAwait(false);
                foreach (ObjectVersion version in result.Versions) yield return version;
                if (!result.IsTruncated || String.IsNullOrEmpty(result.NextKeyMarker)) yield break;
                if (result.NextKeyMarker == page.KeyMarker && result.NextVersionIdMarker == page.VersionIdMarker) yield break;
                page.KeyMarker = result.NextKeyMarker;
                page.VersionIdMarker = result.NextVersionIdMarker;
            }
        }

        /// <summary>
        /// Copy a version of an object to a new current version (<c>ObjectVersionRestore</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">The version to copy, or <c>"null"</c> for the null version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The key, the source version, and the new current version.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectVersionRestoreResult> RestoreObjectVersionAsync(string container, string key, string versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return RestoreObjectVersionCoreAsync(container, key, null, versionId, token);
        }

        /// <summary>
        /// Copy a version of an object to a new current version (<c>ObjectVersionRestore</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>.</param>
        /// <param name="versionId">The version to copy, or <c>"null"</c> for the null version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The key, the source version, and the new current version.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectVersionRestoreResult> RestoreObjectVersionAsync(string container, byte[] key, string versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return RestoreObjectVersionCoreAsync(container, keyText, keyBase64, versionId, token);
        }

        /// <summary>
        /// Read one version of an object's payload.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload bytes, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<byte[]?> ReadObjectAsync(string container, string key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, key, null, versionId, token);
        }

        /// <summary>
        /// Read one version of an object's payload.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload bytes, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<byte[]?> ReadObjectAsync(string container, byte[] key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadObjectCoreAsync(container, keyText, keyBase64, versionId, token);
        }

        /// <summary>
        /// Read one version of an object's payload with its details, including <see cref="ObjectReadResult.VersionId"/>.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and its details, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectReadResult?> ReadObjectResultAsync(string container, string key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectResultCoreAsync(container, key, null, versionId, token);
        }

        /// <summary>
        /// Read one version of an object's payload with its details.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and its details, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectReadResult?> ReadObjectResultAsync(string container, byte[] key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadObjectResultCoreAsync(container, keyText, keyBase64, versionId, token);
        }

        /// <summary>
        /// Read the metadata of one version of an object; a delete marker's has <see cref="ObjectMetadata.IsDeleteMarker"/>
        /// true.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, string key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectMetadataCoreAsync(container, key, null, versionId, token);
        }

        /// <summary>
        /// Read the metadata of one version of an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, byte[] key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadObjectMetadataCoreAsync(container, keyText, keyBase64, versionId, token);
        }

        /// <summary>
        /// Update the metadata of the current version, or of the version <paramref name="versionId"/> names
        /// (<c>ObjectUpdateMetadata</c> with the envelope <c>VersionId</c>). A noncurrent version takes labels and tags
        /// only, in place; changing its metadata object is a bad request (400). File attributes belong to the object and
        /// are refused with a version ID.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="update">Metadata changes.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, string key, UpdateMetadataRequest update, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateObjectMetadataCoreAsync(container, key, null, update, versionId, token);
        }

        /// <summary>
        /// Update the metadata of the current version, or of the version <paramref name="versionId"/> names
        /// (<c>ObjectUpdateMetadata</c> with the envelope <c>VersionId</c>). A noncurrent version takes labels and tags
        /// only, in place. File attributes are refused with a version ID.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>.</param>
        /// <param name="update">Metadata changes.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, byte[] key, UpdateMetadataRequest update, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return UpdateObjectMetadataCoreAsync(container, keyText, keyBase64, update, versionId, token);
        }

        /// <summary>
        /// Delete an object, or one version of it, and report what the delete did (<c>ObjectDelete</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version or delete marker to remove permanently, <c>"null"</c> for the null version, or
        /// null to delete the current version (a delete marker in a versioned container).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result; <see cref="ObjectDeleteResult.Deleted"/> is false when the object did not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectDeleteResult> DeleteObjectWithResultAsync(string container, string key, string? versionId = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return DeleteObjectCoreAsync(container, key, null, versionId, token);
        }

        /// <summary>
        /// Delete an object, or one version of it, and report what the delete did (<c>ObjectDelete</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>.</param>
        /// <param name="versionId">Version or delete marker to remove permanently, <c>"null"</c> for the null version, or
        /// null to delete the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result; <see cref="ObjectDeleteResult.Deleted"/> is false when the object did not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectDeleteResult> DeleteObjectWithResultAsync(string container, byte[] key, string? versionId = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return DeleteObjectCoreAsync(container, keyText, keyBase64, versionId, token);
        }

        #endregion

        #region Private-Methods

        private async Task<ObjectVersionPage> ListVersionsCoreAsync(string container, string? keyText, string? keyBase64, ObjectVersionQuery? query, CancellationToken token)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectVersionList, container, keyText, keyBase64, query ?? new ObjectVersionQuery(), token).ConfigureAwait(false);
            return Require<ObjectVersionPage>(response);
        }

        private async Task<ObjectVersionRestoreResult> RestoreObjectVersionCoreAsync(string container, string? keyText, string? keyBase64, string versionId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentNullException(nameof(versionId));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectVersionRestore, container, keyText, keyBase64, versionId, null, token).ConfigureAwait(false);
            return Require<ObjectVersionRestoreResult>(response);
        }

        #endregion

        #region Private-Types

        private sealed class VersioningStateBody
        {
            public ContainerVersioningStateEnum State { get; set; } = ContainerVersioningStateEnum.Unversioned;
        }

        #endregion
    }
}
