namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using ProtocolFileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// Sessions, names, create, rename, and delete of <see cref="WardenSmbFileSystem"/>.
    /// </summary>
    internal sealed partial class WardenSmbFileSystem
    {
        private static OpenCifsFileSystemCapabilities NewCapabilities(bool insensitive)
        {
            return new OpenCifsFileSystemCapabilities
            {
                IsCaseSensitive = !insensitive,
                PreservesCase = true,
                SupportsUnicodeNames = true,
                SupportsNamedStreams = false,
                SupportsOpenByFileId = false,
                SupportsLocking = true,
                SupportsNotifications = true,
                FileSystemName = _FileSystemName,
                MaximumComponentNameLength = _MaxComponentLength
            };
        }

        // Run one call: the session, the container, the operation's authorization, then the body.
        private async Task<T> RunAsync<T>(string operation, OpenCifsServerCallerContext context, Func<WardenSmbSession, Task<T>> body, CancellationToken token)
        {
            WardenFileCall call = WardenFileCall.Start(ProtocolEnum.Smb, operation);
            try
            {
                WardenSmbSession session = await SessionOfAsync(context, token).ConfigureAwait(false);
                await RequireContainerAsync(token).ConfigureAwait(false);
                await _Connection.AuthorizeAsync(session, operation, _Container, token).ConfigureAwait(false);
                T result = await body(session).ConfigureAwait(false);
                call.End(RequestOutcomeEnum.Success);
                return result;
            }
            catch (OperationCanceledException ex)
            {
                call.End(RequestOutcomeEnum.ClientError, ex);
                throw;
            }
            catch (Exception ex)
            {
                throw Failed(operation, call, ex);
            }
        }

        private OpenCifsFileSystemException Failed(string operation, WardenFileCall call, Exception ex)
        {
            OpenCifsFileSystemException mapped = SmbErrors.ToSeam(ex);
            call.End(WardenFileCall.OutcomeOf(ex is PepperXException ? ex : mapped), ex);
            if (mapped.Status == NtStatus.InternalError) _Frontend.LogInfo("SMB " + operation + " in container " + _Container.Id + " failed: " + ex.GetType().Name + ": " + ex.Message);
            return mapped;
        }

        private Task<WardenSmbSession> SessionOfAsync(OpenCifsServerCallerContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            return _Connection.SessionAsync(context.Identity?.Principal, context.SessionId, context.Dialect, context.IsEncrypted, token);
        }

        // The container may be deleted, disabled, or renamed while the share is connected.
        private async Task RequireContainerAsync(CancellationToken token)
        {
            FrontendContainer? now = await _Frontend.ContainerAsync(_Container.TenantId, _Container.Id, token).ConfigureAwait(false);
            if (now == null || !String.Equals(now.Name, _Container.Name, StringComparison.Ordinal))
                throw new OpenCifsFileSystemException(NtStatus.NetworkNameDeleted, "The container was deleted, disabled, or renamed.");
        }

        private static WardenSmbFileHandle HandleOf(IOpenCifsFileHandle handle)
        {
            if (handle is WardenSmbFileHandle smb) return smb;
            if (handle is WardenSmbVersionHandle) throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "A previous version is read-only.");
            throw new OpenCifsFileSystemException(NtStatus.InvalidHandle, "The handle does not belong to a Warden share.");
        }

        private static void RequireFile(WardenSmbFileHandle handle)
        {
            if (handle.IsDirectory) throw new OpenCifsFileSystemException(NtStatus.FileIsADirectory, "The handle refers to a directory.");
        }

        // Buffered bytes are lost when the node that held them restarts or calls move to another node; say so rather than let the
        // client believe they were written.
        private void RequireVerifier(WardenSmbFileHandle handle, string verifier)
        {
            if (String.Equals(handle.Verifier, verifier, StringComparison.Ordinal)) return;
            handle.Dirty = false;
            _Frontend.ForgetSize(_Container.Id, handle.ObjectId);
            throw new OpenCifsFileSystemException(NtStatus.InternalError, "The node restarted or changed before it committed the file's writes; they are lost.");
        }

        private async Task CommitAsync(WardenSmbFileHandle handle, CancellationToken token)
        {
            FileCommitResponse committed = await _Frontend.Node.CommitAsync(_Container.BackendName, handle.ObjectId, token).ConfigureAwait(false);
            _Frontend.ForgetSize(_Container.Id, handle.ObjectId);
            if (handle.Dirty) RequireVerifier(handle, committed.WriteVerifier);
            handle.Dirty = false;
        }

        private async Task SetSizeAsync(long objectId, long size, CancellationToken token)
        {
            await _Frontend.Node.UpdateAsync(_Container.BackendName, objectId, new FileAttributesUpdate { SizeBytes = size }, token).ConfigureAwait(false);
            _Frontend.ForgetSize(_Container.Id, objectId);
        }

        private async Task<FileObject> ReadObjectAsync(WardenSmbFileHandle handle, CancellationToken token)
        {
            return await _Frontend.Node.ReadObjectAsync(_Container.BackendName, handle.ObjectId, token).ConfigureAwait(false)
                ?? throw new OpenCifsFileSystemException(NtStatus.FileClosed, "The file was removed.");
        }

        private async Task<FileObject?> TryResolveAsync(string path, CancellationToken token)
        {
            FileResolution? resolved = await _Frontend.Node.ResolveAsync(_Container.BackendName, path, token).ConfigureAwait(false);
            return resolved?.Object;
        }

        private long SizeOf(FileObject value)
        {
            return _Frontend.PendingSize(_Container.Id, value.ObjectId) ?? value.SizeBytes;
        }

        private OpenCifsFileInformation InformationOf(FileObject value)
        {
            return InformationOf(value.ObjectId, value.Kind, value.SizeBytes, value.FileAttributes);
        }

        private OpenCifsFileInformation InformationOf(long objectId, FileKindEnum kind, long committedSize, PepperX.Core.Models.FileAttributes? attributes)
        {
            bool directory = kind == FileKindEnum.Directory;
            OpenCifsFileInformation information = new OpenCifsFileInformation
            {
                FileId = unchecked((ulong)objectId),
                IsDirectory = directory,
                FileAttributes = SmbAttributeMapper.AttributesOf(attributes, directory),
                NumberOfLinks = (uint)Math.Max(1, attributes?.LinkCount ?? 1)
            };
            if (kind == FileKindEnum.Symlink || kind == FileKindEnum.StructuredValue)
            {
                // Links and structured values read as small read-only files over SMB.
                information.FileAttributes = (information.FileAttributes & ~ProtocolFileAttributes.Normal) | ProtocolFileAttributes.ReadOnly;
            }

            SmbAttributeMapper.ApplyTimes(attributes, _CreatedUtc, information);
            if (directory) return information;
            long size = _Frontend.PendingSize(_Container.Id, objectId) ?? committedSize;
            long cluster = _Capabilities.ClusterSize;
            information.EndOfFile = size;
            information.AllocationSize = size == 0 ? 0 : ((size + cluster - 1) / cluster) * cluster;
            return information;
        }

        // A share path ('a\b', '' for the root) as a container path, with the names of existing parts in their stored case on a
        // case-insensitive container (F14). With keepLeaf the last part keeps the case the client sent.
        private async Task<string> ContainerPathAsync(string sharePath, bool keepLeaf, CancellationToken token)
        {
            string relative = sharePath.Replace('\\', '/').Trim('/');
            if (relative.Length == 0) return relative;
            if (Encoding.UTF8.GetByteCount(relative) > _MaxKeyBytes) throw new OpenCifsFileSystemException(NtStatus.ObjectNameInvalid, "The path is too long.");
            if (!_Insensitive) return relative;
            if (!keepLeaf) return await CanonicalAsync(relative, token).ConfigureAwait(false);
            string parent = ParentOf(relative);
            return Join(parent.Length == 0 ? parent : await CanonicalAsync(parent, token).ConfigureAwait(false), LeafOf(relative));
        }

        private async Task<string> CanonicalAsync(string path, CancellationToken token)
        {
            if (await TryResolveAsync(path, token).ConfigureAwait(false) != null) return path;
            string[] parts = path.Split('/');
            string current = String.Empty;
            for (int i = 0; i < parts.Length; i++)
            {
                string? stored = await FindIgnoringCaseAsync(current, parts[i], token).ConfigureAwait(false);
                if (stored == null)
                {
                    // The rest does not exist: it keeps the client's spelling, for a create.
                    for (int j = i; j < parts.Length; j++) current = Join(current, parts[j]);
                    return current;
                }

                current = Join(current, stored);
            }

            return current;
        }

        // The stored spelling of a name in a folder, compared ignoring case, or null.
        private async Task<string?> FindIgnoringCaseAsync(string folder, string name, CancellationToken token)
        {
            FileObject? parent = await TryResolveAsync(folder, token).ConfigureAwait(false);
            if (parent == null || parent.Kind != FileKindEnum.Directory) return null;
            string? cursor = null;
            while (true)
            {
                EnumerationResult<FileEntry> page = await _Frontend.Node.ListAsync(_Container.BackendName, parent.ObjectId, cursor, _MaxDirectoryPage, token).ConfigureAwait(false);
                foreach (FileEntry entry in page.Objects)
                {
                    if (String.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) return entry.Name;
                }

                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return null;
                cursor = page.ContinuationToken;
            }
        }

        private async Task<OpenCifsFileSystemCreateResult> CreateCoreAsync(WardenSmbSession session, OpenCifsFileSystemCreateRequest request, CancellationToken token)
        {
            VersionLookup? version = await VersionOfAsync(session, request.Path, token).ConfigureAwait(false);
            if (version != null) return OpenVersion(version, request);
            string target = await ContainerPathAsync(request.Path, false, token).ConfigureAwait(false);
            FileObject? existing = await TryResolveAsync(target, token).ConfigureAwait(false);
            if (existing == null)
            {
                FileObject? folder = await TryResolveAsync(ParentOf(target), token).ConfigureAwait(false);
                if (folder == null || folder.Kind != FileKindEnum.Directory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectPathNotFound);
            }

            if (existing != null && request.IsDirectory != (existing.Kind == FileKindEnum.Directory))
            {
                if (!request.IsDirectory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.FileIsADirectory);
                return OpenCifsFileSystemCreateResult.Failure(request.Disposition == Smb2CreateDisposition.Create ? NtStatus.ObjectNameCollision : NtStatus.NotADirectory);
            }

            if (existing != null && existing.Kind == FileKindEnum.StructuredValue) return OpenCifsFileSystemCreateResult.Failure(NtStatus.AccessDenied);
            bool truncate = false;
            Smb2CreateAction action = Smb2CreateAction.Opened;
            switch (request.Disposition)
            {
                case Smb2CreateDisposition.Open:
                    if (existing == null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameNotFound);
                    break;
                case Smb2CreateDisposition.Create:
                    if (existing != null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameCollision);
                    break;
                case Smb2CreateDisposition.OpenIf:
                    break;
                case Smb2CreateDisposition.Overwrite:
                case Smb2CreateDisposition.OverwriteIf:
                case Smb2CreateDisposition.Supersede:
                    if (request.IsDirectory) return OpenCifsFileSystemCreateResult.Failure(NtStatus.InvalidParameter);
                    if (existing == null && request.Disposition == Smb2CreateDisposition.Overwrite) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameNotFound);
                    truncate = existing != null;
                    action = request.Disposition == Smb2CreateDisposition.Supersede ? Smb2CreateAction.Superseded : Smb2CreateAction.Overwritten;
                    break;
                default:
                    return OpenCifsFileSystemCreateResult.Failure(NtStatus.InvalidParameter);
            }

            // What the open asks for, before anything is made. Asking to write needs the right to write, also for a new file, so
            // that a refusal leaves no empty file behind. DELETE access is asked for by a rename as well, so either right will do;
            // the delete or rename itself is authorized when it comes. MAXIMUM_ALLOWED asks for nothing in particular.
            if (existing == null) await _Connection.AuthorizeAsync(session, "CREATE:New", _Container, token).ConfigureAwait(false);
            if (truncate || (!request.IsDirectory && (request.DesiredAccess & WardenSmbAccess.Write) != 0) || (existing != null && (request.DesiredAccess & WardenSmbAccess.Write) != 0))
                await _Connection.AuthorizeAsync(session, "CREATE:Write", _Container, token).ConfigureAwait(false);
            bool deleteOnClose = (request.CreateOptions & Smb2CreateOptions.DeleteOnClose) != 0;
            if (deleteOnClose || ((request.DesiredAccess & WardenSmbAccess.Delete) != 0 && !await _Connection.MayAsync(session, "SET_INFO:Rename", _Container, token).ConfigureAwait(false)))
                await _Connection.AuthorizeAsync(session, "SET_INFO:Delete", _Container, token).ConfigureAwait(false);

            if (existing == null)
            {
                existing = await CreateEntryAsync(session, target, request.IsDirectory, request.FileAttributes, token).ConfigureAwait(false);
                if (existing == null) return OpenCifsFileSystemCreateResult.Failure(NtStatus.ObjectNameCollision);
                action = Smb2CreateAction.Created;
            }
            else if (truncate)
            {
                FileAttributesUpdate update = new FileAttributesUpdate { SizeBytes = 0, DosAttributes = SmbAttributeMapper.NamesOf(request.FileAttributes) };
                existing = await _Frontend.Node.UpdateAsync(_Container.BackendName, existing.ObjectId, update, token).ConfigureAwait(false);
                _Frontend.ForgetSize(_Container.Id, existing.ObjectId);
            }

            return OpenCifsFileSystemCreateResult.Success(new WardenSmbFileHandle(existing.ObjectId, request.IsDirectory), action, InformationOf(existing));
        }

        // Create a file or folder owned by the caller's POSIX ids (FP9.3); null when another client created the name first.
        private async Task<FileObject?> CreateEntryAsync(WardenSmbSession session, string path, bool directory, ProtocolFileAttributes attributes, CancellationToken token)
        {
            PosixIdentity owner = await _Frontend.OwnerAsync(session, token).ConfigureAwait(false);
            FileEntryCreateRequest create = new FileEntryCreateRequest
            {
                Path = path,
                Kind = directory ? FileKindEnum.Directory : FileKindEnum.File,
                Uid = owner.Uid,
                Gid = owner.Gid,
                Exclusive = true
            };
            NfsNodeCreated created;
            try
            {
                created = await _Frontend.Node.CreateAsync(_Container.BackendName, 0, create, token).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.AlreadyExists || ex.ErrorType == ApiErrorEnum.NameCaseConflict)
            {
                return null;
            }

            ProtocolFileAttributes kept = attributes & SmbAttributeMapper.KeptAttributes;
            if (kept != ProtocolFileAttributes.None && kept != ProtocolFileAttributes.Archive)
            {
                FileAttributesUpdate update = new FileAttributesUpdate { DosAttributes = SmbAttributeMapper.NamesOf(kept) };
                return await _Frontend.Node.UpdateAsync(_Container.BackendName, created.Entry.ObjectId, update, token).ConfigureAwait(false);
            }

            return await _Frontend.Node.ReadObjectAsync(_Container.BackendName, created.Entry.ObjectId, token).ConfigureAwait(false)
                ?? throw new OpenCifsFileSystemException(NtStatus.ObjectNameNotFound, "The new entry was removed while it was created.");
        }

        private async Task<bool> RenameCoreAsync(WardenSmbSession session, WardenSmbFileHandle handle, string destinationPath, bool replace, CancellationToken token)
        {
            string source = (await ReadObjectAsync(handle, token).ConfigureAwait(false)).Path;
            if (source.Length == 0) throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "The share root cannot be renamed.");
            if (await VersionOfAsync(session, destinationPath, token).ConfigureAwait(false) != null) throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "A previous version is read-only.");
            string target = await ContainerPathAsync(destinationPath, true, token).ConfigureAwait(false);
            if (target.Length == 0) throw new OpenCifsFileSystemException(NtStatus.ObjectPathNotFound, "The rename destination is the share root.");
            if (String.Equals(source, target, StringComparison.Ordinal)) return true;

            string existingPath = target;
            FileObject? existing = await TryResolveAsync(target, token).ConfigureAwait(false);
            if (existing == null && _Insensitive)
            {
                string? stored = await FindIgnoringCaseAsync(ParentOf(target), LeafOf(target), token).ConfigureAwait(false);
                if (stored != null)
                {
                    existingPath = Join(ParentOf(target), stored);
                    existing = await TryResolveAsync(existingPath, token).ConfigureAwait(false);
                }
            }

            bool sameObject = existing != null && existing.ObjectId == handle.ObjectId;
            if (existing != null && !sameObject)
            {
                if (!replace || existing.Kind == FileKindEnum.Directory) throw new OpenCifsFileSystemException(NtStatus.ObjectNameCollision, "The rename destination exists.");
                await _Connection.AuthorizeAsync(session, "SET_INFO:Replace", _Container, token).ConfigureAwait(false);
                if (!String.Equals(existingPath, target, StringComparison.Ordinal))
                {
                    // The name exists in another case: it is replaced by removing it first.
                    await RemoveAsync(existingPath, FileKindEnum.File, token).ConfigureAwait(false);
                    replace = false;
                }
            }

            // Without a file to replace the node is asked not to replace one: a name made meanwhile was not authorized to go.
            FileRenameRequest request = new FileRenameRequest { SourcePath = source, TargetPath = target, Replace = replace && existing != null && !sameObject };
            try
            {
                await _Frontend.Node.RenameAsync(_Container.BackendName, request, token).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (sameObject && SmbErrors.StatusOf(ex) == NtStatus.ObjectNameCollision)
            {
                // A rename that changes only the case of a name, where the namespace sees the new name as the old one: through a
                // name no client can have chosen.
                string interim = Join(ParentOf(target), "." + LeafOf(target) + "." + Guid.NewGuid().ToString("N") + _InterimSuffix);
                await _Frontend.Node.RenameAsync(_Container.BackendName, new FileRenameRequest { SourcePath = source, TargetPath = interim }, token).ConfigureAwait(false);
                await _Frontend.Node.RenameAsync(_Container.BackendName, new FileRenameRequest { SourcePath = interim, TargetPath = target }, token).ConfigureAwait(false);
            }

            return true;
        }

        private async Task DeleteCoreAsync(WardenSmbFileHandle handle, CancellationToken token)
        {
            FileObject? current = await _Frontend.Node.ReadObjectAsync(_Container.BackendName, handle.ObjectId, token).ConfigureAwait(false);
            handle.Dirty = false;
            _Frontend.ForgetSize(_Container.Id, handle.ObjectId);
            if (current == null) return;
            if (current.Path.Length == 0) throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "The share root cannot be deleted.");
            await RemoveAsync(current.Path, handle.IsDirectory ? FileKindEnum.Directory : null, token).ConfigureAwait(false);
        }

        private async Task RemoveAsync(string path, FileKindEnum? kind, CancellationToken token)
        {
            FileObject? parent = await TryResolveAsync(ParentOf(path), token).ConfigureAwait(false);
            if (parent == null) return;
            await _Frontend.Node.RemoveAsync(_Container.BackendName, parent.ObjectId, LeafOf(path), kind, token).ConfigureAwait(false);
        }

        private static string Join(string folder, string name)
        {
            return folder.Length == 0 ? name : folder + "/" + name;
        }

        private static string ParentOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? String.Empty : path.Substring(0, slash);
        }

        private static string LeafOf(string path)
        {
            return path.Substring(path.LastIndexOf('/') + 1);
        }

        // FNV-1a over the UTF-16 units: a volume serial that is the same on every replica and every start.
        private static uint StableHash(string value)
        {
            const uint offsetBasis = 2166136261;
            const uint prime = 16777619;
            uint hash = offsetBasis;
            foreach (char c in value) hash = unchecked((hash ^ c) * prime);
            return hash;
        }
    }
}
