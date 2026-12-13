namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Runtime.CompilerServices;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Object versioning: a container's versioning state and retention, version listings, reading, deleting, and
    /// restoring a version by its version ID. See the Versioning section of docs/REST_API.md.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Public-Members

        /// <summary>
        /// The response header that carries the version ID a write created, a read returned, or a delete named.
        /// </summary>
        public const string VersionIdHeader = "x-pepperx-version-id";

        /// <summary>
        /// The response header that is <c>true</c> when a delete created or removed a delete marker, or when a version ID
        /// names a delete marker.
        /// </summary>
        public const string DeleteMarkerHeader = "x-pepperx-delete-marker";

        #endregion

        #region Public-Methods-Versioning

        /// <summary>
        /// Read a container's versioning state (<c>GET /v1.0/containers/{container}/versioning</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The versioning state.</returns>
        /// <exception cref="PepperXException">The container does not exist (404).</exception>
        public async Task<ContainerVersioningStateEnum> ReadContainerVersioningAsync(string container, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/containers/" + Escape(container) + "/versioning")))
            {
                VersioningStateBody body = await SendAsync<VersioningStateBody>(request, token).ConfigureAwait(false);
                return body?.State ?? ContainerVersioningStateEnum.Unversioned;
            }
        }

        /// <summary>
        /// Enable or suspend a container's versioning (<c>PUT /v1.0/containers/{container}/versioning</c>). Setting the
        /// current state again is a no-op.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="state"><see cref="ContainerVersioningStateEnum.Enabled"/> or
        /// <see cref="ContainerVersioningStateEnum.Suspended"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The state now in effect.</returns>
        /// <exception cref="InvalidVersioningTransitionException"><see cref="ContainerVersioningStateEnum.Unversioned"/>
        /// was asked for after the container had been versioned (400).</exception>
        /// <exception cref="PepperXException">The container does not exist (404).</exception>
        public async Task<ContainerVersioningStateEnum> SetContainerVersioningAsync(string container, ContainerVersioningStateEnum state, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/containers/" + Escape(container) + "/versioning")) { Content = JsonBody(new VersioningStateBody { State = state }) })
            {
                VersioningStateBody body = await SendAsync<VersioningStateBody>(request, token).ConfigureAwait(false);
                return body?.State ?? state;
            }
        }

        /// <summary>
        /// Read a container's version retention (<c>GET /v1.0/containers/{container}/retention</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The retention settings.</returns>
        /// <exception cref="PepperXException">The container does not exist (404).</exception>
        public async Task<ContainerRetentionSettings> ReadContainerRetentionAsync(string container, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/containers/" + Escape(container) + "/retention")))
            {
                return await SendAsync<ContainerRetentionSettings>(request, token).ConfigureAwait(false) ?? new ContainerRetentionSettings();
            }
        }

        /// <summary>
        /// Replace a container's version retention (<c>PUT /v1.0/containers/{container}/retention</c>). All three values
        /// are replaced; a null number clears it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="retention">The new settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored settings.</returns>
        /// <exception cref="PepperXException">A value is out of range (400), or the container does not exist (404).</exception>
        public async Task<ContainerRetentionSettings> SetContainerRetentionAsync(string container, ContainerRetentionSettings retention, CancellationToken token = default)
        {
            if (retention == null) throw new ArgumentNullException(nameof(retention));
            Dictionary<string, object?> body = new Dictionary<string, object?>
            {
                { "NoncurrentVersionExpirationDays", retention.NoncurrentVersionExpirationDays },
                { "NewerNoncurrentVersions", retention.NewerNoncurrentVersions },
                { "ExpiredObjectDeleteMarkerCleanup", retention.ExpiredObjectDeleteMarkerCleanup }
            };
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/containers/" + Escape(container) + "/retention")) { Content = JsonBody(body) })
            {
                return await SendAsync<ContainerRetentionSettings>(request, token).ConfigureAwait(false) ?? new ContainerRetentionSettings();
            }
        }

        /// <summary>
        /// List one page of a container's object versions and delete markers
        /// (<c>GET /v1.0/containers/{container}/versions</c>), in key order and newest first within a key. An unversioned
        /// container lists each current object as its only version, <c>null</c>.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="query">Prefix, delimiter, markers, and page size; null for the first page of everything.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="PepperXException">The query is invalid (400), or the container does not exist (404).</exception>
        public async Task<ObjectVersionPage> ListObjectVersionsAsync(string container, ObjectVersionQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/containers/" + Escape(container) + "/versions" + VersionListQuery(query))))
            {
                return await SendAsync<ObjectVersionPage>(request, token).ConfigureAwait(false) ?? new ObjectVersionPage();
            }
        }

        /// <summary>
        /// List one page of a container's object versions and delete markers with the query in a JSON body
        /// (<c>POST /v1.0/containers/{container}/versions/enumerate</c>), for prefixes and markers too long for a URL.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="query">Prefix, delimiter, markers, and page size; null for the first page of everything.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        /// <exception cref="PepperXException">The query is invalid (400), or the container does not exist (404).</exception>
        public async Task<ObjectVersionPage> EnumerateObjectVersionsAsync(string container, ObjectVersionQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, Path("/v1.0/containers/" + Escape(container) + "/versions/enumerate")) { Content = JsonBody(query ?? new ObjectVersionQuery()) })
            {
                return await SendAsync<ObjectVersionPage>(request, token).ConfigureAwait(false) ?? new ObjectVersionPage();
            }
        }

        /// <summary>
        /// Enumerate every version and delete marker that matches the query, following
        /// <see cref="ObjectVersionPage.NextKeyMarker"/> and <see cref="ObjectVersionPage.NextVersionIdMarker"/> across
        /// pages. Common prefixes are not returned; use <see cref="EnumerateObjectVersionsAsync"/> for them.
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
                ObjectVersionPage result = await EnumerateObjectVersionsAsync(container, page, token).ConfigureAwait(false);
                foreach (ObjectVersion version in result.Versions) yield return version;
                if (!result.IsTruncated || String.IsNullOrEmpty(result.NextKeyMarker)) yield break;
                if (result.NextKeyMarker == page.KeyMarker && result.NextVersionIdMarker == page.VersionIdMarker) yield break;
                page.KeyMarker = result.NextKeyMarker;
                page.VersionIdMarker = result.NextVersionIdMarker;
            }
        }

        /// <summary>
        /// Copy a version of an object to a new current version
        /// (<c>POST /v1.0/containers/{container}/object/restore</c>): the undo of an overwrite or a delete. The source
        /// version stays where it is.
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
            return RestoreObjectVersionCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Copy a version of an object to a new current version: the undo of an overwrite or a delete.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>.</param>
        /// <param name="versionId">The version to copy, or <c>"null"</c> for the null version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The key, the source version, and the new current version.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectVersionRestoreResult> RestoreObjectVersionAsync(string container, byte[] key, string versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return RestoreObjectVersionCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Read one version of an object into memory.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and headers (with <see cref="ObjectReadResult.VersionId"/>), or null when the object does
        /// not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectReadResult?> ReadObjectAsync(string container, string key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, PepperXKey.QueryParameter(key), new ObjectReadOptions { VersionId = versionId }, token);
        }

        /// <summary>
        /// Read one version of an object into memory.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and headers, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<ObjectReadResult?> ReadObjectAsync(string container, byte[] key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, PepperXKey.QueryParameter(key), new ObjectReadOptions { VersionId = versionId }, token);
        }

        /// <summary>
        /// Open one version of an object for streaming. The caller disposes the returned stream.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A readable payload stream, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<Stream?> OpenObjectAsync(string container, string key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return OpenObjectCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Open one version of an object for streaming. The caller disposes the returned stream.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A readable payload stream, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        /// <exception cref="MethodNotAllowedException">The version ID names a delete marker (405).</exception>
        public Task<Stream?> OpenObjectAsync(string container, byte[] key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return OpenObjectCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Read the metadata of one version of an object. A delete marker's version ID answers its metadata with
        /// <see cref="ObjectMetadata.IsDeleteMarker"/> true.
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
            return ReadObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Read the metadata of one version of an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, byte[] key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Update the metadata and tags of the current version, or of the version <paramref name="versionId"/> names. A
        /// noncurrent version takes labels and tags only, in place; changing its metadata object is a bad request (400).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="update">Metadata changes.</param>
        /// <param name="versionId">The version to update, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, string key, UpdateMetadataRequest update, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), update, versionId, token);
        }

        /// <summary>
        /// Update the metadata and tags of the current version, or of the version <paramref name="versionId"/> names. A
        /// noncurrent version takes labels and tags only, in place.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>.</param>
        /// <param name="update">Metadata changes.</param>
        /// <param name="versionId">The version to update, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, byte[] key, UpdateMetadataRequest update, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), update, versionId, token);
        }

        /// <summary>
        /// Determine whether a version of an object exists and has content (<c>HEAD</c> with <c>versionId</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the version exists; false when it does not or is a delete marker.</returns>
        public Task<bool> ObjectExistsAsync(string container, string key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ObjectExistsCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Determine whether a version of an object exists and has content.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>.</param>
        /// <param name="versionId">Version ID, <c>"null"</c> for the null version, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the version exists; false when it does not or is a delete marker.</returns>
        public Task<bool> ObjectExistsAsync(string container, byte[] key, string? versionId, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ObjectExistsCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Delete an object, or one version of it, and report what the delete did. Without a version ID a versioned
        /// container keeps the object's versions and leaves a delete marker; with one, that version or delete marker is
        /// removed permanently (removing the latest delete marker undeletes the key).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version or delete marker to remove permanently, <c>"null"</c> for the null version, or
        /// null to delete the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result; <see cref="ObjectDeleteResult.Deleted"/> is false when the object did not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectDeleteResult> DeleteObjectWithResultAsync(string container, string key, string? versionId = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return DeleteObjectCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        /// <summary>
        /// Delete an object, or one version of it, and report what the delete did.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>.</param>
        /// <param name="versionId">Version or delete marker to remove permanently, <c>"null"</c> for the null version, or
        /// null to delete the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result; <see cref="ObjectDeleteResult.Deleted"/> is false when the object did not exist.</returns>
        /// <exception cref="NoSuchVersionException">The key has no such version (404).</exception>
        public Task<ObjectDeleteResult> DeleteObjectWithResultAsync(string container, byte[] key, string? versionId = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return DeleteObjectCoreAsync(container, PepperXKey.QueryParameter(key), versionId, token);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The query string of a version listing (<c>GET .../versions</c>), with its leading <c>?</c>, or empty.
        /// </summary>
        /// <param name="query">The query, or null.</param>
        /// <returns>The query string.</returns>
        internal static string VersionListQuery(ObjectVersionQuery? query)
        {
            if (query == null) return String.Empty;
            List<string> parts = new List<string>();
            if (query.Prefix != null) parts.Add("prefix=" + Escape(query.Prefix));
            if (query.Delimiter != null) parts.Add("delimiter=" + Escape(query.Delimiter));
            if (query.KeyMarker != null) parts.Add("keyMarker=" + Escape(query.KeyMarker));
            if (query.VersionIdMarker != null) parts.Add("versionIdMarker=" + Escape(query.VersionIdMarker));
            if (query.MaxResults.HasValue) parts.Add("maxResults=" + query.MaxResults.Value.ToString(CultureInfo.InvariantCulture));
            return parts.Count == 0 ? String.Empty : "?" + String.Join("&", parts);
        }

        /// <summary>
        /// The delete result a REST delete reports in its headers.
        /// </summary>
        /// <param name="versionIdHeader">The <c>x-pepperx-version-id</c> value, or null.</param>
        /// <param name="deleteMarkerHeader">The <c>x-pepperx-delete-marker</c> value, or null.</param>
        /// <param name="requestedVersionId">The version ID the delete named, or null.</param>
        /// <returns>The delete result.</returns>
        internal static ObjectDeleteResult DeleteResultFromHeaders(string? versionIdHeader, string? deleteMarkerHeader, string? requestedVersionId)
        {
            bool marker = String.Equals(deleteMarkerHeader, "true", StringComparison.OrdinalIgnoreCase);
            bool created = marker && requestedVersionId == null;
            string? versionId = versionIdHeader ?? requestedVersionId;
            return new ObjectDeleteResult
            {
                Deleted = true,
                VersionId = versionId,
                IsDeleteMarker = marker,
                DeleteMarkerCreated = created,
                DeleteMarkerVersionId = created ? versionId : null
            };
        }

        #endregion

        #region Private-Methods

        private async Task<ObjectVersionRestoreResult> RestoreObjectVersionCoreAsync(string container, string keyQuery, string versionId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentNullException(nameof(versionId));
            string path = Path("/v1.0/containers/" + Escape(container) + "/object/restore?" + keyQuery) + VersionQuery(versionId);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, path))
            {
                return await SendAsync<ObjectVersionRestoreResult>(request, token).ConfigureAwait(false);
            }
        }

        private static string VersionQuery(string? versionId)
        {
            return versionId == null ? String.Empty : "&versionId=" + Escape(versionId);
        }

        private static async Task<bool> IsNoSuchVersionAsync(HttpResponseMessage response, CancellationToken token)
        {
            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return String.Equals(PepperXErrorMap.ReadCode(body), nameof(ApiErrorEnum.NoSuchVersion), StringComparison.Ordinal);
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
