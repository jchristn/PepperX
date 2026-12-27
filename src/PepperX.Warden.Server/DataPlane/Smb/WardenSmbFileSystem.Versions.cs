namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using PepperX.Warden.Server.DataPlane.Snapshots;
    using ProtocolFileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// Previous versions (archive/FILE_PROTOCOLS_PLAN.md FP25). Every call is authorized as the same call on a live file is, and then for
    /// <c>SnapshotContent:Read</c> on the container.
    /// </summary>
    internal sealed partial class WardenSmbFileSystem
    {
        private const string _SnapshotOperation = "SNAPSHOT";

        /// <inheritdoc />
        public Task<OpenCifsFileInformation?> LookupPreviousVersionAsync(OpenCifsServerCallerContext context, string path, DateTime snapshotTimestampUtc, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(path);
            return RunAsync<OpenCifsFileInformation?>("QUERY_INFO", context, async session =>
            {
                // As in LookupAsync: this comes before the share modes of the open are checked.
                await _Connection.DecideSharingAsync(session, _Container, cancellationToken).ConfigureAwait(false);
                VersionLookup version = await VersionAtAsync(session, path, snapshotTimestampUtc, cancellationToken).ConfigureAwait(false);
                return version.Handle == null ? null : VersionInformationOf(version.Handle.Folder, version.Handle.File);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<DateTime>> EnumerateSnapshotsAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            if (!_Frontend.Settings.PreviousVersions) return Array.Empty<DateTime>();
            WardenFileCall call = WardenFileCall.Start(ProtocolEnum.Smb, "IOCTL");
            try
            {
                WardenSmbSession session = await SessionOfAsync(context, cancellationToken).ConfigureAwait(false);
                await RequireContainerAsync(cancellationToken).ConfigureAwait(false);
                await _Connection.AuthorizeAsync(session, "QUERY_INFO", _Container, cancellationToken).ConfigureAwait(false);
                await _Connection.AuthorizeAsync(session, _SnapshotOperation, _Container, cancellationToken).ConfigureAwait(false);
                List<DateTime> times = new List<DateTime>();
                foreach (FolderSnapshot folder in await _Frontend.Snapshots.FoldersAsync(_Container, 0, cancellationToken).ConfigureAwait(false)) times.Add(folder.AsOfUtc.ToUniversalTime());
                call.End(RequestOutcomeEnum.Success);
                return times;
            }
            catch (OperationCanceledException ex)
            {
                call.End(RequestOutcomeEnum.ClientError, ex);
                throw;
            }
            catch (Exception ex)
            {
                throw Failed("IOCTL", call, ex);
            }
        }

        // The version a path asks for, or null when it asks for the live file: it holds no time, or there is an entry with exactly
        // that name. A time without a snapshot, or a name the snapshot does not hold, gives a version without a handle.
        private async Task<VersionLookup?> VersionOfAsync(WardenSmbSession session, string sharePath, CancellationToken token)
        {
            if (!_Frontend.Settings.PreviousVersions || !SmbPreviousVersions.TryFind(sharePath, out string upToToken, out string rest, out DateTime time)) return null;
            if (await TryResolveAsync(await ContainerPathAsync(upToToken, false, token).ConfigureAwait(false), token).ConfigureAwait(false) != null) return null;
            return await VersionAtAsync(session, rest, time, token).ConfigureAwait(false);
        }

        // What the container held at a path at a time.
        private async Task<VersionLookup> VersionAtAsync(WardenSmbSession session, string sharePath, DateTime time, CancellationToken token)
        {
            if (!_Frontend.Settings.PreviousVersions) return new VersionLookup(null, NtStatus.ObjectPathNotFound);
            await _Connection.AuthorizeAsync(session, _SnapshotOperation, _Container, token).ConfigureAwait(false);
            string rest = sharePath.Replace('\\', '/').Trim('/');
            string wanted = SmbPreviousVersions.TokenOf(time);
            FolderSnapshot? folder = (await _Frontend.Snapshots.FoldersAsync(_Container, 0, token).ConfigureAwait(false))
                .Find(held => String.Equals(SmbPreviousVersions.TokenOf(held.AsOfUtc.ToUniversalTime()), wanted, StringComparison.Ordinal));
            if (folder == null) return new VersionLookup(null, NtStatus.ObjectPathNotFound);
            SnapshotFile? file = await _Frontend.Snapshots.LookupAsync(_Container, folder.SnapshotId, Join(folder.Path, rest), token).ConfigureAwait(false);
            if (file != null) return new VersionLookup(new WardenSmbVersionHandle(folder, file), NtStatus.Success);
            SnapshotFile? parent = rest.Length == 0 ? null : await _Frontend.Snapshots.LookupAsync(_Container, folder.SnapshotId, Join(folder.Path, ParentOf(rest)), token).ConfigureAwait(false);
            return new VersionLookup(null, parent != null && parent.Kind == FileKindEnum.Directory ? NtStatus.ObjectNameNotFound : NtStatus.ObjectPathNotFound);
        }

        private OpenCifsFileSystemCreateResult OpenVersion(VersionLookup version, OpenCifsFileSystemCreateRequest request)
        {
            bool open = request.Disposition == Smb2CreateDisposition.Open || request.Disposition == Smb2CreateDisposition.OpenIf;
            // With its time in a create context, OpenCIFS knows the open is of a read-only volume and refuses each write itself.
            if (!request.SnapshotTimestampUtc.HasValue && (!open || (request.DesiredAccess & SmbPreviousVersions.ChangeAccess) != 0 || (request.CreateOptions & Smb2CreateOptions.DeleteOnClose) != 0))
                return OpenCifsFileSystemCreateResult.Failure(NtStatus.AccessDenied);
            if (version.Handle == null) return OpenCifsFileSystemCreateResult.Failure(request.Disposition == Smb2CreateDisposition.OpenIf ? NtStatus.AccessDenied : version.Status);
            if (request.IsDirectory && !version.Handle.IsDirectory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.NotADirectory);
            if (!request.IsDirectory && version.Handle.IsDirectory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.FileIsADirectory);
            if (version.Handle.File.Kind == FileKindEnum.StructuredValue) return OpenCifsFileSystemCreateResult.Failure(NtStatus.AccessDenied);
            return OpenCifsFileSystemCreateResult.Success(version.Handle, Smb2CreateAction.Opened, VersionInformationOf(version.Handle.Folder, version.Handle.File));
        }

        // An open outlives nothing: once its snapshot is gone, or no longer offered or allowed, so is what it opened.
        private async Task RequireVersionAsync(WardenSmbSession session, WardenSmbVersionHandle handle, CancellationToken token)
        {
            await _Connection.AuthorizeAsync(session, _SnapshotOperation, _Container, token).ConfigureAwait(false);
            if (_Frontend.Settings.PreviousVersions
                && (await _Frontend.Snapshots.FoldersAsync(_Container, 0, token).ConfigureAwait(false)).Exists(folder => String.Equals(folder.SnapshotId, handle.Folder.SnapshotId, StringComparison.Ordinal))) return;
            throw new OpenCifsFileSystemException(NtStatus.FileClosed, "The snapshot of this previous version was deleted or expired.");
        }

        private OpenCifsFileInformation VersionInformationOf(FolderSnapshot folder, SnapshotFile file)
        {
            bool directory = file.Kind == FileKindEnum.Directory;
            OpenCifsFileInformation information = new OpenCifsFileInformation
            {
                FileId = SnapshotTreeNode.FileIdOf(folder.SnapshotId, file.ObjectId, file.Path),
                IsDirectory = directory,
                FileAttributes = SmbAttributeMapper.AttributesOf(file.Attributes, directory),
                NumberOfLinks = (uint)Math.Max(1, file.Attributes.LinkCount ?? 1)
            };
            if (!directory && file.Kind != FileKindEnum.File) information.FileAttributes = (information.FileAttributes & ~ProtocolFileAttributes.Normal) | ProtocolFileAttributes.ReadOnly;
            SmbAttributeMapper.ApplyTimes(file.Attributes, _CreatedUtc, information);
            if (directory) return information;
            long size = Math.Max(0, file.Attributes.SizeBytes ?? 0);
            long cluster = _Capabilities.ClusterSize;
            information.EndOfFile = size;
            information.AllocationSize = size == 0 ? 0 : ((size + cluster - 1) / cluster) * cluster;
            return information;
        }

        private async Task<int> ReadVersionAsync(WardenSmbSession session, WardenSmbVersionHandle handle, long offset, Memory<byte> buffer, CancellationToken token)
        {
            await RequireVersionAsync(session, handle, token).ConfigureAwait(false);
            if (handle.IsDirectory) throw new OpenCifsFileSystemException(NtStatus.FileIsADirectory, "The handle refers to a directory.");
            if (handle.File.Kind == FileKindEnum.Symlink)
            {
                // A link reads as a small file that holds where it points.
                ReadOnlySpan<byte> target = System.Text.Encoding.UTF8.GetBytes(handle.File.Attributes.SymlinkTarget ?? String.Empty);
                if (offset >= target.Length) return 0;
                target = target.Slice((int)offset, Math.Min(buffer.Length, target.Length - (int)offset));
                target.CopyTo(buffer.Span);
                return target.Length;
            }

            if (handle.File.Kind != FileKindEnum.File) return 0;
            int total = 0;
            while (total < buffer.Length)
            {
                int want = Math.Min(buffer.Length - total, FilesSettings.MaxRangeIoBytes);
                NfsNodeRead read = await _Frontend.Snapshots.ReadDataAsync(_Container, handle.Folder.SnapshotId, handle.File.NodeId, offset + total, want, token).ConfigureAwait(false);
                read.Data.AsSpan().CopyTo(buffer.Span.Slice(total));
                total += read.Data.Length;
                if (read.Eof || read.Data.Length < want) break;
            }

            return total;
        }

        private async Task<OpenCifsDirectoryPage> ListVersionAsync(WardenSmbSession session, WardenSmbVersionHandle handle, OpenCifsDirectoryEnumerationRequest request, CancellationToken token)
        {
            await RequireVersionAsync(session, handle, token).ConfigureAwait(false);
            SnapshotFileList page = await _Frontend.Snapshots.ListAsync(_Container, handle.Folder.SnapshotId, handle.File.NodeId, request.ResumeToken, Math.Clamp(request.MaximumEntries, 1, _MaxDirectoryPage), token).ConfigureAwait(false)
                ?? throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The listing cannot go on from there.");
            List<OpenCifsDirectoryEntry> entries = new List<OpenCifsDirectoryEntry>(page.Objects.Count);
            foreach (SnapshotFile file in page.Objects)
            {
                // As in a live folder: a name that is not text has no SMB spelling.
                if (file.NameBase64 == null) entries.Add(new OpenCifsDirectoryEntry(file.Name, VersionInformationOf(handle.Folder, file)));
            }

            return new OpenCifsDirectoryPage(entries, page.EndOfResults ? null : page.ContinuationToken);
        }

        // What a path that asks for a previous version comes to: an open, or why there is none.
        private sealed class VersionLookup
        {
            internal WardenSmbVersionHandle? Handle { get; }

            internal NtStatus Status { get; }

            internal VersionLookup(WardenSmbVersionHandle? handle, NtStatus status)
            {
                Handle = handle;
                Status = status;
            }
        }
    }
}
