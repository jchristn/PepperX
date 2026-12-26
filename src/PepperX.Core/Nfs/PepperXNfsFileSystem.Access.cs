namespace PepperX.Core.Nfs
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Smb;
    using PepperX.Core.Storage;

    /// <summary>
    /// What a caller may do, for ACCESS and the NFSv4 OPEN, and how much room there is.
    /// </summary>
    public sealed partial class PepperXNfsFileSystem
    {
        #region Public-Members

        /// <summary>
        /// Total and free bytes of the storage, or null when unknown.
        /// </summary>
        public Func<CancellationToken, Task<StorageCapacity>>? CapacitySource { get; set; } = null;

        #endregion

        #region Private-Members

        private const NfsAccessRights _AllRights = NfsAccessRights.Read | NfsAccessRights.Lookup | NfsAccessRights.Modify | NfsAccessRights.Extend | NfsAccessRights.Delete | NfsAccessRights.Execute;
        private const NfsAccessRights _ReadingRights = NfsAccessRights.Read | NfsAccessRights.Lookup | NfsAccessRights.Execute;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The rights a caller has on an object, by its mode bits. An OPEN is granted what the READs and WRITEs after it are: the owner
        /// may open its file whatever the mode says, and who may execute a file may read it. Every operation checks again.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The rights.</returns>
        public Task<NfsCheckAccessResponse> CheckAccessAsync(NfsCheckAccessRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync(request.Reason == NfsAccessCheckReason.Open ? "OPEN" : "ACCESS", request.Caller, async scope =>
            {
                // MOUNT is AuthorizeAsync's decision. Clients mount as root, which a squash may leave without a right on the folder.
                if (request.Reason == NfsAccessCheckReason.Mount) return new NfsCheckAccessResponse(request.RequestedRights);
                bool open = request.Reason != NfsAccessCheckReason.Access;
                if (NfsSourceId.TryParse(request.SourcePath, out NfsSourceId id) && id.IsPseudo) return new NfsCheckAccessResponse(_ReadingRights);
                if (NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId))
                {
                    if (snapshotId.IsList)
                    {
                        await RequireSnapshotListAsync(snapshotId, request.Caller, scope, request.CancellationToken).ConfigureAwait(false);
                        return new NfsCheckAccessResponse(_ReadingRights);
                    }
                    NfsSnapshotTarget old = await ResolveSnapshotAsync(snapshotId, request.Caller, request.CancellationToken).ConfigureAwait(false);
                    scope.Container = old.Live.Served.Container.Name;
                    return new NfsCheckAccessResponse(_ReadingRights & RightsOf(old.Live.Who, PosixOf(old), old.Node.Kind == FsEntryKindEnum.Directory, open));
                }
                NfsTarget target = await TryResolveAsync(request.SourcePath, request.Caller, request.CancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("The object no longer exists; look it up again.", request.SourcePath);
                scope.Container = target.Served.Container.Name;
                // The client had the file open before this server started, and nothing is read or written unchecked.
                NfsAccessRights rights = request.Reason == NfsAccessCheckReason.ReclaimOpen
                    ? _AllRights
                    : RightsOf(target.Who, PosixOf(target.Served, target.Record), target.Record.Entry.Kind == FsEntryKindEnum.Directory, open);
                return new NfsCheckAccessResponse(target.Served.Export.ReadOnly ? rights & _ReadingRights : rights);
            });
        }

        /// <summary>
        /// The size and free space of the storage, which every container shares.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Bytes; the number of files is not limited and reported as 0.</returns>
        public Task<NfsGetSpaceResponse> GetSpaceAsync(NfsGetSpaceRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return RunAsync("FSSTAT", request.Caller, async scope =>
            {
                string source = NfsSnapshotSourceId.TryParse(request.SourcePath, out NfsSnapshotSourceId snapshotId) ? snapshotId.FolderSourceId : request.SourcePath;
                if (!NfsSourceId.TryParse(source, out NfsSourceId id)) throw new FileNotFoundException("The object no longer exists; look it up again.", request.SourcePath);
                if (!id.IsPseudo)
                {
                    NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
                    NfsServedExport served = snapshot.ById(id.ExportId) ?? throw new FileNotFoundException("The export no longer exists.", request.SourcePath);
                    Admit(served, request.Caller);
                    scope.Container = served.Container.Name;
                }
                StorageCapacity? capacity = null;
                try
                {
                    if (CapacitySource != null) capacity = await CapacitySource(request.CancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Debug(_Header + "storage capacity unavailable: " + ex.Message);
                }
                // As over SMB: a size nobody knows is a large one, because programs refuse to write to a full disk.
                bool known = capacity != null && capacity.TotalBytes > 0;
                ulong total = (ulong)(known ? capacity!.TotalBytes : SmbFrontend.UnknownCapacityBytes);
                ulong free = known ? (ulong)Math.Clamp(capacity!.FreeBytes, 0L, capacity.TotalBytes) : total;
                return new NfsGetSpaceResponse { TotalBytes = total, FreeBytes = free, AvailableBytes = free };
            });
        }

        #endregion

        #region Private-Methods

        private NfsAccessRights RightsOf(NfsCallerIdentity who, PosixAttributes posix, bool directory, bool open)
        {
            if (!EnforceModeBits) return _AllRights;
            bool read = NfsPermissions.Allows(who, posix.Uid, posix.Gid, posix.Mode, NfsPermissions.Read, directory);
            bool write = NfsPermissions.Allows(who, posix.Uid, posix.Gid, posix.Mode, NfsPermissions.Write, directory);
            bool execute = NfsPermissions.Allows(who, posix.Uid, posix.Gid, posix.Mode, NfsPermissions.Execute, directory);
            if (open)
            {
                bool owner = who.Uid == posix.Uid;
                read = read || execute || owner;
                write = write || owner;
            }
            NfsAccessRights rights = NfsAccessRights.None;
            if (read) rights |= NfsAccessRights.Read;
            if (execute) rights |= directory ? NfsAccessRights.Lookup : NfsAccessRights.Execute;
            if (write && !directory) rights |= NfsAccessRights.Modify | NfsAccessRights.Extend;
            // Changing what a folder holds needs search permission too.
            if (write && execute && directory) rights |= NfsAccessRights.Modify | NfsAccessRights.Extend | NfsAccessRights.Delete;
            return rights;
        }

        #endregion
    }
}
