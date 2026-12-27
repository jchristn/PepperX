namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Snapshots as folders and files (archive/FILE_PROTOCOLS_PLAN.md FP25): what the REST routes and a Warden read.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Public-Methods

        /// <summary>
        /// The snapshots that hold a live folder, newest first: those that NFS shows in its <c>.snapshot</c> and SMB as its previous
        /// versions.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="folderId">Object ID of the folder; 0 for the root folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots.</returns>
        /// <exception cref="FileSystemException">The ID names nothing, or no folder.</exception>
        public async Task<List<FolderSnapshot>> ListFolderSnapshotsAsync(string containerName, long folderId, CancellationToken token = default)
        {
            SnapshotTreeService tree = Tree();
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            FsEntry folder = await LocateAsync(container, folderId, token).ConfigureAwait(false);
            if (folder.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, folder.Path, null);
            List<FolderSnapshot> result = new List<FolderSnapshot>();
            foreach (SnapshotFolder held in await tree.FoldersAsync(container.Id, folder.ObjectId, token).ConfigureAwait(false))
            {
                result.Add(new FolderSnapshot
                {
                    SnapshotId = held.Snapshot.Id,
                    Name = held.Snapshot.Name,
                    AsOfUtc = held.Snapshot.AsOfUtc!.Value,
                    ExpiresUtc = held.Snapshot.ExpiresUtc,
                    Path = held.Path
                });
            }
            return result;
        }

        /// <summary>
        /// Read what a snapshot holds at a path, or under an identifier.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="snapshotName">Snapshot name or identifier.</param>
        /// <param name="path">Path as it was then; empty for the root folder. Not used when <paramref name="nodeId"/> is given.</param>
        /// <param name="nodeId">Identifier within the snapshot, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The file or folder.</returns>
        /// <exception cref="FileSystemException">The snapshot does not hold it.</exception>
        public async Task<SnapshotFile> ReadSnapshotFileAsync(string containerName, string snapshotName, string? path, string? nodeId, CancellationToken token = default)
        {
            SnapshotTreeService tree = Tree();
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            Snapshot snapshot = await tree.ReadyAsync(containerName, snapshotName, token).ConfigureAwait(false);
            SnapshotTreeNode node = await NodeAsync(tree, container, snapshot, path, nodeId, token).ConfigureAwait(false);
            SnapshotFile result = FileOf(tree, container, snapshot, node);
            if (node.Kind == FsEntryKindEnum.Symlink) result.Attributes.SymlinkTarget = await tree.ReadLinkAsync(snapshot, node, token).ConfigureAwait(false);
            return result;
        }

        /// <summary>
        /// List a folder of a snapshot by page.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="snapshotName">Snapshot name or identifier.</param>
        /// <param name="path">Path as it was then; empty for the root folder. Not used when <paramref name="nodeId"/> is given.</param>
        /// <param name="nodeId">Identifier within the snapshot, or null.</param>
        /// <param name="maxResults">Most entries; clamped to 1 to 1000.</param>
        /// <param name="continuationToken">Token of the page before, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="ArgumentException">The continuation token is not one of this folder's.</exception>
        /// <exception cref="FileSystemException">The snapshot does not hold it, or it is no folder.</exception>
        public async Task<SnapshotFileList> ListSnapshotFilesAsync(string containerName, string snapshotName, string? path, string? nodeId, int maxResults, string? continuationToken, CancellationToken token = default)
        {
            SnapshotTreeService tree = Tree();
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            Snapshot snapshot = await tree.ReadyAsync(containerName, snapshotName, token).ConfigureAwait(false);
            SnapshotTreeNode node = await NodeAsync(tree, container, snapshot, path, nodeId, token).ConfigureAwait(false);
            if (node.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, node.Path, null);
            int max = Math.Clamp(maxResults, 1, SnapshotTreeService.MaxPage);
            SnapshotTreePage page = await tree.ListAsync(snapshot, node, continuationToken, max, token).ConfigureAwait(false)
                ?? throw new ArgumentException("The continuation token was not returned by a listing of this folder.");
            SnapshotFileList result = new SnapshotFileList { SnapshotId = snapshot.Id, NodeId = node.NodeId, Path = node.Path, MaxResults = max, EndOfResults = !page.More };
            foreach (SnapshotTreeNode child in page.Nodes) result.Objects.Add(FileOf(tree, container, snapshot, child));
            if (page.More) result.ContinuationToken = page.Nodes[page.Nodes.Count - 1].NodeId;
            return result;
        }

        /// <summary>
        /// Read bytes of a file as a snapshot holds it.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="snapshotName">Snapshot name or identifier.</param>
        /// <param name="path">Path as it was then. Not used when <paramref name="nodeId"/> is given.</param>
        /// <param name="nodeId">Identifier within the snapshot, or null.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="count">Most bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes, fewer at the end of the file.</returns>
        /// <exception cref="FileSystemException">The snapshot does not hold it, or it is no file.</exception>
        public async Task<FileReadResult> ReadSnapshotDataAsync(string containerName, string snapshotName, string? path, string? nodeId, long offset, int count, CancellationToken token = default)
        {
            SnapshotTreeService tree = Tree();
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            Snapshot snapshot = await tree.ReadyAsync(containerName, snapshotName, token).ConfigureAwait(false);
            SnapshotTreeNode node = await NodeAsync(tree, container, snapshot, path, nodeId, token).ConfigureAwait(false);
            if (node.Kind == FsEntryKindEnum.Directory) throw IsADirectory(container, node.Path);
            if (node.Kind != FsEntryKindEnum.File) throw NotAFile(container, new FsEntry { Path = node.Path, Name = node.Name, Kind = node.Kind, ObjectId = node.ObjectId });
            return await tree.ReadDataAsync(snapshot, node, offset, count, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private SnapshotTreeService Tree()
        {
            return SnapshotTree ?? throw NoNamespace();
        }

        private static async Task<SnapshotTreeNode> NodeAsync(SnapshotTreeService tree, Container container, Snapshot snapshot, string? path, string? nodeId, CancellationToken token)
        {
            if (nodeId != null)
            {
                if (!SnapshotTreeNode.IsNodeId(nodeId)) throw new ArgumentException("node must be a NodeId: " + SnapshotTreeNode.NodeIdLength + " lowercase hexadecimal characters.");
                return await tree.ReadAsync(snapshot, nodeId, token).ConfigureAwait(false)
                    ?? throw new FileSystemException(ApiErrorEnum.StaleObject, 404, "Snapshot '" + snapshot.Name + "' holds nothing with that NodeId.", Context("NodeId", nodeId));
            }
            string wanted = TrimSlashes(path ?? String.Empty);
            return await tree.LookupAsync(container, snapshot, wanted, token).ConfigureAwait(false)
                ?? throw new FileSystemException(ApiErrorEnum.NotFound, 404, "Snapshot '" + snapshot.Name + "' does not hold '" + Display(wanted) + "'.", Context("Path", wanted));
        }

        private static SnapshotFile FileOf(SnapshotTreeService tree, Container container, Snapshot snapshot, SnapshotTreeNode node)
        {
            PosixAttributes posix = tree.PosixOf(container, snapshot, node);
            return new SnapshotFile
            {
                NodeId = node.NodeId,
                Name = node.Name,
                NameBase64 = RedisKeyCodec.IsText(node.Name) ? null : RedisKeyCodec.ToBase64(node.Name),
                Path = node.Path,
                Kind = KindOf(node.Kind),
                ObjectId = node.ObjectId,
                ExpiresUtc = node.Record?.ExpiresUtc,
                Attributes = new FileEntryAttributes
                {
                    SizeBytes = node.Kind == FsEntryKindEnum.Directory ? null : node.SizeBytes,
                    ValueType = node.Kind == FsEntryKindEnum.Structured ? node.Record?.ValueType : null,
                    Mode = FileAttributes.FormatMode(posix.Mode),
                    Uid = posix.Uid,
                    Gid = posix.Gid,
                    LinkCount = posix.LinkCount,
                    AccessedUtc = posix.AccessedUtc,
                    ModifiedUtc = posix.ModifiedUtc,
                    ChangedUtc = posix.ChangedUtc,
                    BirthUtc = posix.BirthUtc,
                    DosAttributes = FileAttributes.DosNames(posix.DosAttributes)
                }
            };
        }

        #endregion
    }
}
