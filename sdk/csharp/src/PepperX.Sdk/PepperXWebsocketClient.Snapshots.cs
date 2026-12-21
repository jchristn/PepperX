namespace PepperX.Sdk
{
    using System;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Container snapshots over WebSockets: the <c>SnapshotCreate</c>, <c>SnapshotList</c>, <c>SnapshotRead</c>,
    /// <c>SnapshotObjectList</c>, and <c>SnapshotObjectRead</c> operations. Rollback, restore, clones, and schedules are
    /// REST only. See the Snapshots section of docs/WEBSOCKETS_API.md.
    /// </summary>
    public sealed partial class PepperXWebsocketClient
    {
        #region Public-Methods-Snapshots

        /// <summary>
        /// Take a snapshot of a container (<c>SnapshotCreate</c>). Returns once the snapshot is ready.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">Name, description, and expiry; null for a generated name that never expires.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ready snapshot.</returns>
        /// <exception cref="PepperXException">Writers did not pause within <c>Snapshots.MaxCaptureStallMs</c>
        /// (<see cref="ApiErrorEnum.CaptureTimeout"/>, 503: retry), or another snapshot error.</exception>
        /// <exception cref="NotSupportedInModeException">The node has no metadata database to keep snapshots in.</exception>
        public async Task<Snapshot> CreateSnapshotAsync(string container, SnapshotCreateRequest? request = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SnapshotCreate, RequireText(container, nameof(container)), null, null, null, null, request ?? new SnapshotCreateRequest(), token).ConfigureAwait(false);
            return Require<Snapshot>(response);
        }

        /// <summary>
        /// List a container's snapshots, newest first (<c>SnapshotList</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">Paging and kind; null for the first 100.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of snapshots.</returns>
        public async Task<EnumerationResult<Snapshot>> ListSnapshotsAsync(string container, SnapshotListRequest? request = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SnapshotList, RequireText(container, nameof(container)), null, null, null, null, request ?? new SnapshotListRequest(), token).ConfigureAwait(false);
            return Require<EnumerationResult<Snapshot>>(response);
        }

        /// <summary>
        /// Read a container's snapshot by name or identifier (<c>SnapshotRead</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier (<c>snp_</c>...).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The snapshot, or null when it does not exist.</returns>
        public async Task<Snapshot?> ReadSnapshotAsync(string container, string snapshot, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SnapshotRead, RequireText(container, nameof(container)), RequireText(snapshot, nameof(snapshot)), null, null, null, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<Snapshot>(response);
        }

        /// <summary>
        /// List a snapshot's objects in key order (<c>SnapshotObjectList</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="request">Paging, prefix, and whether to list versions; null for the first 100 current objects.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of object records.</returns>
        public async Task<EnumerationResult<SnapshotObjectRecord>> ListSnapshotObjectsAsync(string container, string snapshot, SnapshotObjectListRequest? request = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SnapshotObjectList, RequireText(container, nameof(container)), RequireText(snapshot, nameof(snapshot)), null, null, null, request ?? new SnapshotObjectListRequest(), token).ConfigureAwait(false);
            return Require<EnumerationResult<SnapshotObjectRecord>>(response);
        }

        /// <summary>
        /// Read a string object as a snapshot holds it (<c>SnapshotObjectRead</c>). A structured value comes back as its
        /// value envelope in <see cref="ObjectReadResult.Data"/> as JSON text.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">A noncurrent version the snapshot holds, or null for the current object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and its details, or null when the snapshot or the key does not exist.</returns>
        public async Task<ObjectReadResult?> ReadSnapshotObjectAsync(string container, string snapshot, string key, string? versionId = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SnapshotObjectRead, RequireText(container, nameof(container)), RequireText(snapshot, nameof(snapshot)), key, null, versionId, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            Throw(response);
            ObjectReadResult result = response.Result == null
                ? new ObjectReadResult()
                : JsonSerializer.Deserialize<ObjectReadResult>(response.Result.Value.GetRawText(), SdkJson.Options) ?? new ObjectReadResult();
            if (!String.IsNullOrEmpty(response.DataBase64)) result.Data = Convert.FromBase64String(response.DataBase64);
            else if (response.Result != null && result.ValueType != ValueTypeEnum.String) result.Data = System.Text.Encoding.UTF8.GetBytes(response.Result.Value.GetRawText());
            else result.Data = Array.Empty<byte>();
            return result;
        }

        #endregion

        #region Private-Methods-Snapshots

        private static string RequireText(string value, string name)
        {
            if (String.IsNullOrEmpty(value)) throw new ArgumentException(name + " is required.", name);
            return value;
        }

        #endregion
    }
}
