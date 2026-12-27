namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using ProtocolFileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// Previous versions (archive/FILE_PROTOCOLS_PLAN.md FP25): the snapshots that hold the share's folder, read-only. A client names the time
    /// in a create context (TWRP), as Windows, smbclient, and <c>mount -o snapshot=</c> do, or in the path
    /// (<c>folder\@GMT-2026.03.07-14.30.05\file</c>). Both open the same file, with the same share modes and locks. Whoever may read
    /// the share may read them.
    /// </summary>
    public sealed partial class SmbFileSystem
    {
        #region Public-Methods

        /// <inheritdoc />
        public Task<OpenCifsFileInformation?> LookupPreviousVersionAsync(OpenCifsServerCallerContext context, string path, DateTime snapshotTimestampUtc, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(path);
            CifsStateFlow.NameClient(context?.Identity?.Principal ?? context?.UserName, context?.ClientEndPoint?.Address);
            return RunAsync<OpenCifsFileInformation?>("QUERY_INFO", 0, async () =>
            {
                VersionLookup version = await VersionAtAsync(path, snapshotTimestampUtc, cancellationToken).ConfigureAwait(false);
                return version.Handle == null ? null : InformationOf(version.Handle.Folder.Snapshot, version.Handle.Node);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<DateTime>> EnumerateSnapshotsAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            return RunAsync<IReadOnlyList<DateTime>>("IOCTL", 0, async () =>
            {
                List<DateTime> times = new List<DateTime>();
                foreach (SnapshotFolder folder in await VersionsAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (folder.Snapshot.AsOfUtc.HasValue) times.Add(folder.Snapshot.AsOfUtc.Value);
                }
                return times;
            }, cancellationToken);
        }

        #endregion

        #region Private-Methods

        private SnapshotTreeService? SnapshotTree
        {
            get
            {
                return _Frontend.Settings.Smb.PreviousVersions ? _Frontend.FileSystem.SnapshotTree : null;
            }
        }

        // The snapshots that hold the share's folder, newest first.
        private async Task<IReadOnlyList<SnapshotFolder>> VersionsAsync(CancellationToken token)
        {
            SnapshotTreeService? tree = SnapshotTree;
            if (tree == null) return Array.Empty<SnapshotFolder>();
            return await tree.FoldersAsync(_ContainerId, _Share.FolderObjectId == 0 ? _RootObjectId : _Share.FolderObjectId, token).ConfigureAwait(false);
        }

        // The version a path asks for, or null when it asks for the live file: it holds no time, or there is an entry with exactly
        // that name. A time without a snapshot, or a name the snapshot does not hold, gives a version without a node.
        private async Task<VersionLookup?> VersionOfAsync(string sharePath, CancellationToken token)
        {
            if (SnapshotTree == null || !SmbPreviousVersions.TryFind(sharePath, out string upToToken, out string rest, out DateTime time)) return null;
            if (await TryResolveAsync(await ContainerPathAsync(upToToken, false, token).ConfigureAwait(false), token).ConfigureAwait(false) != null) return null;
            return await VersionAtAsync(rest, time, token).ConfigureAwait(false);
        }

        // What the share held at a path at a time.
        private async Task<VersionLookup> VersionAtAsync(string sharePath, DateTime time, CancellationToken token)
        {
            SnapshotTreeService? tree = SnapshotTree;
            if (tree == null) return new VersionLookup(null, NtStatus.ObjectPathNotFound);
            string rest = sharePath.Replace('\\', '/').Trim('/');
            SnapshotFolder? folder = SmbPreviousVersions.Find(await VersionsAsync(token).ConfigureAwait(false), time);
            if (folder == null) return new VersionLookup(null, NtStatus.ObjectPathNotFound);
            SnapshotTreeNode? node = await tree.LookupAsync(_Container, folder.Snapshot, Join(folder.Path, rest), token).ConfigureAwait(false);
            if (node != null) return new VersionLookup(new SmbVersionHandle(folder, node), NtStatus.Success);
            SnapshotTreeNode? parent = rest.Length == 0 ? null : await tree.LookupAsync(_Container, folder.Snapshot, Join(folder.Path, ParentOf(rest)), token).ConfigureAwait(false);
            return new VersionLookup(null, parent != null && parent.Kind == FsEntryKindEnum.Directory ? NtStatus.ObjectNameNotFound : NtStatus.ObjectPathNotFound);
        }

        private OpenCifsFileSystemCreateResult OpenVersion(VersionLookup version, OpenCifsFileSystemCreateRequest request)
        {
            bool open = request.Disposition == Smb2CreateDisposition.Open || request.Disposition == Smb2CreateDisposition.OpenIf;
            // With its time in a create context, OpenCIFS knows the open is of a read-only volume: it grants write access, as Windows
            // does, and refuses each write itself. A path does not tell it, so the open is refused here.
            if (!request.SnapshotTimestampUtc.HasValue && (!open || (request.DesiredAccess & SmbPreviousVersions.ChangeAccess) != 0 || (request.CreateOptions & Smb2CreateOptions.DeleteOnClose) != 0))
                return OpenCifsFileSystemCreateResult.Failure(NtStatus.AccessDenied);
            if (version.Handle == null) return OpenCifsFileSystemCreateResult.Failure(request.Disposition == Smb2CreateDisposition.OpenIf ? NtStatus.AccessDenied : version.Status);
            if (request.IsDirectory && !version.Handle.IsDirectory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.NotADirectory);
            if (!request.IsDirectory && version.Handle.IsDirectory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.FileIsADirectory);
            if (version.Handle.Node.Kind == FsEntryKindEnum.Structured) return OpenCifsFileSystemCreateResult.Failure(NtStatus.AccessDenied);
            return OpenCifsFileSystemCreateResult.Success(version.Handle, Smb2CreateAction.Opened, InformationOf(version.Handle.Folder.Snapshot, version.Handle.Node));
        }

        // An open outlives nothing: once its snapshot is gone, or no longer offered, so is what it opened.
        private async Task<SnapshotTreeService> RequireVersionAsync(SmbVersionHandle handle, CancellationToken token)
        {
            SnapshotTreeService? tree = SnapshotTree;
            if (tree != null)
            {
                foreach (SnapshotFolder folder in await VersionsAsync(token).ConfigureAwait(false))
                {
                    if (String.Equals(folder.Snapshot.Id, handle.Folder.Snapshot.Id, StringComparison.Ordinal)) return tree;
                }
            }
            throw new OpenCifsFileSystemException(NtStatus.FileClosed, "The snapshot of this previous version was deleted or expired.");
        }

        private OpenCifsFileInformation InformationOf(Snapshot snapshot, SnapshotTreeNode node)
        {
            PosixAttributes posix = _Frontend.FileSystem.SnapshotTree!.PosixOf(_Container, snapshot, node);
            Models.FileAttributes attributes = Models.FileAttributes.Settable(posix);
            attributes.ChangedUtc = posix.ChangedUtc;
            attributes.BirthUtc = posix.BirthUtc;
            bool directory = node.Kind == FsEntryKindEnum.Directory;
            OpenCifsFileInformation information = new OpenCifsFileInformation
            {
                FileId = SnapshotTreeNode.FileIdOf(snapshot.Id, node.ObjectId, node.Path),
                IsDirectory = directory,
                FileAttributes = SmbAttributeMapper.AttributesOf(attributes, directory),
                NumberOfLinks = (uint)node.LinkCount
            };
            if (!directory && node.Kind != FsEntryKindEnum.File) information.FileAttributes = (information.FileAttributes & ~ProtocolFileAttributes.Normal) | ProtocolFileAttributes.ReadOnly;
            SmbAttributeMapper.ApplyTimes(attributes, _ContainerCreatedUtc, information);
            if (directory) return information;
            long cluster = _Capabilities.ClusterSize;
            information.EndOfFile = node.SizeBytes;
            information.AllocationSize = checked((node.SizeBytes + cluster - 1) / cluster) * cluster;
            return information;
        }

        private async Task<int> ReadVersionAsync(SmbVersionHandle handle, long offset, Memory<byte> buffer, CancellationToken token)
        {
            SnapshotTreeService tree = await RequireVersionAsync(handle, token).ConfigureAwait(false);
            if (handle.IsDirectory) throw new OpenCifsFileSystemException(NtStatus.FileIsADirectory, "The handle refers to a directory.");
            if (handle.Node.Kind != FsEntryKindEnum.File && handle.Node.Kind != FsEntryKindEnum.Symlink) return 0;
            int total = 0;
            while (total < buffer.Length)
            {
                int want = Math.Min(buffer.Length - total, FilesSettings.MaxRangeIoBytes);
                FileReadResult read = await tree.ReadDataAsync(handle.Folder.Snapshot, handle.Node, offset + total, want, token).ConfigureAwait(false);
                read.Data.AsSpan().CopyTo(buffer.Span.Slice(total));
                total += read.Data.Length;
                if (read.Eof || read.Data.Length < want) break;
            }
            return total;
        }

        private async Task<OpenCifsDirectoryPage> ListVersionAsync(SmbVersionHandle handle, OpenCifsDirectoryEnumerationRequest request, CancellationToken token)
        {
            SnapshotTreeService tree = await RequireVersionAsync(handle, token).ConfigureAwait(false);
            SnapshotTreePage page = await tree.ListAsync(handle.Folder.Snapshot, handle.Node, request.ResumeToken, Math.Clamp(request.MaximumEntries, 1, _MaxDirectoryPage), token).ConfigureAwait(false)
                ?? throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The listing cannot go on from there.");
            List<OpenCifsDirectoryEntry> entries = new List<OpenCifsDirectoryEntry>(page.Nodes.Count);
            foreach (SnapshotTreeNode node in page.Nodes)
            {
                // As in a live folder: a name that is not text has no SMB spelling.
                if (RedisKeyCodec.IsText(node.Name)) entries.Add(new OpenCifsDirectoryEntry(node.Name, InformationOf(handle.Folder.Snapshot, node)));
            }
            return new OpenCifsDirectoryPage(entries, page.More ? page.Nodes[page.Nodes.Count - 1].NodeId : null);
        }

        // Windows restores a previous version with a server-side copy. The snapshot shares no pieces with live files, so the bytes
        // are read and written.
        private async Task CopyVersionAsync(SmbVersionHandle source, long sourceOffset, SmbFileHandle destination, long destinationOffset, int length, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken token)
        {
            if (source.IsDirectory) throw new OpenCifsFileSystemException(NtStatus.FileIsADirectory, "The handle refers to a directory.");
            if (sourceOffset + length > source.Node.SizeBytes) throw new OpenCifsFileSystemException(NtStatus.InvalidViewSize, "The source range passes the end of the source file.");
            byte[] buffer = new byte[Math.Min(length, FilesSettings.MaxRangeIoBytes)];
            int done = 0;
            while (done < length)
            {
                int count = Math.Min(length - done, buffer.Length);
                int read = await ReadVersionAsync(source, sourceOffset + done, buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (read < count) throw new OpenCifsFileSystemException(NtStatus.EndOfFile, "The previous version ended early.");
                await WriteCoreAsync(destination, destinationOffset + done, buffer.AsMemory(0, count), timestampUpdates, token).ConfigureAwait(false);
                done += count;
            }
        }

        // What a path that asks for a previous version comes to: an open, or why there is none.
        private sealed class VersionLookup
        {
            internal SmbVersionHandle? Handle { get; }

            internal NtStatus Status { get; }

            internal VersionLookup(SmbVersionHandle? handle, NtStatus status)
            {
                Handle = handle;
                Status = status;
            }
        }

        #endregion
    }
}
