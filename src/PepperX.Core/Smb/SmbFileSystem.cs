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
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using ProtocolFileAttributes = OpenCIFS.Protocol.FileAttributes;

    /// <summary>
    /// One SMB share over PepperX (archive/FILE_PROTOCOLS_PLAN.md FP8.1, FP8.3): the OpenCIFS storage seam over the filesystem API, the
    /// namespace, and the file data service. The share's folder is addressed by object ID, so it follows renames; file IDs
    /// are object IDs and the shared-state volume is the container ID, so every controller (and the cluster file state
    /// store, FP5) keys an object the same way. Writes are buffered and committed by a write-through write, FLUSH, and CLOSE
    /// before the reply (F22), or by every write when the share has <c>WriteThroughAlways</c>. Thread-safe.
    /// </summary>
    public sealed partial class SmbFileSystem : IOpenCifsFileSystem, IOpenCifsFileSystemServerSideCopy, IOpenCifsFileSystemPreviousVersions, IOpenCifsSharedStateVolume
    {
        #region Public-Members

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
                return _ContainerId;
            }
        }

        /// <summary>
        /// The share as last read. Replaced when the share changes.
        /// </summary>
        public SmbShare Share
        {
            get
            {
                return _Share;
            }
            set
            {
                _Share = value ?? throw new ArgumentNullException(nameof(value));
            }
        }

        /// <summary>
        /// Set when the share was deleted or its container or folder is gone: every call fails with
        /// STATUS_NETWORK_NAME_DELETED.
        /// </summary>
        public bool Revoked { get; set; } = false;

        /// <summary>
        /// Whether clients may cache files of this share (oplocks and leases). False in the first moments after this controller learned
        /// of the share, until every other controller has learned that writes to its container must break them (FP13).
        /// </summary>
        internal bool MayCache
        {
            get
            {
                return !_Frontend.IsClusterWide || Environment.TickCount64 - _KnownSince >= PostgresqlCachingGrantIndex.NewShareWait.TotalMilliseconds;
            }
        }

        #endregion

        #region Private-Members

        // A component of 255 UTF-16 units, as NTFS allows; PepperX keys are longer, so this is the tighter limit.
        private const int _MaxComponentLength = 255;
        private const int _MaxDirectoryPage = 1000;
        // How often a row is read again because its file was committed meanwhile.
        private const int _MaxReadsAgain = 4;
        private const string _FileSystemName = "NTFS";
        private const long _MaxReportedAllocation = 1L << 62;
        private const string _InterimSuffix = ".smbcase";

        private readonly SmbFrontend _Frontend;
        private readonly OpenCifsFileSystemCapabilities _Capabilities;
        private readonly Container _Container;
        private readonly string _ContainerId;
        private readonly string _ContainerName;
        private readonly long _RootObjectId;
        private readonly bool _Insensitive;
        private readonly DateTime _ContainerCreatedUtc;
        private readonly uint _VolumeSerial;
        private readonly long _KnownSince = Environment.TickCount64;
        private SmbShare _Share;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a share of a container.
        /// </summary>
        /// <param name="frontend">The frontend that owns the share.</param>
        /// <param name="share">Share.</param>
        /// <param name="container">The share's container.</param>
        public SmbFileSystem(SmbFrontend frontend, SmbShare share, Container container)
        {
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
            _Share = share ?? throw new ArgumentNullException(nameof(share));
            ArgumentNullException.ThrowIfNull(container);
            _Container = container;
            _ContainerId = container.Id;
            _ContainerName = container.Name;
            _RootObjectId = container.RootObjectId;
            _Insensitive = container.NameCase == NameCaseEnum.Insensitive;
            _ContainerCreatedUtc = DateTime.SpecifyKind(container.CreatedUtc, DateTimeKind.Utc);
            _VolumeSerial = unchecked((uint)StableHash(container.Id));
            _Capabilities = new OpenCifsFileSystemCapabilities
            {
                IsCaseSensitive = !_Insensitive,
                PreservesCase = true,
                SupportsUnicodeNames = true,
                // Alternate data streams are refused (design/files: no named streams); OpenCIFS answers name:stream with
                // STATUS_OBJECT_NAME_INVALID before the call reaches PepperX.
                SupportsNamedStreams = false,
                SupportsOpenByFileId = false,
                SupportsLocking = true,
                SupportsNotifications = true,
                // Whether any are offered is a live setting, asked on each request.
                SupportsPreviousVersions = true,
                FileSystemName = _FileSystemName,
                MaximumComponentNameLength = _MaxComponentLength
            };
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<OpenCifsFileSystemVolumeInformation> GetVolumeInformationAsync(OpenCifsServerCallerContext context, CancellationToken cancellationToken)
        {
            return RunAsync("QUERY_INFO", 0, async () =>
            {
                OpenCifsFileSystemVolumeInformation information = new OpenCifsFileSystemVolumeInformation
                {
                    VolumeLabel = Truncate(_ContainerName, SmbFrontend.MaxVolumeLabelLength),
                    VolumeSerialNumber = _VolumeSerial,
                    VolumeCreationTimeUtc = _ContainerCreatedUtc
                };
                information.SectorsPerAllocationUnit = Math.Max(1U, _Capabilities.ClusterSize / information.BytesPerSector);
                ulong unit = (ulong)information.BytesPerSector * information.SectorsPerAllocationUnit;
                StorageCapacity? capacity = await _Frontend.ReadCapacityAsync(cancellationToken).ConfigureAwait(false);
                long total = capacity != null && capacity.TotalBytes > 0 ? capacity.TotalBytes : SmbFrontend.UnknownCapacityBytes;
                long free = capacity != null && capacity.TotalBytes > 0 ? Math.Clamp(capacity.FreeBytes, 0L, capacity.TotalBytes) : SmbFrontend.UnknownCapacityBytes;
                information.TotalAllocationUnits = (ulong)total / unit;
                information.CallerAvailableAllocationUnits = (ulong)free / unit;
                information.ActualAvailableAllocationUnits = (ulong)free / unit;
                return information;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsFileInformation?> LookupAsync(OpenCifsServerCallerContext context, string path, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(path);
            CifsStateFlow.NameClient(context?.Identity?.Principal ?? context?.UserName, context?.ClientEndPoint?.Address);
            string? renamed = CifsStateFlow.TakeRename();
            return RunAsync<OpenCifsFileInformation?>("QUERY_INFO", 0, async () =>
            {
                if (renamed != null) await PrepareRenameAsync(renamed, cancellationToken).ConfigureAwait(false);
                VersionLookup? version = await VersionOfAsync(path, cancellationToken).ConfigureAwait(false);
                if (version != null) return version.Handle == null ? null : InformationOf(version.Handle.Folder.Snapshot, version.Handle.Node);
                string target = await ContainerPathAsync(path, false, cancellationToken).ConfigureAwait(false);
                long mark = _Frontend.Data.CommitMark();
                FileObject? found = await TryResolveAsync(target, cancellationToken).ConfigureAwait(false);
                if (found == null) return null;
                return await InformationOfAsync(found, mark, cancellationToken).ConfigureAwait(false);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsFileSystemCreateResult> CreateAsync(OpenCifsServerCallerContext context, OpenCifsFileSystemCreateRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(request);
            CifsStateFlow.NameClient(context.Identity?.Principal ?? context.UserName, context.ClientEndPoint?.Address);
            return RunAsync("CREATE", 0, () => CreateCoreAsync(context, request, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public Task CloseAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            if (handle is SmbVersionHandle) return RunVoidAsync("CLOSE", 0, () => Task.FromResult(true), cancellationToken, skipRevoked: true);
            SmbFileHandle smb = HandleOf(handle);
            return RunVoidAsync("CLOSE", 0, async () =>
            {
                if (smb.Closed) return true;
                smb.Closed = true;
                if (!smb.DataOpened) return true;
                try
                {
                    // F22: the close commits the object's buffered writes before the reply.
                    await CommitWritesAsync(smb.ObjectId, time => _Frontend.Data.CloseAsync(smb.ObjectId, cancellationToken, time), cancellationToken).ConfigureAwait(false);
                }
                catch (ObjectNotFoundException) when (smb.Deleted)
                {
                }
                catch (ObjectNotFoundException)
                {
                    // Deleted through another protocol or controller while open: nothing is left to commit.
                }
                finally
                {
                    _Frontend.CloseFile(smb.ObjectId);
                }
                return true;
            }, cancellationToken, skipRevoked: true);
        }

        /// <inheritdoc />
        public Task<int> ReadAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long offset, Memory<byte> buffer, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken cancellationToken)
        {
            if (offset < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The offset is negative.");
            if (handle is SmbVersionHandle version) return RunAsync("READ", 0, () => ReadVersionAsync(version, offset, buffer, cancellationToken), cancellationToken, bytesOut: count => count);
            SmbFileHandle smb = HandleOf(handle);
            return RunAsync("READ", 0, async () =>
            {
                RequireFile(smb);
                int total = 0;
                while (total < buffer.Length)
                {
                    int want = Math.Min(buffer.Length - total, FilesSettings.MaxRangeIoBytes);
                    FileReadResult read = await _Frontend.Data.ReadAsync(smb.ObjectId, offset + total, want, cancellationToken).ConfigureAwait(false);
                    read.Data.AsSpan().CopyTo(buffer.Span.Slice(total));
                    total += read.Data.Length;
                    if (read.Eof || read.Data.Length < want) break;
                }
                return total;
            }, cancellationToken, bytesOut: count => count);
        }

        /// <inheritdoc />
        public Task WriteAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long offset, ReadOnlyMemory<byte> data, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken cancellationToken)
        {
            SmbFileHandle smb = HandleOf(handle);
            if (offset < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The offset is negative.");
            return RunVoidAsync("WRITE", data.Length, async () =>
            {
                RequireFile(smb);
                RequireWritable();
                await WriteCoreAsync(smb, offset, data, timestampUpdates, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task FlushAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            if (handle is SmbVersionHandle) return RunVoidAsync("FLUSH", 0, () => Task.FromResult(true), cancellationToken);
            SmbFileHandle smb = HandleOf(handle);
            return RunVoidAsync("FLUSH", 0, async () =>
            {
                if (smb.IsDirectory) return true;
                // F22: FLUSH, and a write-through write (which OpenCIFS follows with this call), commit before the reply.
                await CommitWritesAsync(smb.ObjectId, time => _Frontend.Data.CommitAsync(smb.ObjectId, cancellationToken, time), cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsFileInformation> GetInformationAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            if (handle is SmbVersionHandle version)
            {
                return RunAsync("QUERY_INFO", 0, async () =>
                {
                    await RequireVersionAsync(version, cancellationToken).ConfigureAwait(false);
                    return InformationOf(version.Folder.Snapshot, version.Node);
                }, cancellationToken);
            }
            SmbFileHandle smb = HandleOf(handle);
            return RunAsync("QUERY_INFO", 0, async () =>
            {
                long mark = _Frontend.Data.CommitMark();
                FileObject current = await _Frontend.FileSystem.ReadObjectAsync(_ContainerName, smb.ObjectId, cancellationToken).ConfigureAwait(false);
                return await InformationOfAsync(current, mark, cancellationToken).ConfigureAwait(false);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task SetBasicInformationAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, OpenCifsFileBasicInformationChange change, CancellationToken cancellationToken)
        {
            SmbFileHandle smb = HandleOf(handle);
            ArgumentNullException.ThrowIfNull(change);
            return RunVoidAsync("SET_INFO", 0, async () =>
            {
                RequireWritable();
                if (change.IsEmpty) return true;
                if (_Frontend.OpenFileOf(smb.ObjectId)?.Dirty == true)
                {
                    // A time set after buffered writes, through any open, must outlast them: commit first, so the commit at
                    // close changes nothing.
                    await CommitWritesAsync(smb.ObjectId, time => _Frontend.Data.CommitAsync(smb.ObjectId, cancellationToken, time), cancellationToken).ConfigureAwait(false);
                }
                smb.FrozenWriteTimeUtc = null;
                FileAttributesUpdate update = SmbAttributeMapper.ToUpdate(change);
                if (update.AccessedUtc == null && update.ModifiedUtc == null && update.DosAttributes == null) return true;
                await _Frontend.FileSystem.UpdateAttributesAsync(_ContainerName, smb.ObjectId, update, null, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task SetEndOfFileAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long endOfFile, OpenCifsFileTimestampUpdates timestampUpdates, CancellationToken cancellationToken)
        {
            SmbFileHandle smb = HandleOf(handle);
            if (endOfFile < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The end of file is negative.");
            return RunVoidAsync("SET_INFO", 0, async () =>
            {
                RequireFile(smb);
                RequireWritable();
                await ResizeAsync(smb, endOfFile, timestampUpdates, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task SetAllocationSizeAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, long allocationSize, CancellationToken cancellationToken)
        {
            SmbFileHandle smb = HandleOf(handle);
            if (allocationSize < 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The allocation size is negative.");
            return RunVoidAsync("SET_INFO", 0, async () =>
            {
                RequireFile(smb);
                RequireWritable();
                // [MS-FSA] 2.1.5.15.1: an allocation below the end of file truncates it. A larger one is reported back until the
                // last close and reserves nothing, because PepperX allocates as it writes.
                long size = await _Frontend.Data.GetSizeAsync(smb.ObjectId, cancellationToken).ConfigureAwait(false);
                if (allocationSize < size) await ResizeAsync(smb, allocationSize, OpenCifsFileTimestampUpdates.LastWrite, cancellationToken).ConfigureAwait(false);
                SmbOpenFile? open = _Frontend.OpenFileOf(smb.ObjectId);
                if (open != null) open.AllocationSize = Math.Min(allocationSize, _MaxReportedAllocation);
                return true;
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task RenameAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, string destinationPath, bool replaceIfExists, CancellationToken cancellationToken)
        {
            SmbFileHandle smb = HandleOf(handle);
            ArgumentNullException.ThrowIfNull(destinationPath);
            return RunVoidAsync("SET_INFO", 0, () => RenameCoreAsync(smb, destinationPath, replaceIfExists, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public Task DeleteAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, CancellationToken cancellationToken)
        {
            SmbFileHandle smb = HandleOf(handle);
            return RunVoidAsync("DELETE", 0, () => DeleteCoreAsync(smb, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public Task<OpenCifsDirectoryPage> EnumerateDirectoryAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle handle, OpenCifsDirectoryEnumerationRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (handle is SmbVersionHandle version && version.IsDirectory) return RunAsync("QUERY_DIRECTORY", 0, () => ListVersionAsync(version, request, cancellationToken), cancellationToken);
            SmbFileHandle smb = HandleOf(handle);
            if (!smb.IsDirectory) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "The handle does not refer to a directory.");
            return RunAsync("QUERY_DIRECTORY", 0, async () =>
            {
                FileEntryQuery query = new FileEntryQuery
                {
                    IncludeAttributes = true,
                    MaxResults = Math.Clamp(request.MaximumEntries, 1, _MaxDirectoryPage),
                    ContinuationToken = request.ResumeToken
                };
                long mark = _Frontend.Data.CommitMark();
                EnumerationResult<FileEntry> page = await _Frontend.FileSystem.ListEntriesAsync(_ContainerName, smb.ObjectId, query, cancellationToken).ConfigureAwait(false);
                List<OpenCifsDirectoryEntry> entries = new List<OpenCifsDirectoryEntry>(page.Objects.Count);
                foreach (FileEntry entry in page.Objects)
                {
                    // A name that is not text (its bytes are not UTF-8) has no SMB spelling.
                    if (entry.NameBase64 != null || entry.Name.Length == 0) continue;
                    entries.Add(new OpenCifsDirectoryEntry(entry.Name, await InformationOfAsync(entry, mark, cancellationToken).ConfigureAwait(false)));
                }
                return new OpenCifsDirectoryPage(entries, page.EndOfResults ? null : page.ContinuationToken);
            }, cancellationToken);
        }

        /// <inheritdoc />
        public Task CopyRangeAsync(OpenCifsServerCallerContext context, IOpenCifsFileHandle source, long sourceOffset, IOpenCifsFileHandle destination, long destinationOffset, int length, OpenCifsFileTimestampUpdates sourceTimestampUpdates, OpenCifsFileTimestampUpdates destinationTimestampUpdates, CancellationToken cancellationToken)
        {
            SmbFileHandle to = HandleOf(destination);
            if (sourceOffset < 0 || destinationOffset < 0 || length <= 0) throw new OpenCifsFileSystemException(NtStatus.InvalidParameter, "Offsets must be zero or greater and the length positive.");
            if (source is SmbVersionHandle version)
            {
                return RunVoidAsync("IOCTL", 0, async () =>
                {
                    RequireFile(to);
                    RequireWritable();
                    await CopyVersionAsync(version, sourceOffset, to, destinationOffset, length, destinationTimestampUpdates, cancellationToken).ConfigureAwait(false);
                    return true;
                }, cancellationToken);
            }
            SmbFileHandle from = HandleOf(source);
            return RunVoidAsync("IOCTL", 0, async () =>
            {
                RequireFile(from);
                RequireFile(to);
                RequireWritable();
                // Server-side copy shares pieces (FP2.6); it works on committed data, so both sides commit first.
                await _Frontend.Data.CommitAsync(from.ObjectId, cancellationToken).ConfigureAwait(false);
                if (to.ObjectId != from.ObjectId) await _Frontend.Data.CommitAsync(to.ObjectId, cancellationToken).ConfigureAwait(false);
                long size = await _Frontend.Data.GetSizeAsync(from.ObjectId, cancellationToken).ConfigureAwait(false);
                if (sourceOffset + length > size) throw new OpenCifsFileSystemException(NtStatus.InvalidViewSize, "The source range passes the end of the source file.");
                await _Frontend.Data.CopyAsync(from.ObjectId, sourceOffset, to.ObjectId, destinationOffset, length, cancellationToken).ConfigureAwait(false);
                return true;
            }, cancellationToken);
        }

        #endregion
    }
}
