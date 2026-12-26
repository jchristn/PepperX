namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Server.DataPlane.Nfs;

    /// <summary>
    /// One container as an SMB share on one connection (FP10.1, FP10.3, FP10.4). Every call finds its session, checks that the
    /// session may still act, authorizes the operation on the container, and only then reaches the node's filesystem API.
    /// File IDs are the node's object IDs and the state volume is the container ID, so every connection keys a file the same
    /// way. Writes are buffered on the node and committed by a write-through write, FLUSH, and CLOSE before the reply (F22).
    /// Thread-safe.
    /// </summary>
    internal sealed partial class WardenSmbFileSystem : IOpenCifsFileSystem, IOpenCifsSharedStateVolume, IOpenCifsShareAuthorizer
    {
        /// <inheritdoc />
        public OpenCifsFileSystemCapabilities Capabilities
        {
            get
            {
                return _Capabilities;
            }
        }

        /// <inheritdoc />
        public string SharedStateVolumeId
        {
            get
            {
                return _Container.Id;
            }
        }

        /// <summary>
        /// The container served.
        /// </summary>
        public FrontendContainer Container
        {
            get
            {
                return _Container;
            }
        }

        private const int _MaxComponentLength = 255;
        private const int _MaxDirectoryPage = 1000;
        private const int _MaxKeyBytes = 1024;
        private const string _FileSystemName = "NTFS";
        private const string _InterimSuffix = ".smbcase";
        private readonly WardenSmbFrontend _Frontend;
        private readonly WardenSmbConnection _Connection;
        private readonly FrontendContainer _Container;
        private readonly DateTime _CreatedUtc;
        private readonly uint _VolumeSerial;
        private OpenCifsFileSystemCapabilities _Capabilities = NewCapabilities(false);
        private bool _Insensitive = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="frontend">Frontend.</param>
        /// <param name="connection">Connection.</param>
        /// <param name="container">Container.</param>
        public WardenSmbFileSystem(WardenSmbFrontend frontend, WardenSmbConnection connection, FrontendContainer container)
        {
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
            _Connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _Container = container ?? throw new ArgumentNullException(nameof(container));
            _CreatedUtc = DateTime.SpecifyKind(container.CreatedUtc, DateTimeKind.Utc);
            _VolumeSerial = StableHash(container.Id);
            frontend.State.NoteContainer(container.Id, container.BackendName);
        }

        /// <inheritdoc />
        public async ValueTask<OpenCifsShareAuthorizationResult> AuthorizeAsync(OpenCifsShareAuthorizationRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            _Connection.SignInSettled();
            if (!_Container.Active) return OpenCifsShareAuthorizationResult.Denied;
            WardenFileCall call = WardenFileCall.Start(ProtocolEnum.Smb, "TREE_CONNECT");
            try
            {
                OpenCifsServerSessionIdentity identity = request.Identity;
                WardenSmbSession session = await _Connection.SessionAsync(identity.Principal, identity.SessionId, request.Dialect, request.IsEncrypted, cancellationToken).ConfigureAwait(false);
                await RequireContainerAsync(cancellationToken).ConfigureAwait(false);
                await _Connection.AuthorizeAsync(session, "TREE_CONNECT", _Container, cancellationToken).ConfigureAwait(false);
                PepperX.Core.Models.Container backend = await _Frontend.Node.ReadContainerAsync(_Container.BackendName, cancellationToken).ConfigureAwait(false);
                _Insensitive = backend.NameCase == NameCaseEnum.Insensitive;
                _Capabilities = NewCapabilities(_Insensitive);
                call.End(RequestOutcomeEnum.Success);

                // The share grants everything and each request is authorized on its own: a grant or a removal then takes effect
                // without reconnecting, and every refusal is made, and audited, here.
                return OpenCifsShareAuthorizationResult.ReadWrite;
            }
            catch (OperationCanceledException ex)
            {
                call.End(RequestOutcomeEnum.ClientError, ex);
                throw;
            }
            catch (Exception ex)
            {
                NtStatus status = SmbErrors.StatusOf(ex);
                call.End(WardenFileCall.OutcomeOf(ex), ex);
                if (status != NtStatus.AccessDenied) _Frontend.LogInfo("SMB connect to container " + _Container.Id + " failed: " + ex.GetType().Name + ": " + ex.Message);
                return OpenCifsShareAuthorizationResult.Denied;
            }
        }

        /// <inheritdoc />
        public Task<OpenCifsFileSystemVolumeInformation> GetVolumeInformationAsync(OpenCifsServerCallerContext context, CancellationToken cancellationToken)
        {
            return RunAsync("QUERY_INFO", context, session =>
            {
                OpenCifsFileSystemVolumeInformation information = new OpenCifsFileSystemVolumeInformation
                {
                    VolumeLabel = _Container.Name.Length <= SmbFrontend.MaxVolumeLabelLength ? _Container.Name : _Container.Name.Substring(0, SmbFrontend.MaxVolumeLabelLength),
                    VolumeSerialNumber = _VolumeSerial,
                    VolumeCreationTimeUtc = _CreatedUtc
                };
                information.SectorsPerAllocationUnit = Math.Max(1U, _Capabilities.ClusterSize / information.BytesPerSector);
                ulong unit = (ulong)information.BytesPerSector * information.SectorsPerAllocationUnit;
                // How full the cluster is is not a tenant's to see.
                information.TotalAllocationUnits = (ulong)SmbFrontend.UnknownCapacityBytes / unit;
                information.CallerAvailableAllocationUnits = information.TotalAllocationUnits;
                information.ActualAvailableAllocationUnits = information.TotalAllocationUnits;
                return Task.FromResult(information);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsFileInformation?> LookupAsync(OpenCifsServerCallerContext context, string path, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(path);
            return RunAsync<OpenCifsFileInformation?>("QUERY_INFO", context, async session =>
            {
                // OpenCIFS looks the name up before it checks share modes for a CREATE, so this is where the open's part in
                // them is decided.
                await _Connection.DecideSharingAsync(session, _Container, cancellationToken).ConfigureAwait(false);
                VersionLookup? version = await VersionOfAsync(session, path, cancellationToken).ConfigureAwait(false);
                if (version != null) return version.Handle == null ? null : VersionInformationOf(version.Handle.Folder, version.Handle.File);
                FileObject? found = await TryResolveAsync(await ContainerPathAsync(path, false, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
                return found == null ? null : InformationOf(found);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsFileSystemCreateResult> CreateAsync(OpenCifsServerCallerContext context, OpenCifsFileSystemCreateRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("CREATE:Open", context, session => CreateCoreAsync(session, request, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public async Task CloseAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            if (handle is WardenSmbVersionHandle) return;
            WardenSmbFileHandle smb = HandleOf(handle);
            if (smb.Closed) return;
            smb.Closed = true;
            if (smb.IsDirectory || !smb.Dirty) return;
            WardenFileCall call = WardenFileCall.Start(ProtocolEnum.Smb, "CLOSE");
            try
            {
                // The bytes were authorized when they were written; the commit makes them last (F22).
                await CommitAsync(smb, cancellationToken).ConfigureAwait(false);
                call.End(RequestOutcomeEnum.Success);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                call.End(WardenFileCall.OutcomeOf(ex), ex);
                OpenCifsFileSystemException mapped = SmbErrors.ToSeam(ex);
                // Deleted while open: nothing is left to commit.
                if (mapped.Status == NtStatus.FileClosed || mapped.Status == NtStatus.ObjectNameNotFound) return;
                _Frontend.LogInfo("SMB CLOSE in container " + _Container.Id + " could not commit object " + smb.ObjectId + ": " + ex.Message);
                throw mapped;
            }
        }

        /// <inheritdoc />
        public Task<int> ReadAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long offset, Memory<byte> buffer, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken cancellationToken)
        {
            if (handle is WardenSmbVersionHandle version)
            {
                if (offset < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The offset is negative.");
                return RunAsync("READ", context, session => ReadVersionAsync(session, version, offset, buffer, cancellationToken), cancellationToken);
            }

            WardenSmbFileHandle smb = HandleOf(handle);
            if (offset < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The offset is negative.");
            return RunAsync("READ", context, async session =>
            {
                RequireFile(smb);
                int total = 0;
                while (total < buffer.Length)
                {
                    int want = Math.Min(buffer.Length - total, PepperX.Core.Settings.FilesSettings.MaxRangeIoBytes);
                    NfsNodeRead read = await _Frontend.Node.ReadAsync(_Container.BackendName, smb.ObjectId, offset + total, want, cancellationToken).ConfigureAwait(false);
                    read.Data.AsSpan().CopyTo(buffer.Span.Slice(total));
                    total += read.Data.Length;
                    if (read.Eof || read.Data.Length < want) break;
                }

                return total;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task WriteAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long offset, ReadOnlyMemory<byte> data, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken cancellationToken)
        {
            WardenSmbFileHandle smb = HandleOf(handle);
            if (offset < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The offset is negative.");
            return RunAsync("WRITE", context, async session =>
            {
                RequireFile(smb);
                int done = 0;
                while (done < data.Length)
                {
                    int count = Math.Min(data.Length - done, PepperX.Core.Settings.FilesSettings.MaxRangeIoBytes);
                    FileWriteResult written = await _Frontend.Node.WriteAsync(_Container.BackendName, smb.ObjectId, offset + done, data.Slice(done, count), false, cancellationToken).ConfigureAwait(false);
                    if (!smb.Dirty) smb.Verifier = written.WriteVerifier;
                    smb.Dirty = true;
                    _Frontend.NoteSize(_Container.Id, smb.ObjectId, written.SizeBytes);
                    RequireVerifier(smb, written.WriteVerifier);
                    done += count;
                }

                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task FlushAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            if (handle is WardenSmbVersionHandle) return Task.CompletedTask;
            WardenSmbFileHandle smb = HandleOf(handle);
            return RunAsync("FLUSH", context, async session =>
            {
                if (!smb.IsDirectory) await CommitAsync(smb, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsFileInformation> GetInformationAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            if (handle is WardenSmbVersionHandle version)
            {
                return RunAsync("QUERY_INFO", context, async session =>
                {
                    await RequireVersionAsync(session, version, cancellationToken).ConfigureAwait(false);
                    return VersionInformationOf(version.Folder, version.File);
                }, cancellationToken);
            }

            WardenSmbFileHandle smb = HandleOf(handle);
            return RunAsync("QUERY_INFO", context, async session => InformationOf(await ReadObjectAsync(smb, cancellationToken).ConfigureAwait(false)), cancellationToken);
        }

        /// <inheritdoc />
        public Task SetBasicInformationAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, OpenCifsFileBasicInformationChange change, CancellationToken cancellationToken)
        {
            WardenSmbFileHandle smb = HandleOf(handle);
            ArgumentNullException.ThrowIfNull(change);
            return RunAsync("SET_INFO", context, async session =>
            {
                if (change.IsEmpty) return true;
                // A time set after buffered writes must outlast them: commit first, so the commit at close changes nothing.
                if (!smb.IsDirectory && smb.Dirty) await CommitAsync(smb, cancellationToken).ConfigureAwait(false);
                FileAttributesUpdate update = SmbAttributeMapper.ToUpdate(change);
                if (update.AccessedUtc == null && update.ModifiedUtc == null && update.DosAttributes == null) return true;
                await _Frontend.Node.UpdateAsync(_Container.BackendName, smb.ObjectId, update, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task SetEndOfFileAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long endOfFile, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken cancellationToken)
        {
            WardenSmbFileHandle smb = HandleOf(handle);
            if (endOfFile < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The end of file is negative.");
            return RunAsync("SET_INFO", context, async session =>
            {
                RequireFile(smb);
                await SetSizeAsync(smb.ObjectId, endOfFile, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task SetAllocationSizeAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long allocationSize, CancellationToken cancellationToken)
        {
            WardenSmbFileHandle smb = HandleOf(handle);
            if (allocationSize < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The allocation size is negative.");
            return RunAsync("SET_INFO", context, async session =>
            {
                RequireFile(smb);
                // [MS-FSA] 2.1.5.15.1: an allocation below the end of file truncates it; a larger one reserves nothing here.
                FileObject current = await ReadObjectAsync(smb, cancellationToken).ConfigureAwait(false);
                if (allocationSize < SizeOf(current)) await SetSizeAsync(smb.ObjectId, allocationSize, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task RenameAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, string destinationPath, bool replaceIfExists, CancellationToken cancellationToken)
        {
            WardenSmbFileHandle smb = HandleOf(handle);
            ArgumentNullException.ThrowIfNull(destinationPath);
            return RunAsync("SET_INFO:Rename", context, session => RenameCoreAsync(session, smb, destinationPath, replaceIfExists, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public async Task DeleteAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            // The last handle to close deletes a marked file, whoever holds it. The delete is by whoever marked the file. Another
            // Warden or a node that marked it asked for the right to delete then; its session is not known here.
            WardenSmbFileHandle smb = HandleOf(handle);
            WardenFileCall call = WardenFileCall.Start(ProtocolEnum.Smb, "DELETE");
            try
            {
                WardenSmbMark? mark = await _Frontend.State.DeleteByAsync(new OpenCifsSharedFileKey(_Container.Id, smb.FileId), cancellationToken).ConfigureAwait(false);
                await RequireContainerAsync(cancellationToken).ConfigureAwait(false);
                if (mark != null)
                {
                    WardenSmbSession session = mark.Session ?? await SessionOfAsync(context, cancellationToken).ConfigureAwait(false);
                    if (session.Ended != null) throw new OpenCifsFileSystemException(NtStatus.AccessDenied, "The session that deleted the file may not act any more.");
                    await _Connection.AuthorizeAsync(session, "SET_INFO:Delete", _Container, cancellationToken).ConfigureAwait(false);
                }

                await DeleteCoreAsync(smb, cancellationToken).ConfigureAwait(false);
                call.End(RequestOutcomeEnum.Success);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw Failed("DELETE", call, ex);
            }
        }

        /// <inheritdoc />
        public Task<OpenCifsDirectoryPage> EnumerateDirectoryAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, OpenCifsDirectoryEnumerationRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (handle is WardenSmbVersionHandle version && version.IsDirectory) return RunAsync("QUERY_DIRECTORY", context, session => ListVersionAsync(session, version, request, cancellationToken), cancellationToken);
            WardenSmbFileHandle smb = HandleOf(handle);
            if (!smb.IsDirectory) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The handle does not refer to a directory.");
            return RunAsync("QUERY_DIRECTORY", context, async session =>
            {
                EnumerationResult<FileEntry> page = await _Frontend.Node.ListAsync(_Container.BackendName, smb.ObjectId, request.ResumeToken, Math.Clamp(request.MaximumEntries, 1, _MaxDirectoryPage), cancellationToken).ConfigureAwait(false);
                List<OpenCifsDirectoryEntry> entries = new List<OpenCifsDirectoryEntry>(page.Objects.Count);
                foreach (FileEntry entry in page.Objects)
                {
                    // A name that is not text (its bytes are not UTF-8) has no SMB spelling.
                    if (entry.NameBase64 != null || entry.Name.Length == 0) continue;
                    entries.Add(new OpenCifsDirectoryEntry(entry.Name, InformationOf(entry.ObjectId, entry.Kind, entry.Attributes?.SizeBytes ?? 0, entry.Attributes)));
                }

                return new OpenCifsDirectoryPage(entries, page.EndOfResults ? null : page.ContinuationToken);
            }, cancellationToken);
        }
    }
}
