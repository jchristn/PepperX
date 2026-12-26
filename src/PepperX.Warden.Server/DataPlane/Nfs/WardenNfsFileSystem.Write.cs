namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Writes, commits, the namespace, and attribute and owner changes.
    /// </summary>
    public sealed partial class WardenNfsFileSystem
    {
        /// <summary>
        /// Write a range (WRITE; <c>Object:Update</c>). UNSTABLE writes are buffered on the node until COMMIT or the last
        /// close; DATA_SYNC and FILE_SYNC writes are committed before the answer.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>What was written.</returns>
        public Task<NfsWriteFileResponse> WriteFileAsync(NfsWriteFileRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("WRITE", request.Caller, async principal =>
            {
                WardenNfsTarget target = await ResolveAsync(request.SourcePath, principal, request.Caller, "WRITE", request.CancellationToken).ConfigureAwait(false);
                if (target.Object.Kind != FileKindEnum.File) throw new IOException("Only files hold data.");
                RequireData(target, _PermissionWrite);
                if (request.Offset > long.MaxValue) throw new OverflowException("The offset is past the largest file.");
                bool stable = request.Stability != NfsWriteStability.Unstable;
                long started = _Objects.Begin(target.Container.Id, target.Container.BackendName);
                FileWriteResult written = await WriteToNodeAsync(target, request, stable).ConfigureAwait(false);
                if (!written.Committed) _Unstable[target.SourceId] = target.Container.BackendName;
                FileObject after = Written(target, written.SizeBytes, started);
                NfsWriteStability committed = written.Committed ? NfsWriteStability.FileSync : NfsWriteStability.Unstable;
                return new NfsWriteFileResponse(InfoOf(target.Container, after), (uint)written.BytesWritten, committed);
            });
        }

        /// <summary>
        /// Commit a file's buffered writes (COMMIT; <c>Object:Update</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Attributes after the commit.</returns>
        public Task<NfsCommitFileResponse> CommitFileAsync(NfsCommitFileRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("COMMIT", request.Caller, async principal =>
            {
                WardenNfsTarget target = await ResolveAsync(request.SourcePath, principal, request.Caller, "COMMIT", request.CancellationToken).ConfigureAwait(false);
                if (target.Object.Kind != FileKindEnum.File) return new NfsCommitFileResponse(InfoOf(target.Container, target.Object));
                await _Node.CommitAsync(target.Container.BackendName, target.Object.ObjectId, request.CancellationToken).ConfigureAwait(false);
                _Unstable.TryRemove(target.SourceId, out _);
                FileObject after = await ObjectAsync(target.Container, target.ObjectId, true, request.CancellationToken).ConfigureAwait(false) ?? target.Object;
                return new NfsCommitFileResponse(InfoOf(target.Container, after));
            });
        }

        /// <summary>
        /// Create a file or folder owned by the caller's POSIX ids (CREATE, MKDIR; <c>Object:Create</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The entry, and whether it is new.</returns>
        public Task<NfsCreatePathResponse> CreatePathAsync(NfsCreatePathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            bool folder = request.PathKind == NfsPathKind.Directory;
            string operation = folder ? "MKDIR" : "CREATE";
            return RunAsync(operation, request.Caller, async principal =>
            {
                if (request.PathKind != NfsPathKind.File && request.PathKind != NfsPathKind.Directory)
                    throw new NotSupportedException("Only files, folders, and symbolic links can be created.");
                WardenNfsTarget directory = await ResolveDirectoryAsync(request.ParentDirectorySourcePath, principal, request.Caller, operation, request.CancellationToken).ConfigureAwait(false);
                Require(directory, _PermissionWrite | _PermissionExecute);
                FileEntryCreateRequest create = NewEntry(directory, request.EntryName, folder ? FileKindEnum.Directory : FileKindEnum.File, null, request.FailIfExists);
                long started = _Objects.Begin(directory.Container.Id, directory.Container.BackendName);
                NfsNodeCreated created = await _Node.CreateAsync(directory.Container.BackendName, directory.Object.ObjectId, create, request.CancellationToken).ConfigureAwait(false);
                Forget(directory.Container.Id, directory.ObjectId);
                FileObject obj = await CreatedObjectAsync(directory, created, started, request.CancellationToken).ConfigureAwait(false);
                return new NfsCreatePathResponse(InfoOf(directory.Container, obj), created.Created);
            });
        }

        /// <summary>
        /// Create a symbolic link owned by the caller (SYMLINK; <c>Object:Create</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The link.</returns>
        public Task<NfsCreateSymbolicLinkResponse> CreateSymbolicLinkAsync(NfsCreateSymbolicLinkRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("SYMLINK", request.Caller, async principal =>
            {
                WardenNfsTarget directory = await ResolveDirectoryAsync(request.ParentDirectorySourcePath, principal, request.Caller, "SYMLINK", request.CancellationToken).ConfigureAwait(false);
                Require(directory, _PermissionWrite | _PermissionExecute);
                if (String.IsNullOrEmpty(request.TargetPath)) throw new ArgumentException("A symbolic link needs a target.");
                FileEntryCreateRequest create = NewEntry(directory, request.EntryName, FileKindEnum.Symlink, request.TargetPath, true);
                long started = _Objects.Begin(directory.Container.Id, directory.Container.BackendName);
                NfsNodeCreated created = await _Node.CreateAsync(directory.Container.BackendName, directory.Object.ObjectId, create, request.CancellationToken).ConfigureAwait(false);
                Forget(directory.Container.Id, directory.ObjectId);
                FileObject obj = await CreatedObjectAsync(directory, created, started, request.CancellationToken).ConfigureAwait(false);
                return new NfsCreateSymbolicLinkResponse(InfoOf(directory.Container, obj), created.Created);
            });
        }

        /// <summary>
        /// Give a file another name in the same container (LINK; <c>Object:Create</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The file and the new name's attributes.</returns>
        public Task<NfsCreateHardLinkResponse> CreateHardLinkAsync(NfsCreateHardLinkRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("LINK", request.Caller, async principal =>
            {
                WardenNfsTarget source = await ResolveAsync(request.SourcePath, principal, request.Caller, "LINK", request.CancellationToken).ConfigureAwait(false);
                WardenNfsTarget directory = await ResolveDirectoryAsync(request.DestinationParentDirectorySourcePath, principal, request.Caller, "LINK", request.CancellationToken).ConfigureAwait(false);
                RequireSameContainer(source, directory);
                Require(directory, _PermissionWrite | _PermissionExecute);
                if (!IsName(request.DestinationEntryName)) throw new ArgumentException("'" + request.DestinationEntryName + "' is not a name.");
                RequireNameAllowed(request.DestinationEntryName);
                FileLinkRequest link = new FileLinkRequest { ObjectId = source.Object.ObjectId, TargetParentId = directory.Object.ObjectId, TargetName = request.DestinationEntryName };
                await _Node.LinkAsync(directory.Container.BackendName, link, request.CancellationToken).ConfigureAwait(false);
                Forget(source.Container.Id, source.ObjectId);
                Forget(directory.Container.Id, directory.ObjectId);
                FileObject after = await ObjectAsync(source.Container, source.ObjectId, true, request.CancellationToken).ConfigureAwait(false) ?? source.Object;
                NfsPathInfo info = InfoOf(source.Container, after);
                return new NfsCreateHardLinkResponse(info, info);
            });
        }

        /// <summary>
        /// Remove a name (REMOVE, RMDIR; <c>Object:Delete</c>). A folder must be empty.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The removed object.</returns>
        public Task<NfsDeletePathResponse> DeletePathAsync(NfsDeletePathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            bool folder = request.PathKind == NfsPathKind.Directory;
            string operation = folder ? "RMDIR" : "REMOVE";
            return RunAsync(operation, request.Caller, async principal =>
            {
                WardenNfsTarget directory = await ResolveDirectoryAsync(request.ParentDirectorySourcePath, principal, request.Caller, operation, request.CancellationToken).ConfigureAwait(false);
                Require(directory, _PermissionWrite | _PermissionExecute);
                FileObject? child = await LookupAsync(directory, request.EntryName, request.CancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("No such entry.", request.EntryName);
                RequireSticky(directory, child);
                await _Node.RemoveAsync(directory.Container.BackendName, directory.Object.ObjectId, request.EntryName, folder ? FileKindEnum.Directory : (FileKindEnum?)null, request.CancellationToken).ConfigureAwait(false);
                long childId = SourceObjectId(child);
                Forget(directory.Container.Id, childId);
                Forget(directory.Container.Id, directory.ObjectId);
                string removed = WardenNfsSourceId.ForObject(directory.Container.Id, childId);
                _Unstable.TryRemove(removed, out _);
                return new NfsDeletePathResponse(new NfsPathInfo(removed));
            });
        }

        /// <summary>
        /// Rename or move a name within a container (RENAME; <c>Object:Update</c>, and <c>Object:Delete</c> when it replaces a
        /// name). Across containers it is refused, as across file systems.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Where the object is now.</returns>
        public Task<NfsRenamePathResponse> RenamePathAsync(NfsRenamePathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("RENAME", request.Caller, async principal =>
            {
                WardenNfsTarget from = await ResolveDirectoryAsync(request.SourceParentDirectorySourcePath, principal, request.Caller, "RENAME", request.CancellationToken).ConfigureAwait(false);
                WardenNfsTarget to = await ResolveDirectoryAsync(request.DestinationParentDirectorySourcePath, principal, request.Caller, "RENAME", request.CancellationToken).ConfigureAwait(false);
                RequireSameContainer(from, to);
                RequireNameAllowed(request.DestinationEntryName);
                Require(from, _PermissionWrite | _PermissionExecute);
                Require(to, _PermissionWrite | _PermissionExecute);
                FileObject moving = await LookupAsync(from, request.SourceEntryName, request.CancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("No such entry.", request.SourceEntryName);
                RequireSticky(from, moving);
                FileObject? replaced = await LookupAsync(to, request.DestinationEntryName, request.CancellationToken).ConfigureAwait(false);
                bool replacing = replaced != null && replaced.ObjectId != moving.ObjectId;
                if (replacing)
                {
                    RequireSticky(to, replaced!);
                    await AuthorizeAsync(principal, request.Caller, "RENAME", to.Container, OperationScopeMap.NfsRenameReplace, request.CancellationToken).ConfigureAwait(false);
                }

                FileRenameRequest rename = new FileRenameRequest
                {
                    SourceParentId = from.Object.ObjectId,
                    SourceName = request.SourceEntryName,
                    TargetParentId = to.Object.ObjectId,
                    TargetName = request.DestinationEntryName,
                    Replace = request.ReplaceExistingDestination || replacing
                };
                FileRenameResult result = await _Node.RenameAsync(from.Container.BackendName, rename, request.CancellationToken).ConfigureAwait(false);
                if (moving.Kind == FileKindEnum.Directory) _Objects.ForgetContainer(from.Container.Id);
                Forget(from.Container.Id, from.ObjectId);
                Forget(to.Container.Id, to.ObjectId);
                Forget(from.Container.Id, SourceObjectId(moving));
                if (replaced != null) Forget(to.Container.Id, SourceObjectId(replaced));
                FileObject? moved = await ObjectAsync(to.Container, result.ObjectId, true, request.CancellationToken).ConfigureAwait(false);
                NfsPathInfo info = moved != null ? InfoOf(to.Container, moved) : Missing(_AbsentId);
                return new NfsRenamePathResponse(Missing(_AbsentId), info, result.ReplacedObjectId.HasValue);
            });
        }

        /// <summary>
        /// Change size, mode, owner, group, or times (SETATTR; <c>Object:Update</c>). With <c>Files.EnforceModeBits</c> on,
        /// the POSIX rules for a caller that is not root apply: the owner changes the mode and explicit times; nobody gives a
        /// file away; the owner changes the group only to its own; a size change needs write permission unless owner.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Attributes after the change.</returns>
        public Task<NfsSetAttributesResponse> SetAttributesAsync(NfsSetAttributesRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("SETATTR", request.Caller, async principal =>
            {
                WardenNfsTarget target = await ResolveAsync(request.SourcePath, principal, request.Caller, "SETATTR", request.CancellationToken).ConfigureAwait(false);
                FileObject after = await ChangeAttributesAsync(target, request.Size, request.Mode, request.UserId, request.GroupId, request.AccessTimeUtc, request.ModificationTimeUtc, request.CancellationToken).ConfigureAwait(false);
                return new NfsSetAttributesResponse(InfoOf(target.Container, after));
            });
        }

        /// <summary>
        /// Change the NFSv4 owner or group, given as numeric ids, optionally <c>id@domain</c> (<c>Object:Update</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The owner and group now.</returns>
        public Task<NfsSetIdentityResponse> SetIdentityAsync(NfsSetIdentityRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("SETOWNER", request.Caller, async principal =>
            {
                WardenNfsTarget target = await ResolveAsync(request.SourcePath, principal, request.Caller, "SETOWNER", request.CancellationToken).ConfigureAwait(false);
                uint? uid = ParseId(request.Owner, "owner");
                uint? gid = ParseId(request.OwnerGroup, "group");
                FileObject after = await ChangeAttributesAsync(target, null, null, uid, gid, null, null, request.CancellationToken).ConfigureAwait(false);
                long ownerNow = after.FileAttributes?.Uid ?? 0;
                long groupNow = after.FileAttributes?.Gid ?? 0;
                return new NfsSetIdentityResponse(ownerNow.ToString(CultureInfo.InvariantCulture), groupNow.ToString(CultureInfo.InvariantCulture));
            });
        }

        private FileEntryCreateRequest NewEntry(WardenNfsTarget directory, string name, FileKindEnum kind, string? symlinkTarget, bool exclusive)
        {
            if (!IsName(name)) throw new ArgumentException("'" + name + "' is not a name.");
            RequireNameAllowed(name);
            return new FileEntryCreateRequest
            {
                Kind = kind,
                Name = name,
                Mode = kind == FileKindEnum.Symlink ? FormatMode(_SymlinkMode) : null,
                Uid = directory.Principal.Uid,
                Gid = directory.Principal.Gid,
                SymlinkTarget = symlinkTarget,
                Exclusive = exclusive
            };
        }

        // A write the node's full write-back buffer refuses is held here, as the node's own NFS server holds one.
        private async Task<FileWriteResult> WriteToNodeAsync(WardenNfsTarget target, NfsWriteFileRequest request, bool stable)
        {
            try
            {
                return await NfsWriteWait.RunAsync(
                    () => _Node.WriteAsync(target.Container.BackendName, target.Object.ObjectId, (long)request.Offset, request.Data, stable, request.CancellationToken),
                    request.CancellationToken).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.WriteBufferFull)
            {
                throw new NodeRefusedException(ex.StatusCode, ex.Message);
            }
        }

        private async Task<FileObject> CreatedObjectAsync(WardenNfsTarget directory, NfsNodeCreated created, long started, CancellationToken token)
        {
            FileObject obj = ObjectOf(created.Entry);
            if (obj.FileAttributes == null)
            {
                obj = await ObjectAsync(directory.Container, created.Entry.ObjectId, true, token).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("The new entry was removed at once.");
            }
            else
            {
                Remember(directory.Container, obj, started);
            }

            return obj;
        }

        // After a write: the cached object with the new size and times, or the object read again.
        private FileObject Written(WardenNfsTarget target, long sizeBytes, long started)
        {
            FileObject obj = target.Object;
            DateTime now = DateTime.UtcNow;
            PepperX.Core.Models.FileAttributes attributes = obj.FileAttributes ?? new PepperX.Core.Models.FileAttributes();
            PepperX.Core.Models.FileAttributes copy = new PepperX.Core.Models.FileAttributes
            {
                ObjectId = attributes.ObjectId,
                Kind = attributes.Kind,
                Mode = attributes.Mode,
                Uid = attributes.Uid,
                Gid = attributes.Gid,
                LinkCount = attributes.LinkCount,
                AccessedUtc = attributes.AccessedUtc,
                ModifiedUtc = now,
                ChangedUtc = now,
                BirthUtc = attributes.BirthUtc,
                ChangeCounter = attributes.ChangeCounter,
                DosAttributes = attributes.DosAttributes
            };
            FileObject after = new FileObject
            {
                ObjectId = obj.ObjectId,
                ContainerName = obj.ContainerName,
                Path = obj.Path,
                Kind = obj.Kind,
                SizeBytes = sizeBytes,
                ContentType = obj.ContentType,
                FileAttributes = copy
            };
            if (_Settings().AttributeCacheMs > 0) _Objects.PutWritten(target.Container.Id, target.ObjectId, after, started);
            return after;
        }

        private static void RequireSameContainer(WardenNfsTarget left, WardenNfsTarget right)
        {
            if (!String.Equals(left.Container.Id, right.Container.Id, StringComparison.Ordinal))
                throw new IOException("A name cannot move or link across containers.");
        }

        // A sticky folder, when mode bits are enforced: only the folder's owner or the name's owner removes or renames it.
        private void RequireSticky(WardenNfsTarget directory, FileObject child)
        {
            if (!EnforceModeBits) return;
            int mode = ModeOf(directory.Object.FileAttributes, _DefaultDirectoryMode);
            if ((mode & _StickyBit) == 0) return;
            long uid = directory.Principal.Uid;
            if (uid == (directory.Object.FileAttributes?.Uid ?? -1) || uid == (child.FileAttributes?.Uid ?? -1)) return;
            throw new UnauthorizedAccessException("The folder is sticky: only the owner of the name or of the folder may remove or rename it.");
        }

        private async Task<FileObject> ChangeAttributesAsync(WardenNfsTarget target, ulong? size, uint? mode, uint? uid, uint? gid, DateTimeOffset? atime, DateTimeOffset? mtime, CancellationToken token)
        {
            PepperX.Core.Models.FileAttributes? current = target.Object.FileAttributes;
            long currentUid = current?.Uid ?? 0;
            long currentGid = current?.Gid ?? 0;
            long? newUid = uid.HasValue && uid.Value != currentUid ? uid.Value : null;
            long? newGid = gid.HasValue && gid.Value != currentGid ? gid.Value : null;
            if (EnforceModeBits)
            {
                bool owner = target.Principal.Uid == currentUid;
                if (size.HasValue && !owner) Require(target, _PermissionWrite);
                if (mode.HasValue && !owner) throw new UnauthorizedAccessException("Only the owner changes the mode.");
                if (newUid.HasValue) throw new UnauthorizedAccessException("Only root gives a file away, and no NFS caller of Warden is root.");
                if (newGid.HasValue && !(owner && newGid.Value == target.Principal.Gid)) throw new UnauthorizedAccessException("The owner may change the group only to its own group.");
                if ((atime.HasValue || mtime.HasValue) && !owner) Require(target, _PermissionWrite);
            }

            if (size.HasValue && target.Object.Kind != FileKindEnum.File) throw new IOException("Only a file has a size to change.");
            FileAttributesUpdate update = new FileAttributesUpdate
            {
                SizeBytes = size.HasValue ? checked((long)size.Value) : null,
                Mode = mode.HasValue ? FormatMode((int)mode.Value) : null,
                Uid = newUid,
                Gid = newGid,
                AccessedUtc = atime?.UtcDateTime,
                ModifiedUtc = mtime?.UtcDateTime
            };
            bool changes = update.SizeBytes.HasValue || update.Mode != null || update.Uid.HasValue || update.Gid.HasValue || update.AccessedUtc.HasValue || update.ModifiedUtc.HasValue;
            if (!changes) return target.Object;
            if (target.ObjectId == 0) throw new UnauthorizedAccessException("A container's root folder takes its attributes from the container.");
            if (update.ModifiedUtc.HasValue && _Unstable.TryRemove(target.SourceId, out string? backend))
            {
                // Data written before the new time must not carry a later commit time over it.
                await _Node.CommitAsync(backend, target.Object.ObjectId, token).ConfigureAwait(false);
            }

            FileObject after = await _Node.UpdateAsync(target.Container.BackendName, target.Object.ObjectId, update, token).ConfigureAwait(false);
            // The answer is not kept: a read or a write that overlapped the change cannot be put in order with it.
            Forget(target.Container.Id, target.ObjectId);
            return after;
        }

        private static uint? ParseId(string? text, string what)
        {
            if (String.IsNullOrEmpty(text)) return null;
            int at = text.IndexOf('@');
            string number = at >= 0 ? text.Substring(0, at) : text;
            if (UInt32.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id <= _MaxPosixId) return id;
            throw new ArgumentException("The " + what + " '" + text + "' is not a numeric id; Warden shows NFSv4 owners as the POSIX ids of users and credentials.");
        }
    }
}
