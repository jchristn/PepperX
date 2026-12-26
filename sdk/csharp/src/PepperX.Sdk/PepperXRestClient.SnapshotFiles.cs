namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Snapshots as folders and files: what NFS clients see in <c>.snapshot</c> and SMB clients as previous versions. REST
    /// only. See the Node filesystem API section of docs/REST_API.md.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Public-Methods-SnapshotFiles

        /// <summary>
        /// List the snapshots that hold a live folder, newest first, with the path it had in each
        /// (<c>GET .../fs/objects/{id}/snapshots</c>). The folder is found by its ID, so one renamed since is found under
        /// its old path.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="objectId">Folder object ID, or <see cref="RootFolderId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The snapshots.</returns>
        /// <exception cref="StaleObjectException">The ID no longer names anything (404).</exception>
        /// <exception cref="NotADirectoryException">The ID does not name a folder (409).</exception>
        public async Task<List<FolderSnapshot>> ListFolderSnapshotsAsync(string container, long objectId, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, FsObjectPath(container, objectId, "/snapshots")))
            {
                return await SendAsync<List<FolderSnapshot>>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read what a snapshot holds at a path: kind, size, and attributes as they were, and a symbolic link's target
        /// (<c>GET .../snapshots/{snapshot}/fs/entry</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier (<c>snp_</c>...).</param>
        /// <param name="path">Path as it was in the snapshot, without a leading '/'; empty for the root folder.</param>
        /// <param name="nodeId">The <see cref="SnapshotFile.NodeId"/> of an entry in place of the path, which is then
        /// empty; or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The file or folder, or null when the snapshot does not exist or does not hold it (404).</returns>
        public async Task<SnapshotFile?> ReadSnapshotFileAsync(string container, string snapshot, string path, string? nodeId = null, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, SnapshotFilePath(container, snapshot, "entry", path, nodeId)))
            {
                return await SendOrNullAsync<SnapshotFile>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List a folder of a snapshot by page, in byte order of the keys (<c>GET .../snapshots/{snapshot}/fs/entries</c>).
        /// A link's target is left out; read the entry for it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier (<c>snp_</c>...).</param>
        /// <param name="path">The folder's path in the snapshot; empty for the root folder.</param>
        /// <param name="nodeId">The <see cref="SnapshotFile.NodeId"/> of the folder in place of the path, which is then
        /// empty; or null.</param>
        /// <param name="maxResults">Page size, clamped to 1 to 1000.</param>
        /// <param name="continuationToken">Token of the previous page, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">The snapshot does not exist or does not hold the folder (404).</exception>
        /// <exception cref="NotADirectoryException">Not a folder (409).</exception>
        public async Task<SnapshotFileList> ListSnapshotFilesAsync(string container, string snapshot, string path, string? nodeId = null, int maxResults = 100, string? continuationToken = null, CancellationToken token = default)
        {
            string url = SnapshotFilePath(container, snapshot, "entries", path, nodeId) + "&maxResults=" + Math.Clamp(maxResults, 1, 1000).ToString(CultureInfo.InvariantCulture);
            if (!String.IsNullOrEmpty(continuationToken)) url += "&continuationToken=" + Escape(continuationToken);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                return await SendAsync<SnapshotFileList>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read bytes of a file as a snapshot holds it (<c>GET .../snapshots/{snapshot}/fs/data</c>). A read at or past the
        /// end returns no bytes with <see cref="FileReadResult.Eof"/> true. The answer has no ETag, object ID, or change
        /// counter.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="snapshot">Snapshot name or identifier (<c>snp_</c>...).</param>
        /// <param name="path">The file's path in the snapshot.</param>
        /// <param name="offset">First byte to read.</param>
        /// <param name="count">Most bytes to read, 0 to <see cref="MaxFileReadBytes"/>.</param>
        /// <param name="nodeId">The <see cref="SnapshotFile.NodeId"/> of the file in place of the path, which is then
        /// empty; or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes and end-of-file flag, or null when the snapshot does not exist or does not hold it (404).</returns>
        /// <exception cref="IsADirectoryException">A folder (409).</exception>
        /// <exception cref="NotAFileException">Neither a folder nor a file (409).</exception>
        public async Task<FileReadResult?> ReadSnapshotFileDataAsync(string container, string snapshot, string path, long offset, int count, string? nodeId = null, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "offset must be zero or greater.");
            if (count < 0 || count > MaxFileReadBytes) throw new ArgumentOutOfRangeException(nameof(count), "count must be 0 to " + MaxFileReadBytes + ".");
            string url = SnapshotFilePath(container, snapshot, "data", path, nodeId) + "&offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&count=" + count.ToString(CultureInfo.InvariantCulture);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                byte[] data = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                return new FileReadResult
                {
                    Data = data,
                    Eof = String.Equals(Header(response, _FileEofHeader), "true", StringComparison.OrdinalIgnoreCase),
                    Offset = offset,
                    BytesRead = data.Length
                };
            }
        }

        #endregion

        #region Private-Methods-SnapshotFiles

        private string SnapshotFilePath(string container, string snapshot, string what, string path, string? nodeId)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            if (nodeId != null && path.Length > 0) throw new ArgumentException("Give path or nodeId, not both.", nameof(nodeId));
            return SnapshotPath(container, snapshot) + "/fs/" + what + (nodeId != null ? "?node=" + Escape(nodeId) : "?path=" + Escape(path));
        }

        #endregion
    }
}
