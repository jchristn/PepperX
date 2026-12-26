namespace PepperX.Core.Nfs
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

    /// <summary>
    /// Writes, commits, the namespace, and attribute changes, with mode-bit checks (F10).
    /// </summary>
    public sealed partial class PepperXNfsFileSystem
    {
        #region Private-Members

        private const int _SymlinkMode = 511;
        private const int _GroupExecute = 8;
        private static readonly TimeSpan _ServerTimeTolerance = TimeSpan.FromSeconds(2);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write a range. UNSTABLE writes go to this controller's write-back buffer and are durable at COMMIT, close, or the
        /// buffer's age limit; DATA_SYNC and FILE_SYNC writes are committed before the answer (F22). Needs write permission,
        /// which the owner always has.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>What was written.</returns>
        public Task<NfsWriteFileResponse> WriteFileAsync(NfsWriteFileRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("WRITE", request.Caller, async scope =>
            {
                NfsTarget target = await ResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = target.Served.Container.Name;
                if (target.Record.Entry.Kind != FsEntryKindEnum.File) throw new IOException("Only files hold data.");
                RequireWritable(target);
                RequireData(target, NfsPermissions.Write);
                if (request.Offset > long.MaxValue) throw new OverflowException("The offset is past the largest file.");
                FileWriteStabilityEnum stability = request.Stability == NfsWriteStability.Unstable ? FileWriteStabilityEnum.Unstable : FileWriteStabilityEnum.FileSync;
                FileWriteResult written = await NfsWriteWait.RunAsync(
                    () => _Data.WriteAsync(target.ObjectId, (long)request.Offset, request.Data, stability, request.CancellationToken), request.CancellationToken).ConfigureAwait(false);
                scope.BytesIn = written.BytesWritten;
                NoteWrite(target.ObjectId);
                NfsWriteStability committed = written.Committed ? NfsWriteStability.FileSync : NfsWriteStability.Unstable;
                NfsPathInfo info = await InfoOfAsync(target, request.CancellationToken).ConfigureAwait(false);
                return new NfsWriteFileResponse(info, (uint)written.BytesWritten, committed);
            });
        }

        /// <summary>
        /// Commit a file's buffered writes (F22).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Attributes after the commit.</returns>
        public Task<NfsCommitFileResponse> CommitFileAsync(NfsCommitFileRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("COMMIT", request.Caller, async scope =>
            {
                NfsTarget target = await ResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = target.Served.Container.Name;
                if (target.Record.Entry.Kind == FsEntryKindEnum.File)
                {
                    await _Data.CommitAsync(target.ObjectId, request.CancellationToken).ConfigureAwait(false);
                    await SettleTimesAsync(target.ObjectId, request.CancellationToken).ConfigureAwait(false);
                    target = await ResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                }
                return new NfsCommitFileResponse(await InfoOfAsync(target, request.CancellationToken).ConfigureAwait(false));
            });
        }

        /// <summary>
        /// Create a file or folder, owned by the caller (in the folder's group when the folder is set-group-ID). Needs write
        /// and search permission on the folder.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The entry, and whether it is new.</returns>
        public Task<NfsCreatePathResponse> CreatePathAsync(NfsCreatePathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            string operation = request.PathKind == NfsPathKind.Directory ? "MKDIR" : "CREATE";
            return RunAsync(operation, request.Caller, async scope =>
            {
                if (request.PathKind != NfsPathKind.File && request.PathKind != NfsPathKind.Directory)
                    throw new NotSupportedException("Only files, folders, and symbolic links can be created.");
                NfsTarget directory = await ResolveDirectoryAsync(request.ParentDirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = directory.Served.Container.Name;
                bool folder = request.PathKind == NfsPathKind.Directory;
                FileEntryCreateRequest create = NewEntry(directory, request.EntryName, folder ? FileKindEnum.Directory : FileKindEnum.File, null, request.FailIfExists);
                FileEntryCreateResult created;
                try
                {
                    created = await _Files.CreateEntryAsync(directory.Served.Container.Name, directory.ObjectId, create, request.CancellationToken).ConfigureAwait(false);
                }
                catch (PepperXException ex) when (request.FailIfExists && IsNameTaken(ex, request.Caller))
                {
                    NfsPathInfo? existing = await ExistingAsync(directory, request.EntryName, request.CancellationToken).ConfigureAwait(false);
                    if (existing == null) throw;
                    return new NfsCreatePathResponse(existing, false);
                }
                NfsPathInfo info = await InfoOfObjectAsync(directory.Served, created.Entry.ObjectId, request.CancellationToken).ConfigureAwait(false);
                return new NfsCreatePathResponse(info, created.Created);
            });
        }

        /// <summary>
        /// Create a symbolic link, owned by the caller. Needs write and search permission on the folder.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The link.</returns>
        public Task<NfsCreateSymbolicLinkResponse> CreateSymbolicLinkAsync(NfsCreateSymbolicLinkRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("SYMLINK", request.Caller, async scope =>
            {
                NfsTarget directory = await ResolveDirectoryAsync(request.ParentDirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = directory.Served.Container.Name;
                if (String.IsNullOrEmpty(request.TargetPath)) throw new ArgumentException("A symbolic link needs a target.");
                FileEntryCreateRequest create = NewEntry(directory, request.EntryName, FileKindEnum.Symlink, request.TargetPath, true);
                FileEntryCreateResult created;
                try
                {
                    created = await _Files.CreateEntryAsync(directory.Served.Container.Name, directory.ObjectId, create, request.CancellationToken).ConfigureAwait(false);
                }
                catch (PepperXException ex) when (IsNameTaken(ex, request.Caller))
                {
                    NfsPathInfo? existing = await ExistingAsync(directory, request.EntryName, request.CancellationToken).ConfigureAwait(false);
                    if (existing == null) throw;
                    return new NfsCreateSymbolicLinkResponse(existing, false);
                }
                NfsPathInfo info = await InfoOfObjectAsync(directory.Served, created.Entry.ObjectId, request.CancellationToken).ConfigureAwait(false);
                return new NfsCreateSymbolicLinkResponse(info, created.Created);
            });
        }

        /// <summary>
        /// Give a file another name in the same export (Durable mode). Needs write and search permission on the folder.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The file and the new name's attributes.</returns>
        public Task<NfsCreateHardLinkResponse> CreateHardLinkAsync(NfsCreateHardLinkRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("LINK", request.Caller, async scope =>
            {
                NfsTarget source = await ResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                NfsTarget directory = await ResolveDirectoryAsync(request.DestinationParentDirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = directory.Served.Container.Name;
                RequireSameContainer(source, directory);
                RequireWritable(directory);
                Require(directory, NfsPermissions.Write | NfsPermissions.Execute);
                RequireNameAllowed(request.DestinationEntryName);
                if (source.Record.Entry.Kind == FsEntryKindEnum.Symlink) throw new NotSupportedException("A symbolic link has one name.");
                FileLinkRequest link = new FileLinkRequest { ObjectId = source.ObjectId, TargetParentId = directory.ObjectId, TargetName = request.DestinationEntryName };
                await _Files.LinkAsync(directory.Served.Container.Name, link, request.CancellationToken).ConfigureAwait(false);
                NfsPathInfo info = await InfoOfObjectAsync(source.Served, source.ObjectId, request.CancellationToken).ConfigureAwait(false);
                return new NfsCreateHardLinkResponse(info, info);
            });
        }

        /// <summary>
        /// Remove a name (a folder must be empty). Needs write and search permission on the folder; in a sticky folder only
        /// the owner of the name's object or of the folder, or root, may remove it.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The removed object.</returns>
        public Task<NfsDeletePathResponse> DeletePathAsync(NfsDeletePathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            string operation = request.PathKind == NfsPathKind.Directory ? "RMDIR" : "REMOVE";
            return RunAsync(operation, request.Caller, async scope =>
            {
                NfsTarget directory = await ResolveDirectoryAsync(request.ParentDirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = directory.Served.Container.Name;
                RequireWritable(directory);
                Require(directory, NfsPermissions.Write | NfsPermissions.Execute);
                NfsObjectRecord child = await _Files.NfsLookupAsync(directory.Served.Container, directory.Record.Entry, request.EntryName, request.CancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("No such entry.", request.EntryName);
                RequireSticky(directory, child);
                await UnlinkAsync(child, async () =>
                {
                    await _Files.RemoveEntryAsync(directory.Served.Container.Name, directory.ObjectId, request.EntryName, null, request.CancellationToken).ConfigureAwait(false);
                    return true;
                }, request.CancellationToken).ConfigureAwait(false);
                string removed = NfsSourceId.ForObject(directory.Served.Export.Id, child.Entry.ObjectId > 0 ? child.Entry.ObjectId : 0);
                Forget(removed);
                _RecentWrites.TryRemove(child.Entry.ObjectId, out _);
                return new NfsDeletePathResponse(new NfsPathInfo(child.Entry.ObjectId > 0 ? removed : _AbsentId));
            });
        }

        /// <summary>
        /// Rename or move a name within a container. Needs write and search permission on both folders, sticky-folder
        /// ownership for the name and for a name it replaces, and write permission on a folder that moves to another parent.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Where the object is now.</returns>
        public Task<NfsRenamePathResponse> RenamePathAsync(NfsRenamePathRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("RENAME", request.Caller, async scope =>
            {
                NfsTarget from = await ResolveDirectoryAsync(request.SourceParentDirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                NfsTarget to = await ResolveDirectoryAsync(request.DestinationParentDirectorySourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = from.Served.Container.Name;
                RequireSameContainer(from, to);
                RequireWritable(from);
                RequireWritable(to);
                Require(from, NfsPermissions.Write | NfsPermissions.Execute);
                Require(to, NfsPermissions.Write | NfsPermissions.Execute);
                RequireNameAllowed(request.DestinationEntryName);
                NfsObjectRecord moving = await _Files.NfsLookupAsync(from.Served.Container, from.Record.Entry, request.SourceEntryName, request.CancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("No such entry.", request.SourceEntryName);
                RequireSticky(from, moving);
                NfsObjectRecord? replaced = await _Files.NfsLookupAsync(to.Served.Container, to.Record.Entry, request.DestinationEntryName, request.CancellationToken).ConfigureAwait(false);
                if (replaced != null && replaced.Entry.ObjectId != moving.Entry.ObjectId) RequireSticky(to, replaced);
                if (moving.Entry.Kind == FsEntryKindEnum.Directory && from.ObjectId != to.ObjectId)
                    Require(new NfsTarget(from.Served, moving, from.Who), NfsPermissions.Write);
                FileRenameRequest rename = new FileRenameRequest
                {
                    SourceParentId = from.ObjectId,
                    SourceName = request.SourceEntryName,
                    TargetParentId = to.ObjectId,
                    TargetName = request.DestinationEntryName,
                    Replace = request.ReplaceExistingDestination
                };
                NfsObjectRecord? unlinked = replaced != null && replaced.Entry.ObjectId != moving.Entry.ObjectId ? replaced : null;
                FileRenameResult result = await UnlinkAsync(unlinked, () => _Files.RenameAsync(from.Served.Container.Name, rename, request.CancellationToken), request.CancellationToken).ConfigureAwait(false);
                if (replaced != null) Forget(NfsSourceId.ForObject(to.Served.Export.Id, replaced.Entry.ObjectId));
                NfsPathInfo moved = await InfoOfObjectAsync(to.Served, result.ObjectId, request.CancellationToken).ConfigureAwait(false);
                return new NfsRenamePathResponse(Missing(_AbsentId), moved, result.ReplacedObjectId.HasValue);
            });
        }

        /// <summary>
        /// Change size, mode, owner, group, or times (SETATTR), with the POSIX rules: the owner or root changes the mode and
        /// explicit times; only root gives a file away; the owner changes the group to one of its own groups; setting times
        /// to now needs write permission; a size change needs write permission, which the owner always has. Changing the
        /// owner or group of a file clears its set-user-ID bit (and set-group-ID when group execute is set).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Attributes after the change.</returns>
        public Task<NfsSetAttributesResponse> SetAttributesAsync(NfsSetAttributesRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("SETATTR", request.Caller, async scope =>
            {
                NfsTarget target = await ResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = target.Served.Container.Name;
                NfsPathInfo info = await ChangeAttributesAsync(target, request.Size, request.Mode, request.UserId, request.GroupId, request.AccessTimeUtc, request.ModificationTimeUtc, request.CancellationToken).ConfigureAwait(false);
                return new NfsSetAttributesResponse(info);
            });
        }

        /// <summary>
        /// Change the NFSv4 owner or group, given as numeric ids (optionally <c>id@domain</c>).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The owner and group now.</returns>
        public Task<NfsSetIdentityResponse> SetIdentityAsync(NfsSetIdentityRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("SETATTR", request.Caller, async scope =>
            {
                NfsTarget target = await ResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false);
                scope.Container = target.Served.Container.Name;
                uint? uid = ParseId(request.Owner, "owner");
                uint? gid = ParseId(request.OwnerGroup, "group");
                await ChangeAttributesAsync(target, null, null, uid, gid, null, null, request.CancellationToken).ConfigureAwait(false);
                NfsTarget after = await ResolveAsync(request.SourcePath, null, request.CancellationToken).ConfigureAwait(false);
                PosixAttributes posix = PosixOf(after.Served, after.Record);
                return new NfsSetIdentityResponse(posix.Uid.ToString(CultureInfo.InvariantCulture), posix.Gid.ToString(CultureInfo.InvariantCulture));
            });
        }

        #endregion

        #region Private-Methods

        private FileEntryCreateRequest NewEntry(NfsTarget directory, string name, FileKindEnum kind, string? symlinkTarget, bool exclusive)
        {
            RequireWritable(directory);
            Require(directory, NfsPermissions.Write | NfsPermissions.Execute);
            RequireNameAllowed(name);
            PosixAttributes parent = PosixOf(directory.Served, directory.Record);
            bool inheritGroup = (parent.Mode & NfsPermissions.SetGid) != 0;
            Container container = directory.Served.Container;
            int mode;
            switch (kind)
            {
                case FileKindEnum.Directory:
                    mode = container.DefaultDirectoryMode ?? _Settings.Files.DefaultDirectoryMode;
                    if (inheritGroup) mode |= NfsPermissions.SetGid;
                    break;
                case FileKindEnum.Symlink:
                    mode = _SymlinkMode;
                    break;
                default:
                    mode = container.DefaultFileMode ?? _Settings.Files.DefaultFileMode;
                    break;
            }
            return new FileEntryCreateRequest
            {
                Kind = kind,
                Name = name,
                Mode = PepperX.Core.Models.FileAttributes.FormatMode(mode & NfsPermissions.ModeMask),
                Uid = directory.Who.Uid,
                Gid = inheritGroup ? parent.Gid : directory.Who.Gid,
                SymlinkTarget = symlinkTarget,
                Exclusive = exclusive
            };
        }

        // OpenNFS tells a v4 client that a name is taken (NFS4ERR_EXIST) when the answer says that nothing was created, and makes
        // NFS4ERR_IO of an exception. For v3 it is the other way around: NFS3ERR_EXIST comes from the exception, and an answer means success.
        private static bool IsNameTaken(PepperXException ex, NfsCallerContext? caller)
        {
            return caller?.ProtocolVersion == 4 && (ex.ErrorType == ApiErrorEnum.AlreadyExists || ex.ErrorType == ApiErrorEnum.NameCaseConflict);
        }

        private async Task<NfsPathInfo?> ExistingAsync(NfsTarget directory, string name, CancellationToken token)
        {
            NfsObjectRecord? child = await _Files.NfsLookupAsync(directory.Served.Container, directory.Record.Entry, name, token).ConfigureAwait(false);
            return child == null ? null : await InfoOfAsync(directory.Served, child, token).ConfigureAwait(false);
        }

        private async Task<NfsPathInfo> InfoOfObjectAsync(NfsServedExport served, long objectId, CancellationToken token)
        {
            NfsObjectRecord record = await _Files.NfsLocateAsync(served.Container, objectId, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The object was removed while it was changed.");
            return await InfoOfAsync(served, record, token).ConfigureAwait(false);
        }

        private static void RequireSameContainer(NfsTarget left, NfsTarget right)
        {
            if (!String.Equals(left.Served.Container.Id, right.Served.Container.Id, StringComparison.Ordinal))
                throw new IOException("A name cannot move or link across containers.");
        }

        // A sticky folder: only root, the folder's owner, or the owner of the name's object removes or renames the name.
        private void RequireSticky(NfsTarget directory, NfsObjectRecord child)
        {
            if (!EnforceModeBits || directory.Who.IsRoot) return;
            PosixAttributes folder = PosixOf(directory.Served, directory.Record);
            if ((folder.Mode & NfsPermissions.Sticky) == 0) return;
            PosixAttributes owner = PosixOf(directory.Served, child);
            if (directory.Who.Uid == folder.Uid || directory.Who.Uid == owner.Uid) return;
            throw new UnauthorizedAccessException("The folder is sticky: only the owner of '" + child.Entry.Name + "', the folder's owner, or root may remove or rename it.");
        }

        private async Task<NfsPathInfo> ChangeAttributesAsync(NfsTarget target, ulong? size, uint? mode, uint? uid, uint? gid, DateTimeOffset? atime, DateTimeOffset? mtime, CancellationToken token)
        {
            RequireWritable(target);
            PosixAttributes current = PosixOf(target.Served, target.Record);
            NfsCallerIdentity who = target.Who;
            bool owner = who.IsRoot || who.Uid == current.Uid;
            long? newUid = uid.HasValue && uid.Value != current.Uid ? uid.Value : null;
            long? newGid = gid.HasValue && gid.Value != current.Gid ? gid.Value : null;
            bool regular = target.Record.Entry.Kind == FsEntryKindEnum.File;
            if (EnforceModeBits)
            {
                if (size.HasValue && !owner && !NfsPermissions.Allows(who, current.Uid, current.Gid, current.Mode, NfsPermissions.Write, false))
                    throw new UnauthorizedAccessException("Changing the size needs write permission.");
                if (mode.HasValue && !owner) throw new UnauthorizedAccessException("Only the owner or root changes the mode.");
                if (newUid.HasValue && !who.IsRoot) throw new UnauthorizedAccessException("Only root changes the owner.");
                if (newGid.HasValue && !who.IsRoot && !(who.Uid == current.Uid && who.InGroup(newGid.Value)))
                    throw new UnauthorizedAccessException("The owner may change the group only to one of its own groups.");
                if ((atime.HasValue || mtime.HasValue) && !owner)
                {
                    bool now = IsServerTime(atime) && IsServerTime(mtime);
                    if (!now || !NfsPermissions.Allows(who, current.Uid, current.Gid, current.Mode, NfsPermissions.Write, false))
                        throw new UnauthorizedAccessException("Only the owner or root sets times; setting them to now needs write permission.");
                }
            }

            int? finalMode = null;
            if (mode.HasValue)
            {
                int requested = (int)(mode.Value & NfsPermissions.ModeMask);
                long groupAfter = newGid ?? current.Gid;
                if (EnforceModeBits && !who.IsRoot && !who.InGroup(groupAfter)) requested &= ~NfsPermissions.SetGid;
                finalMode = requested;
            }
            else if (regular && (newUid.HasValue || newGid.HasValue) && (current.Mode & (NfsPermissions.SetUid | NfsPermissions.SetGid)) != 0)
            {
                int cleared = current.Mode & ~NfsPermissions.SetUid;
                if ((cleared & _GroupExecute) != 0) cleared &= ~NfsPermissions.SetGid;
                finalMode = cleared;
            }

            if (mtime.HasValue && regular && _RecentWrites.ContainsKey(target.ObjectId))
            {
                // Data written before the new time must not carry a later commit time over it.
                await _Data.CommitAsync(target.ObjectId, token).ConfigureAwait(false);
                _RecentWrites.TryRemove(target.ObjectId, out _);
            }

            FileAttributesUpdate update = new FileAttributesUpdate
            {
                SizeBytes = size.HasValue ? checked((long)size.Value) : null,
                Mode = finalMode.HasValue ? PepperX.Core.Models.FileAttributes.FormatMode(finalMode.Value) : null,
                Uid = newUid,
                Gid = newGid,
                AccessedUtc = atime?.UtcDateTime,
                ModifiedUtc = mtime?.UtcDateTime
            };
            bool attributes = update.Mode != null || update.Uid.HasValue || update.Gid.HasValue || update.AccessedUtc.HasValue || update.ModifiedUtc.HasValue;
            if (update.SizeBytes.HasValue || attributes)
            {
                await _Files.UpdateAttributesAsync(target.Served.Container.Name, target.ObjectId, update, null, token).ConfigureAwait(false);
                if (update.SizeBytes.HasValue) NoteWrite(target.ObjectId);
            }
            Forget(target.SourceId);
            return await InfoOfObjectAsync(target.Served, target.ObjectId, token).ConfigureAwait(false);
        }

        private static bool IsServerTime(DateTimeOffset? time)
        {
            if (!time.HasValue) return true;
            return (time.Value - DateTimeOffset.UtcNow).Duration() <= _ServerTimeTolerance;
        }

        private static uint? ParseId(string? text, string what)
        {
            if (String.IsNullOrEmpty(text)) return null;
            int at = text.IndexOf('@');
            string number = at >= 0 ? text.Substring(0, at) : text;
            if (UInt32.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id <= Settings.FilesSettings.MaxPosixId) return id;
            throw new ArgumentException("The " + what + " '" + text + "' is not a numeric id; PepperX nodes map NFSv4 owners as numbers (AUTH_SYS).");
        }

        // After a commit, the stored times include the writes, so the local record of them can go.
        private Task SettleTimesAsync(long objectId, CancellationToken token)
        {
            _RecentWrites.TryRemove(objectId, out _);
            return Task.CompletedTask;
        }

        #endregion
    }
}
