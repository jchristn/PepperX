namespace PepperX.Warden.Server.DataPlane.Snapshots
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Server.DataPlane.Nfs;

    /// <summary>
    /// The snapshots of live folders as Warden's NFS and SMB servers read them from the node (archive/FILE_PROTOCOLS_PLAN.md FP25). It
    /// decides nothing about who may read them: its callers authorize the live folder and the snapshots before they ask.
    /// Thread-safe.
    /// </summary>
    public sealed class WardenSnapshotTree
    {
        private const int _MaxCachedFolders = 4096;
        private const int _MaxCachedFiles = 16384;
        private const long _FileCacheMs = 30000;
        private readonly NfsNodeClient _Node;
        private readonly ConcurrentDictionary<string, CachedFolders> _Folders = new ConcurrentDictionary<string, CachedFolders>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, CachedFile> _Files = new ConcurrentDictionary<string, CachedFile>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="node">Node client.</param>
        /// <exception cref="ArgumentNullException"><paramref name="node"/> is null.</exception>
        public WardenSnapshotTree(NfsNodeClient node)
        {
            _Node = node ?? throw new ArgumentNullException(nameof(node));
        }

        /// <summary>
        /// Whether a path is a folder or something under it.
        /// </summary>
        /// <param name="path">Path in a snapshot.</param>
        /// <param name="folder">Folder; empty for the root folder.</param>
        /// <returns>True when it is.</returns>
        public static bool IsUnder(string path, string folder)
        {
            ArgumentNullException.ThrowIfNull(path);
            ArgumentNullException.ThrowIfNull(folder);
            return folder.Length == 0 || String.Equals(path, folder, StringComparison.Ordinal) || path.StartsWith(folder + "/", StringComparison.Ordinal);
        }

        /// <summary>
        /// The snapshots that hold a live folder, newest first; kept for a second, and never past a snapshot's expiry.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="folderId">Object ID of the folder; 0 for the root folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots.</returns>
        public async Task<List<FolderSnapshot>> FoldersAsync(FrontendContainer container, long folderId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(container);
            string key = container.Id + "/" + folderId.ToString(CultureInfo.InvariantCulture);
            long now = Environment.TickCount64;
            if (!_Folders.TryGetValue(key, out CachedFolders? cached) || now - cached.ReadMs >= SnapshotTreeService.FolderCacheMs)
            {
                cached = new CachedFolders(now, await _Node.ListFolderSnapshotsAsync(container.BackendName, folderId, token).ConfigureAwait(false));
                if (_Folders.Count >= _MaxCachedFolders) _Folders.Clear();
                _Folders[key] = cached;
            }

            DateTime utc = DateTime.UtcNow;
            return cached.Folders.FindAll(folder => !folder.ExpiresUtc.HasValue || folder.ExpiresUtc.Value.ToUniversalTime() > utc);
        }

        /// <summary>
        /// A file or folder of a snapshot by its node ID. What a snapshot holds does not change, so it is kept a while.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="nodeId">Node ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The file or folder, or null.</returns>
        public async Task<SnapshotFile?> ReadAsync(FrontendContainer container, string snapshotId, string nodeId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(container);
            string key = snapshotId + "/" + nodeId;
            if (_Files.TryGetValue(key, out CachedFile? cached) && Environment.TickCount64 - cached.ReadMs < _FileCacheMs
                && (!cached.File.ExpiresUtc.HasValue || cached.File.ExpiresUtc.Value.ToUniversalTime() > DateTime.UtcNow)) return cached.File;
            SnapshotFile? file = await _Node.ReadSnapshotFileAsync(container.BackendName, snapshotId, null, nodeId, token).ConfigureAwait(false);
            if (file == null) _Files.TryRemove(key, out _);
            else Keep(snapshotId, file);
            return file;
        }

        /// <summary>
        /// A file or folder of a snapshot by its path then.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="path">Path from the container root.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The file or folder, or null.</returns>
        public async Task<SnapshotFile?> LookupAsync(FrontendContainer container, string snapshotId, string path, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(container);
            SnapshotFile? file = await _Node.ReadSnapshotFileAsync(container.BackendName, snapshotId, path, null, token).ConfigureAwait(false);
            if (file != null) Keep(snapshotId, file);
            return file;
        }

        /// <summary>
        /// A page of a folder of a snapshot.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="nodeId">The folder's node ID.</param>
        /// <param name="continuationToken">Token to go on from, or null.</param>
        /// <param name="maxResults">Most entries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page, or null when the token is not one of the folder's.</returns>
        public Task<SnapshotFileList?> ListAsync(FrontendContainer container, string snapshotId, string nodeId, string? continuationToken, int maxResults, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(container);
            return _Node.ListSnapshotFilesAsync(container.BackendName, snapshotId, nodeId, continuationToken, maxResults, token);
        }

        /// <summary>
        /// Bytes of a file of a snapshot.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="snapshotId">Snapshot identifier.</param>
        /// <param name="nodeId">The file's node ID.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="count">Most bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes.</returns>
        public Task<NfsNodeRead> ReadDataAsync(FrontendContainer container, string snapshotId, string nodeId, long offset, int count, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(container);
            return _Node.ReadSnapshotDataAsync(container.BackendName, snapshotId, nodeId, offset, count, token);
        }

        private void Keep(string snapshotId, SnapshotFile file)
        {
            // A folder that is no object of its own is there while a name under it is, which may expire: it is read each time.
            if (file.Kind == FileKindEnum.Directory && file.ObjectId <= 0 && file.Path.Length > 0) return;
            if (_Files.Count >= _MaxCachedFiles) _Files.Clear();
            _Files[snapshotId + "/" + file.NodeId] = new CachedFile(Environment.TickCount64, file);
        }

        // The snapshots of a folder, and when they were read.
        private sealed class CachedFolders
        {
            internal long ReadMs { get; }

            internal List<FolderSnapshot> Folders { get; }

            internal CachedFolders(long readMs, List<FolderSnapshot> folders)
            {
                ReadMs = readMs;
                Folders = folders;
            }
        }

        // A file or folder of a snapshot, and when it was read.
        private sealed class CachedFile
        {
            internal long ReadMs { get; }

            internal SnapshotFile File { get; }

            internal CachedFile(long readMs, SnapshotFile file)
            {
                ReadMs = readMs;
                File = file;
            }
        }
    }
}
