namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using ProtocolFileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// Namespace work of <see cref="SmbFileSystem"/>: paths, case-insensitive names, create, rename, delete, and the
    /// translation of objects into SMB file information.
    /// </summary>
    public sealed partial class SmbFileSystem
    {
        #region Internal-Methods

        /// <summary>
        /// The container path of the shared folder now: empty for a share of the root. Null when the folder is gone.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Path, or null.</returns>
        internal async Task<string?> FolderPathAsync(CancellationToken token)
        {
            long folder = _Share.FolderObjectId;
            if (folder == 0 || folder == _RootObjectId) return String.Empty;
            return await Names.PathOfAsync(_ContainerId, folder, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private const int _OkStatus = 200;

        private async Task<T> RunAsync<T>(string operation, long bytesIn, Func<Task<T>> body, CancellationToken token, Func<T, long>? bytesOut = null, bool skipRevoked = false)
        {
            long start = Stopwatch.GetTimestamp();
            Activity? span = FileOperationTelemetry.Start(FileOperationTelemetry.Smb, operation);
            try
            {
                token.ThrowIfCancellationRequested();
                if (Revoked && !skipRevoked) throw new OpenCifsFileSystemException(NtStatus.NetworkNameDeleted, "SMB share '" + _Share.Name + "' was deleted, or its container or folder is gone.");
                // OpenCIFS tells this share's clients about what the body changes (FP12.1).
                using ChangeOrigin origin = ChangeOrigin.Begin(_Share.Id, false);
                T result = await body().ConfigureAwait(false);
                _Frontend.Record(operation, _Share.ContainerName, _OkStatus, start, bytesIn, bytesOut != null ? bytesOut(result) : 0, span, null);
                return result;
            }
            catch (OperationCanceledException)
            {
                span?.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                OpenCifsFileSystemException mapped = SmbErrors.ToSeam(ex);
                _Frontend.Record(operation, _Share.ContainerName, StatusCodeOf(mapped.Status), start, bytesIn, 0, span, ex);
                if (mapped.Status == NtStatus.InternalError) _Frontend.LogError("SMB " + operation + " on share " + _Share.Name + " failed", ex);
                throw mapped;
            }
        }

        private static int StatusCodeOf(NtStatus status)
        {
            switch (status)
            {
                case NtStatus.InternalError: return 500;
                case NtStatus.InsufficientResources: return 503;
                case NtStatus.AccessDenied: return 403;
                case NtStatus.ObjectNameNotFound:
                case NtStatus.ObjectPathNotFound:
                case NtStatus.NetworkNameDeleted: return 404;
                case NtStatus.ObjectNameCollision:
                case NtStatus.DirectoryNotEmpty:
                case NtStatus.LockNotGranted:
                case NtStatus.SharingViolation: return 409;
                case NtStatus.DiskFull: return 507;
                default: return 400;
            }
        }

        private async Task RunVoidAsync(string operation, long bytesIn, Func<Task<bool>> body, CancellationToken token, bool skipRevoked = false)
        {
            await RunAsync<bool>(operation, bytesIn, body, token, null, skipRevoked).ConfigureAwait(false);
        }

        private static SmbFileHandle HandleOf(IOpenCifsFileHandle handle)
        {
            if (handle is SmbFileHandle smb) return smb;
            if (handle is SmbVersionHandle) throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "A previous version is read-only.");
            throw new OpenCifsFileSystemException(NtStatus.InvalidHandle, "The handle does not belong to a PepperX share.");
        }

        private static void RequireFile(SmbFileHandle handle)
        {
            if (handle.IsDirectory) throw new OpenCifsFileSystemException(NtStatus.FileIsADirectory, "The handle refers to a directory.");
        }

        private void RequireWritable()
        {
            if (_Share.ReadOnly) throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "SMB share '" + _Share.Name + "' is read-only.");
        }

        private INamespaceMethods Names
        {
            get
            {
                return _Frontend.Db.Namespace ?? throw new OpenCifsFileSystemException(NtStatus.NotSupported, "This controller has no namespace, so it cannot serve SMB.");
            }
        }

        // The container path of the shared folder: empty for a share of the root, else the folder's current path.
        private async Task<string> PrefixAsync(CancellationToken token)
        {
            return await FolderPathAsync(token).ConfigureAwait(false)
                ?? throw new OpenCifsFileSystemException(NtStatus.NetworkNameDeleted, "The folder of SMB share '" + _Share.Name + "' no longer exists.");
        }

        // A share path ('a\b', '' for the share root) as a container path, with the names of existing parts in their stored
        // case on a case-insensitive container (F14). With keepLeaf the last part keeps the case the client sent.
        private async Task<string> ContainerPathAsync(string sharePath, bool keepLeaf, CancellationToken token)
        {
            string prefix = await PrefixAsync(token).ConfigureAwait(false);
            string relative = sharePath.Replace('\\', '/').Trim('/');
            if (relative.Length == 0) return prefix;
            // A key holds at most Storage.MaxKeyBytes; a longer path is a bad name, not a full disk.
            if (System.Text.Encoding.UTF8.GetByteCount(prefix) + 1 + System.Text.Encoding.UTF8.GetByteCount(relative) > _Frontend.Settings.Storage.MaxKeyBytes)
                throw new OpenCifsFileSystemException(NtStatus.ObjectNameInvalid, "The path is longer than Storage.MaxKeyBytes.");
            if (!_Insensitive) return Join(prefix, relative);
            if (!keepLeaf) return await CanonicalAsync(prefix, relative, token).ConfigureAwait(false);
            int slash = relative.LastIndexOf('/');
            string parent = slash < 0 ? String.Empty : relative.Substring(0, slash);
            string leaf = slash < 0 ? relative : relative.Substring(slash + 1);
            string folder = parent.Length == 0 ? prefix : await CanonicalAsync(prefix, parent, token).ConfigureAwait(false);
            return Join(folder, leaf);
        }

        private async Task<string> CanonicalAsync(string prefix, string relative, CancellationToken token)
        {
            string exact = Join(prefix, relative);
            if (await Names.LookupAsync(_ContainerId, exact, token).ConfigureAwait(false) != null) return exact;
            string[] parts = relative.Split('/');
            string current = prefix;
            for (int i = 0; i < parts.Length; i++)
            {
                string candidate = Join(current, parts[i]);
                if (await Names.LookupAsync(_ContainerId, candidate, token).ConfigureAwait(false) == null)
                {
                    string? stored = await FindIgnoringCaseAsync(current, parts[i], token).ConfigureAwait(false);
                    if (stored == null)
                    {
                        // The rest does not exist: it keeps the client's spelling (for a create).
                        for (int j = i + 1; j < parts.Length; j++) candidate = Join(candidate, parts[j]);
                        return candidate;
                    }
                    candidate = Join(current, stored);
                }
                current = candidate;
            }
            return current;
        }

        // The stored spelling of a name in a folder, compared ignoring case, or null. FsNamespaceService compares names
        // exactly; the folded unique index of a case-insensitive container only keeps two spellings from coexisting.
        private async Task<string?> FindIgnoringCaseAsync(string folder, string name, CancellationToken token)
        {
            string? cursor = null;
            while (true)
            {
                EnumerationResult<FsEntry> page;
                try
                {
                    page = await Names.ReadDirectoryAsync(_ContainerId, folder, cursor, _MaxDirectoryPage, token).ConfigureAwait(false);
                }
                catch (PepperXException)
                {
                    return null;
                }
                foreach (FsEntry entry in page.Objects)
                {
                    if (String.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) return entry.Name;
                }
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return null;
                cursor = page.ContinuationToken;
            }
        }

        private async Task<FileObject?> TryResolveAsync(string path, CancellationToken token)
        {
            try
            {
                FileResolution resolved = await _Frontend.FileSystem.ResolveAsync(_ContainerName, path, false, token).ConfigureAwait(false);
                return resolved.Object;
            }
            catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.NotFound || ex.ErrorType == ApiErrorEnum.NotADirectory || ex.ErrorType == ApiErrorEnum.StaleObject)
            {
                return null;
            }
            catch (ObjectNotFoundException)
            {
                return null;
            }
        }

        // The mark is CommitMark() from before the value was read. A close can commit a file's writes after its row was read and
        // before its open is looked at; the size would then be the one from before the writes.
        private async Task<OpenCifsFileInformation> InformationOfAsync(FileObject value, long mark, CancellationToken token)
        {
            for (int attempt = 0; attempt < _MaxReadsAgain && value.Kind == FileKindEnum.File; attempt++)
            {
                OpenCifsFileInformation read = NewInformation(value.ObjectId, value.Kind, value.FileAttributes);
                await SizeAsync(read, value.ObjectId, value.SizeBytes, token).ConfigureAwait(false);
                if (!_Frontend.Data.CommittedSince(value.ObjectId, mark)) return read;
                mark = _Frontend.Data.CommitMark();
                value = await _Frontend.FileSystem.ReadObjectAsync(_ContainerName, value.ObjectId, token).ConfigureAwait(false);
            }
            bool directory = value.Kind == FileKindEnum.Directory;
            OpenCifsFileInformation information = NewInformation(value.ObjectId, value.Kind, value.FileAttributes);
            if (!directory) await SizeAsync(information, value.ObjectId, value.SizeBytes, token).ConfigureAwait(false);
            return information;
        }

        private async Task<OpenCifsFileInformation> InformationOfAsync(FileEntry entry, long mark, CancellationToken token)
        {
            OpenCifsFileInformation information = NewInformation(entry.ObjectId, entry.Kind, entry.Attributes);
            if (entry.Kind == FileKindEnum.Directory) return information;
            await SizeAsync(information, entry.ObjectId, entry.Attributes?.SizeBytes ?? 0, token).ConfigureAwait(false);
            if (entry.Kind != FileKindEnum.File || !_Frontend.Data.CommittedSince(entry.ObjectId, mark)) return information;
            try
            {
                mark = _Frontend.Data.CommitMark();
                FileObject current = await _Frontend.FileSystem.ReadObjectAsync(_ContainerName, entry.ObjectId, token).ConfigureAwait(false);
                return await InformationOfAsync(current, mark, token).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.NotFound || ex.ErrorType == ApiErrorEnum.StaleObject)
            {
                // Removed since the page was read: the page is still a true answer.
                return information;
            }
        }

        private OpenCifsFileInformation NewInformation(long objectId, FileKindEnum kind, Models.FileAttributes? attributes)
        {
            bool directory = kind == FileKindEnum.Directory;
            OpenCifsFileInformation information = new OpenCifsFileInformation
            {
                FileId = unchecked((ulong)objectId),
                IsDirectory = directory,
                FileAttributes = SmbAttributeMapper.AttributesOf(attributes, directory),
                NumberOfLinks = (uint)Math.Max(1, attributes?.LinkCount ?? 1)
            };
            if (!directory && kind != FileKindEnum.File)
            {
                // Links, structured values, and special files read as small read-only files over SMB.
                information.FileAttributes = (information.FileAttributes & ~ProtocolFileAttributes.Normal) | ProtocolFileAttributes.ReadOnly;
            }
            SmbAttributeMapper.ApplyTimes(attributes, _ContainerCreatedUtc, information);
            return information;
        }

        // The size, allocation, and write time of a file, with what its opens on this controller have not committed.
        private async Task SizeAsync(OpenCifsFileInformation information, long objectId, long committedSize, CancellationToken token)
        {
            long size = committedSize;
            SmbOpenFile? open = _Frontend.OpenFileOf(objectId);
            DateTime? written = open?.ShownWriteTime(DateTime.UtcNow);
            if (written.HasValue)
            {
                information.LastWriteTimeUtc = written.Value;
                if (information.ChangeTimeUtc < written.Value) information.ChangeTimeUtc = written.Value;
            }
            if (open != null && open.Dirty)
            {
                try
                {
                    size = await _Frontend.Data.GetSizeAsync(objectId, token).ConfigureAwait(false);
                }
                catch (ObjectNotFoundException)
                {
                    size = committedSize;
                }
            }
            information.EndOfFile = size;
            long cluster = _Capabilities.ClusterSize;
            long allocated = Math.Max(size, open?.AllocationSize ?? 0);
            information.AllocationSize = allocated == 0 ? 0 : checked((allocated + cluster - 1) / cluster) * cluster;
        }

        private async Task WriteCoreAsync(SmbFileHandle smb, long offset, ReadOnlyMemory<byte> data, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken token)
        {
            FileWriteStabilityEnum stability = _Share.WriteThroughAlways ? FileWriteStabilityEnum.FileSync : FileWriteStabilityEnum.Unstable;
            bool movesTime = (timestampUpdates & OpenCifsFileTimestampUpdates.LastWrite) != 0;
            DateTime? time = movesTime ? null : await FrozenWriteTimeAsync(smb, token).ConfigureAwait(false);
            if (stability == FileWriteStabilityEnum.Unstable && data.Length > 0)
            {
                DateTime? noted = _Frontend.OpenFileOf(smb.ObjectId)?.NoteWrite(DateTime.UtcNow, movesTime);
                if (movesTime) time = noted;
            }
            int done = 0;
            do
            {
                int count = Math.Min(data.Length - done, FilesSettings.MaxRangeIoBytes);
                await _Frontend.Data.WriteAsync(smb.ObjectId, offset + done, data.Slice(done, count), stability, token, time).ConfigureAwait(false);
                done += count;
            }
            while (done < data.Length);
        }

        // Commit a file's buffered writes, with the write time SMB clients expect after a flush, a size or attribute change, or a
        // close.
        private async Task CommitWritesAsync(long objectId, Func<DateTime?, Task<FileCommitResult>> commit, CancellationToken token)
        {
            SmbOpenFile? open = _Frontend.OpenFileOf(objectId);
            SmbWriteCommit? pending = open?.BeginCommit(DateTime.UtcNow);
            FileCommitResult result = await commit(pending?.ModifiedUtc).ConfigureAwait(false);
            if (pending != null && pending.MustSetTime && result.BytesFlushed == 0)
            {
                // The bytes were committed in the background since the last write; the time still moves to now.
                FileAttributesUpdate update = new FileAttributesUpdate { ModifiedUtc = pending.ModifiedUtc };
                try
                {
                    await _Frontend.FileSystem.UpdateAttributesAsync(_ContainerName, objectId, update, null, token).ConfigureAwait(false);
                }
                catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.NotFound || ex.ErrorType == ApiErrorEnum.StaleObject)
                {
                    // Removed while open: it has no time left to set.
                }
            }
            if (pending != null) open!.EndCommit(pending);
        }

        // A new size is one commit with the buffered writes; it moves the write time to now unless the open froze it.
        private async Task ResizeAsync(SmbFileHandle handle, long size, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken token)
        {
            bool movesTime = (timestampUpdates & OpenCifsFileTimestampUpdates.LastWrite) != 0;
            DateTime? time = movesTime ? null : await FrozenWriteTimeAsync(handle, token).ConfigureAwait(false);
            SmbOpenFile? open = _Frontend.OpenFileOf(handle.ObjectId);
            SmbWriteCommit? pending = open?.BeginCommit(DateTime.UtcNow);
            await _Frontend.Data.SetSizeAsync(handle.ObjectId, size, token, time).ConfigureAwait(false);
            if (pending != null) open!.EndCommit(pending);
        }

        // The write time a write or size change gives the file when its open froze the time: the one it has.
        private async Task<DateTime?> FrozenWriteTimeAsync(SmbFileHandle handle, CancellationToken token)
        {
            if (!handle.FrozenWriteTimeUtc.HasValue)
            {
                FileObject current = await _Frontend.FileSystem.ReadObjectAsync(_ContainerName, handle.ObjectId, token).ConfigureAwait(false);
                handle.FrozenWriteTimeUtc = current.FileAttributes?.ModifiedUtc;
            }
            return handle.FrozenWriteTimeUtc;
        }

        private async Task<OpenCifsFileSystemCreateResult> CreateCoreAsync(OpenCifsServerCallerContext context, OpenCifsFileSystemCreateRequest request, CancellationToken token)
        {
            VersionLookup? version = request.SnapshotTimestampUtc.HasValue
                ? await VersionAtAsync(request.Path, request.SnapshotTimestampUtc.Value, token).ConfigureAwait(false)
                : await VersionOfAsync(request.Path, token).ConfigureAwait(false);
            if (version != null) return OpenVersion(version, request);
            string target = await ContainerPathAsync(request.Path, false, token).ConfigureAwait(false);
            long mark = _Frontend.Data.CommitMark();
            FileObject? existing = await TryResolveAsync(target, token).ConfigureAwait(false);
            bool isRoot = request.Path.Replace('\\', '/').Trim('/').Length == 0;
            string parent = ParentOf(target);
            if (!isRoot && existing == null && parent.Length > 0)
            {
                FileObject? folder = await TryResolveAsync(parent, token).ConfigureAwait(false);
                if (folder == null || folder.Kind != FileKindEnum.Directory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectPathNotFound);
            }

            Smb2CreateAction action;
            if (request.IsDirectory)
            {
                if (existing != null && existing.Kind != FileKindEnum.Directory)
                    return OpenCifsFileSystemCreateResult.Failure(request.Disposition == Smb2CreateDisposition.Create ? NtStatus.ObjectNameCollision : NtStatus.NotADirectory);
                switch (request.Disposition)
                {
                    case Smb2CreateDisposition.Create:
                        if (existing != null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameCollision);
                        action = Smb2CreateAction.Created;
                        break;
                    case Smb2CreateDisposition.Open:
                        if (existing == null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameNotFound);
                        action = Smb2CreateAction.Opened;
                        break;
                    case Smb2CreateDisposition.OpenIf:
                        action = existing == null ? Smb2CreateAction.Created : Smb2CreateAction.Opened;
                        break;
                    default:
                        return OpenCifsFileSystemCreateResult.Failure(NtStatus.InvalidParameter);
                }
                if (existing == null)
                {
                    RequireWritable();
                    existing = await CreateEntryAsync(context, target, FsEntryKindEnum.Directory, request.FileAttributes, token).ConfigureAwait(false);
                    if (existing == null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameCollision);
                }
                SmbFileHandle folderHandle = new SmbFileHandle(existing.ObjectId, true, target);
                return OpenCifsFileSystemCreateResult.Success(folderHandle, action, await InformationOfAsync(existing, mark, token).ConfigureAwait(false));
            }

            if (existing != null && existing.Kind == FileKindEnum.Directory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.FileIsADirectory);
            if (existing != null && existing.Kind == FileKindEnum.StructuredValue) return OpenCifsFileSystemCreateResult.Failure(NtStatus.AccessDenied);
            bool truncate;
            switch (request.Disposition)
            {
                case Smb2CreateDisposition.Supersede:
                    action = existing == null ? Smb2CreateAction.Created : Smb2CreateAction.Superseded;
                    truncate = existing != null;
                    break;
                case Smb2CreateDisposition.Open:
                    if (existing == null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameNotFound);
                    action = Smb2CreateAction.Opened;
                    truncate = false;
                    break;
                case Smb2CreateDisposition.Create:
                    if (existing != null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameCollision);
                    action = Smb2CreateAction.Created;
                    truncate = false;
                    break;
                case Smb2CreateDisposition.OpenIf:
                    action = existing == null ? Smb2CreateAction.Created : Smb2CreateAction.Opened;
                    truncate = false;
                    break;
                case Smb2CreateDisposition.Overwrite:
                    if (existing == null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameNotFound);
                    action = Smb2CreateAction.Overwritten;
                    truncate = true;
                    break;
                case Smb2CreateDisposition.OverwriteIf:
                    action = existing == null ? Smb2CreateAction.Created : Smb2CreateAction.Overwritten;
                    truncate = existing != null;
                    break;
                default:
                    return OpenCifsFileSystemCreateResult.Failure(NtStatus.InvalidParameter);
            }

            if (existing == null)
            {
                RequireWritable();
                existing = await CreateEntryAsync(context, target, FsEntryKindEnum.File, request.FileAttributes, token).ConfigureAwait(false);
                if (existing == null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameCollision);
            }
            else if (truncate)
            {
                RequireWritable();
                await _Frontend.Data.SetSizeAsync(existing.ObjectId, 0, token).ConfigureAwait(false);
                mark = _Frontend.Data.CommitMark();
                FileAttributesUpdate attributes = new FileAttributesUpdate { DosAttributes = SmbAttributeMapper.NamesOf(request.FileAttributes) };
                existing = await _Frontend.FileSystem.UpdateAttributesAsync(_ContainerName, existing.ObjectId, attributes, null, token).ConfigureAwait(false);
            }

            SmbFileHandle handle = new SmbFileHandle(existing.ObjectId, false, target);
            _Frontend.Data.Open(existing.ObjectId);
            _Frontend.OpenFile(existing.ObjectId);
            handle.DataOpened = true;
            return OpenCifsFileSystemCreateResult.Success(handle, action, await InformationOfAsync(existing, mark, token).ConfigureAwait(false));
        }

        // Create a file or folder owned by the session's account; null when another client created the name first.
        private async Task<FileObject?> CreateEntryAsync(OpenCifsServerCallerContext context, string path, FsEntryKindEnum kind, ProtocolFileAttributes attributes, CancellationToken token)
        {
            SmbAccountIdentity? owner = await _Frontend.IdentityOfAsync(context, token).ConfigureAwait(false);
            FsCreateRequest create = new FsCreateRequest
            {
                Kind = kind,
                Uid = owner?.Uid,
                Gid = owner?.Gid,
                Exclusive = true
            };
            try
            {
                await _Frontend.Namespace.CreateAsync(_ContainerName, path, create, token).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.AlreadyExists || ex.ErrorType == ApiErrorEnum.NameCaseConflict)
            {
                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Two clients created the name at once and the namespace refused the loser some other way: it lost the race.
                if (await TryResolveAsync(path, token).ConfigureAwait(false) != null) return null;
                throw;
            }
            FileObject created = await TryResolveAsync(path, token).ConfigureAwait(false)
                ?? throw new OpenCifsFileSystemException(NtStatus.ObjectNameNotFound, "The new entry was removed while it was created.");
            ProtocolFileAttributes kept = attributes & SmbAttributeMapper.KeptAttributes;
            if (kept != ProtocolFileAttributes.None && kept != ProtocolFileAttributes.Archive)
            {
                FileAttributesUpdate update = new FileAttributesUpdate { DosAttributes = SmbAttributeMapper.NamesOf(kept) };
                created = await _Frontend.FileSystem.UpdateAttributesAsync(_ContainerName, created.ObjectId, update, null, token).ConfigureAwait(false);
            }
            return created;
        }

        // OpenCIFS refuses to rename a folder while anything in it is open, and does not ask for handles that a client only keeps in its cache, as
        // Linux keeps the folders it listed: they are asked for here ([MS-FSA] 2.1.5.15.12).
        private async Task PrepareRenameAsync(string path, CancellationToken token)
        {
            FileObject? renamed = await TryResolveAsync(await ContainerPathAsync(path, false, token).ConfigureAwait(false), token).ConfigureAwait(false);
            if (renamed?.Kind == FileKindEnum.Directory) await _Frontend.RecallFolderAsync(_ContainerId, renamed.ObjectId, token).ConfigureAwait(false);
        }

        private async Task<bool> RenameCoreAsync(SmbFileHandle handle, string destinationPath, bool replace, CancellationToken token)
        {
            RequireWritable();
            if (handle.ObjectId == _RootObjectId || handle.ObjectId == _Share.FolderObjectId)
                throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "The share root cannot be renamed.");
            string source = await NameOfAsync(handle, token).ConfigureAwait(false)
                ?? throw new OpenCifsFileSystemException(NtStatus.ObjectNameNotFound, "The file was removed.");
            if (await VersionOfAsync(destinationPath, token).ConfigureAwait(false) != null)
                throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "A previous version is read-only.");
            string target = await ContainerPathAsync(destinationPath, true, token).ConfigureAwait(false);
            if (target.Length == 0) throw new OpenCifsFileSystemException(NtStatus.ObjectPathNotFound, "The rename destination is the share root.");
            if (String.Equals(source, target, StringComparison.Ordinal)) return true;

            FileObject? existing = await TryResolveAsync(target, token).ConfigureAwait(false);
            string? foldedPath = null;
            if (existing == null && _Insensitive)
            {
                string? stored = await FindIgnoringCaseAsync(ParentOf(target), LeafOf(target), token).ConfigureAwait(false);
                if (stored != null)
                {
                    foldedPath = Join(ParentOf(target), stored);
                    existing = await TryResolveAsync(foldedPath, token).ConfigureAwait(false);
                }
            }
            bool sameObject = existing != null && existing.ObjectId == handle.ObjectId;
            if (existing != null && !sameObject)
            {
                if (!replace || existing.Kind == FileKindEnum.Directory)
                    throw new OpenCifsFileSystemException(NtStatus.ObjectNameCollision, "The rename destination exists.");
                if (foldedPath != null)
                {
                    // The name exists in another case: it is replaced by removing it first.
                    await _Frontend.Namespace.RemoveAsync(_ContainerName, foldedPath, token).ConfigureAwait(false);
                    replace = false;
                }
            }
            else if (sameObject && !String.Equals(source, foldedPath ?? target, StringComparison.OrdinalIgnoreCase))
            {
                // The destination is another name (hard link) of the same file: it is replaced like any other file's name.
                if (!replace) throw new OpenCifsFileSystemException(NtStatus.ObjectNameCollision, "The rename destination exists.");
                await _Frontend.Namespace.RemoveAsync(_ContainerName, foldedPath ?? target, token).ConfigureAwait(false);
                sameObject = false;
                replace = false;
            }
            FileRenameRequest request = new FileRenameRequest { SourcePath = source, TargetPath = target, Replace = replace && !sameObject };
            try
            {
                await _Frontend.FileSystem.RenameAsync(_ContainerName, request, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (sameObject && SmbErrors.StatusOf(ex) == NtStatus.ObjectNameCollision)
            {
                // A rename that changes only the case of a name, where the namespace sees the new name as the old one:
                // through a name no client can have chosen.
                string interim = Join(ParentOf(target), "." + LeafOf(target) + "." + Guid.NewGuid().ToString("N") + _InterimSuffix);
                await _Frontend.FileSystem.RenameAsync(_ContainerName, new FileRenameRequest { SourcePath = source, TargetPath = interim }, token).ConfigureAwait(false);
                await _Frontend.FileSystem.RenameAsync(_ContainerName, new FileRenameRequest { SourcePath = interim, TargetPath = target }, token).ConfigureAwait(false);
            }
            handle.Path = target;
            return true;
        }

        // The name a handle means. An object with one name has it whatever has been renamed since; of several names (hard links) it is the
        // one the client opened, or, when a folder above it was renamed meanwhile, one with the same last part.
        private async Task<string?> NameOfAsync(SmbFileHandle handle, CancellationToken token)
        {
            string? oldest = await Names.PathOfAsync(_ContainerId, handle.ObjectId, token).ConfigureAwait(false);
            if (oldest == null || handle.IsDirectory || String.Equals(oldest, handle.Path, StringComparison.Ordinal)) return oldest;
            List<string> names = await Names.NamesOfAsync(_ContainerId, handle.ObjectId, token).ConfigureAwait(false);
            if (names.Count < 2) return oldest;
            StringComparison comparison = _Insensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (string name in names) if (String.Equals(name, handle.Path, comparison)) return name;
            foreach (string name in names) if (String.Equals(LeafOf(name), LeafOf(handle.Path), comparison)) return name;
            return oldest;
        }

        private async Task<bool> DeleteCoreAsync(SmbFileHandle handle, CancellationToken token)
        {
            RequireWritable();
            if (handle.ObjectId == _RootObjectId || handle.ObjectId == _Share.FolderObjectId)
                throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "The share root cannot be deleted.");
            string? path = await NameOfAsync(handle, token).ConfigureAwait(false);
            if (path == null)
            {
                handle.Deleted = true;
                return true;
            }
            if (handle.IsDirectory) await _Frontend.Namespace.RemoveDirectoryAsync(_ContainerName, path, token).ConfigureAwait(false);
            else await _Frontend.Namespace.RemoveAsync(_ContainerName, path, token).ConfigureAwait(false);
            handle.Deleted = true;
            return true;
        }

        private static string Join(string folder, string name)
        {
            if (folder.Length == 0) return name;
            if (name.Length == 0) return folder;
            return folder + "/" + name;
        }

        private static string ParentOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? String.Empty : path.Substring(0, slash);
        }

        private static string LeafOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        private static string Truncate(string value, int length)
        {
            return value.Length <= length ? value : value.Substring(0, length);
        }

        // FNV-1a over the UTF-16 units: a volume serial that is the same on every controller and every start.
        private static int StableHash(string value)
        {
            const uint offsetBasis = 2166136261;
            const uint prime = 16777619;
            uint hash = offsetBasis;
            foreach (char c in value)
            {
                hash ^= c;
                hash *= prime;
            }
            return unchecked((int)hash);
        }

        #endregion
    }
}
