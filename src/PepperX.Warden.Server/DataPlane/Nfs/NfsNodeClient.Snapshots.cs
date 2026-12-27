namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Snapshots as folders and files (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    public sealed partial class NfsNodeClient
    {
        /// <summary>
        /// The snapshots that hold a live folder, newest first.
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="folderId">Object ID of the folder; 0 for the root folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots; none when the folder is gone.</returns>
        public async Task<List<FolderSnapshot>> ListFolderSnapshotsAsync(string container, long folderId, CancellationToken token)
        {
            NodeAnswer answer = await SendAsync(HttpMethod.Get, Base(container) + "/objects/" + Ref(folderId) + "/snapshots", null, null, "snapshot_folders", token).ConfigureAwait(false);
            if (answer.Status == _NotFound && !IsContainerMissing(answer)) return new List<FolderSnapshot>();
            Check(answer);
            return Parse<List<FolderSnapshot>>(answer);
        }

        /// <summary>
        /// Read what a snapshot holds at a path, or under a node ID.
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="path">Path as it was then; not used when <paramref name="nodeId"/> is given.</param>
        /// <param name="nodeId">Identifier within the snapshot, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The file or folder, or null when the snapshot does not hold it or is gone.</returns>
        public async Task<SnapshotFile?> ReadSnapshotFileAsync(string container, string snapshotId, string? path, string? nodeId, CancellationToken token)
        {
            string query = nodeId != null ? "node=" + nodeId : "path=" + Uri.EscapeDataString(path ?? String.Empty);
            NodeAnswer answer = await SendAsync(HttpMethod.Get, SnapshotBase(container, snapshotId) + "/entry?" + query, null, null, "snapshot_entry", token).ConfigureAwait(false);
            if (answer.Status == _NotFound) return null;
            Check(answer);
            return Parse<SnapshotFile>(answer);
        }

        /// <summary>
        /// List a folder of a snapshot by page.
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="nodeId">The folder's identifier within the snapshot.</param>
        /// <param name="continuationToken">Token to go on from, or null.</param>
        /// <param name="maxResults">Most entries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page, or null when the token is not one of the folder's.</returns>
        public async Task<SnapshotFileList?> ListSnapshotFilesAsync(string container, string snapshotId, string nodeId, string? continuationToken, int maxResults, CancellationToken token)
        {
            string url = SnapshotBase(container, snapshotId) + "/entries?node=" + nodeId + "&maxResults=" + maxResults.ToString(CultureInfo.InvariantCulture);
            if (continuationToken != null) url += "&continuationToken=" + Uri.EscapeDataString(continuationToken);
            NodeAnswer answer = await SendAsync(HttpMethod.Get, url, null, null, "snapshot_list", token).ConfigureAwait(false);
            if (answer.Status == _BadRequest && continuationToken != null) return null;
            Check(answer);
            return Parse<SnapshotFileList>(answer);
        }

        /// <summary>
        /// Read bytes of a file as a snapshot holds it.
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="nodeId">The file's identifier within the snapshot.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="count">Most bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes, and whether they reach the end of the file.</returns>
        public async Task<NfsNodeRead> ReadSnapshotDataAsync(string container, string snapshotId, string nodeId, long offset, int count, CancellationToken token)
        {
            string url = SnapshotBase(container, snapshotId) + "/data?node=" + nodeId + "&offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&count=" + count.ToString(CultureInfo.InvariantCulture);
            NodeAnswer answer = await SendAsync(HttpMethod.Get, url, null, null, "snapshot_read", token, true).ConfigureAwait(false);
            Check(answer);
            return new NfsNodeRead(answer.Bytes, String.Equals(answer.Eof, "true", StringComparison.OrdinalIgnoreCase));
        }

        private static string SnapshotBase(string container, string snapshotId)
        {
            ArgumentException.ThrowIfNullOrEmpty(container);
            ArgumentException.ThrowIfNullOrEmpty(snapshotId);
            return "/v1.0/containers/" + Uri.EscapeDataString(container) + "/snapshots/" + Uri.EscapeDataString(snapshotId) + "/fs";
        }
    }
}
