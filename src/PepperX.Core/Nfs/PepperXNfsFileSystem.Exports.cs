namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Abstractions;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;

    /// <summary>
    /// Exports, MOUNT authorization, filehandles, the write verifier, and the NFSv4 pseudo-root.
    /// </summary>
    public sealed partial class PepperXNfsFileSystem : INfsExportProvider, INfsMountAuthorization, IFileHandleProvider, IFileHandleLifecycle, INfsWriteVerifierProvider
    {
        #region Public-Members

        /// <summary>
        /// The export path of the NFSv4 pseudo-root, under which every export is reached by its name.
        /// </summary>
        public const string PseudoRootExportPath = "/";

        /// <summary>
        /// Handles name objects by ID, so they last for the object's lifetime, across renames, restarts, and controllers.
        /// </summary>
        public bool HandlesArePersistent
        {
            get
            {
                return true;
            }
        }

        #endregion

        #region Private-Members

        private const uint _PseudoMode = 365;
        private volatile NfsExportSnapshot? _Snapshot = null;
        // When this controller learned that a container has an export.
        private readonly ConcurrentDictionary<string, long> _ExportedSince = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// The exports OpenNFS resolves handles and MOUNT requests against: the pseudo-root, then each export whose folder
        /// exists. Which of them a client may list or mount is <see cref="AuthorizeAsync"/>'s decision.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Exports.</returns>
        public async Task<NfsGetExportsResponse> GetExportsAsync(NfsGetExportsRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
            List<OpenNfsExportDefinition> result = new List<OpenNfsExportDefinition>
            {
                new OpenNfsExportDefinition(PseudoRootExportPath, NfsSourceId.PseudoRoot, false)
            };
            foreach (NfsServedExport served in snapshot.Exports)
            {
                // Every export is listed here, admitted or not: MOUNT then refuses a client outside an export's networks
                // with ACCES (through AuthorizeAsync) rather than claiming the export does not exist, and every NFS request
                // checks the caller against its export again.
                NfsObjectRecord? root = await _Files.NfsLocateAsync(served.Container, served.RootObjectId, request.CancellationToken).ConfigureAwait(false);
                if (root == null || root.Entry.Kind != FsEntryKindEnum.Directory) continue;
                result.Add(new OpenNfsExportDefinition(served.ExportPath, NfsSourceId.ForObject(served.Export.Id, served.RootObjectId), served.Export.ReadOnly));
            }
            return new NfsGetExportsResponse(result);
        }

        /// <summary>
        /// Decide an NFSv3 MOUNT or export list request: the pseudo-root is hidden and cannot be mounted; an export is
        /// listed and mounted by clients in its networks (over TLS when it requires it).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Decision.</returns>
        public async Task<NfsAuthorizeMountResponse> AuthorizeAsync(NfsAuthorizeMountRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            string exportPath = request.ExportDefinition.ExportPath;
            if (String.Equals(exportPath, PseudoRootExportPath, StringComparison.Ordinal))
            {
                return new NfsAuthorizeMountResponse(request.Operation == NfsMountOperation.ListExports ? NfsMountAccessDisposition.Hide : NfsMountAccessDisposition.Deny);
            }
            NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
            NfsServedExport? served = snapshot.ByName(exportPath.TrimStart('/'));
            string client = ClientOf(request.Caller)?.ToString() ?? request.ClientHostName;
            if (served == null)
            {
                _Logging?.Info(_Header + "NFS mount of " + exportPath + " refused for " + client + ": no such export");
                return new NfsAuthorizeMountResponse(NfsMountAccessDisposition.Deny);
            }
            if (!Admits(served, request.Caller))
            {
                if (request.Operation == NfsMountOperation.Mount)
                {
                    string reason = served.Export.RequireTls && request.Caller != null && request.Caller.Transport != NfsTransportKind.Tls
                        ? "the export requires TLS"
                        : "not in client networks " + String.Join(", ", served.Export.ClientNetworks);
                    _Logging?.Info(_Header + "NFS mount of " + exportPath + " refused for " + client + ": " + reason);
                }
                return new NfsAuthorizeMountResponse(request.Operation == NfsMountOperation.ListExports ? NfsMountAccessDisposition.Hide : NfsMountAccessDisposition.Deny);
            }
            if (request.Operation == NfsMountOperation.Mount) RecordClient(served, client);
            return new NfsAuthorizeMountResponse(NfsMountAccessDisposition.Allow);
        }

        /// <summary>
        /// Issue the filehandle of an object or pseudo-root folder.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Handle.</returns>
        public async Task<NfsCreateFileHandleResponse> CreateAsync(NfsCreateFileHandleRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            string source = request.Target.SourcePath;
            if (NfsSnapshotSourceId.TryParse(source, out NfsSnapshotSourceId snapshotId))
            {
                NfsServedExport of = (await SnapshotAsync(request.CancellationToken).ConfigureAwait(false)).ById(snapshotId.ExportId) ?? throw new System.IO.FileNotFoundException("The export no longer exists.", source);
                NfsSnapshotHandle handle = new NfsSnapshotHandle(of.HandleKey, snapshotId.FolderId, snapshotId.IsList ? 0UL : NfsFileHandleCodec.KeyOf(snapshotId.SnapshotId), snapshotId.NodeId);
                return new NfsCreateFileHandleResponse(new NfsFileHandle(_Codec.EncodeSnapshot(handle)));
            }
            if (!NfsSourceId.TryParse(source, out NfsSourceId id)) throw new ArgumentException("Source identifier '" + source + "' was not issued by this controller.");
            if (id.IsPseudo) return new NfsCreateFileHandleResponse(new NfsFileHandle(_Codec.EncodePseudo(NfsFileHandleCodec.KeyOf(source))));
            NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
            NfsServedExport served = snapshot.ById(id.ExportId) ?? throw new System.IO.FileNotFoundException("The export no longer exists.", source);
            return new NfsCreateFileHandleResponse(new NfsFileHandle(_Codec.EncodeObject(served.HandleKey, id.ObjectId)));
        }

        /// <summary>
        /// Resolve a filehandle to its export and object. A handle that is not this cluster's, or was altered, is malformed
        /// (BADHANDLE); one of an export that is gone is stale.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Resolution.</returns>
        public async Task<NfsResolveFileHandleResponse> ResolveAsync(NfsResolveFileHandleRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            NfsSnapshotHandle? snapshotHandle = _Codec.DecodeSnapshot(request.FileHandle.Bytes.Span);
            if (snapshotHandle != null) return await ResolveSnapshotHandleAsync(snapshotHandle, request.CancellationToken).ConfigureAwait(false);
            if (!_Codec.TryDecode(request.FileHandle.Bytes.Span, out byte kind, out ulong key, out long objectId))
                return new NfsResolveFileHandleResponse(new NfsFileHandleResolution(false) { IsMalformed = true });
            NfsExportSnapshot snapshot = await SnapshotAsync(request.CancellationToken).ConfigureAwait(false);
            if (kind == NfsFileHandleCodec.PseudoKind)
            {
                string? path = snapshot.PseudoByKey(key);
                if (path == null) return new NfsResolveFileHandleResponse(new NfsFileHandleResolution(false));
                return new NfsResolveFileHandleResponse(new NfsFileHandleResolution(true, new NfsFileHandleTarget(PseudoRootExportPath, NfsSourceId.ForPseudo(path))));
            }
            NfsServedExport? served = snapshot.ByKey(key);
            if (served == null) return new NfsResolveFileHandleResponse(new NfsFileHandleResolution(false));
            NfsFileHandleTarget target = new NfsFileHandleTarget(served.ExportPath, NfsSourceId.ForObject(served.Export.Id, objectId), IdentityOf(served.Container.Id, objectId));
            return new NfsResolveFileHandleResponse(new NfsFileHandleResolution(true, target));
        }

        /// <summary>
        /// Nothing to record: handles name objects, not paths.
        /// </summary>
        /// <param name="request">The rename.</param>
        /// <returns>Task.</returns>
        public Task PathRenamedAsync(NfsFileHandlePathRenamedRequest request)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Nothing to record: a removed object's handles go stale because its ID names nothing.
        /// </summary>
        /// <param name="request">The removal.</param>
        /// <returns>Task.</returns>
        public Task PathRemovedAsync(NfsFileHandlePathRemovedRequest request)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// This controller's write verifier (F22): it changes when the controller restarts, which is when UNSTABLE data it
        /// acknowledged may be lost.
        /// </summary>
        /// <returns>Eight bytes.</returns>
        public byte[] GetWriteVerifier()
        {
            return _Data.WriteVerifierBytes;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether files of a container may be delegated. False in the first moments after this controller learned of its export, until
        /// every other controller has learned that writes to the container must recall delegations (FP13).
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <returns>True if so.</returns>
        internal bool MayDelegate(string containerId)
        {
            return _ExportedSince.TryGetValue(containerId, out long since) && (!_NumericCursors || Environment.TickCount64 - since >= PostgresqlCachingGrantIndex.NewShareWait.TotalMilliseconds);
        }

        #endregion

        #region Private-Methods

        private async Task<NfsExportSnapshot> SnapshotAsync(CancellationToken token)
        {
            IReadOnlyList<NfsExport> source = await _Exports.ServedAsync(token).ConfigureAwait(false);
            NfsExportSnapshot? current = _Snapshot;
            if (current != null && ReferenceEquals(current.Source, source)) return current;
            List<NfsServedExport> served = new List<NfsServedExport>();
            foreach (NfsExport export in source)
            {
                Container? container = await _Files.ContainerByIdAsync(export.ContainerId, token).ConfigureAwait(false);
                if (container == null) continue;
                served.Add(new NfsServedExport(export, container, NfsFileHandleCodec.KeyOf(export.Id)));
            }
            NfsExportSnapshot built = new NfsExportSnapshot(source, served);
            HashSet<string> containers = new HashSet<string>(served.Select(e => e.Container.Id), StringComparer.Ordinal);
            foreach (string id in containers) _ExportedSince.TryAdd(id, Environment.TickCount64);
            foreach (string id in _ExportedSince.Keys)
            {
                if (!containers.Contains(id)) _ExportedSince.TryRemove(id, out _);
            }
            _Snapshot = built;
            return built;
        }

        private void RecordClient(NfsServedExport served, string client)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _Exports.RecordClientAsync(served.Export.Id, client, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    _Logging?.Debug(_Header + "could not record the last client of export " + served.Export.Name + ": " + ex.Message);
                }
            });
        }

        // A pseudo-root folder: read-only, owned by root, its times the controller's start.
        private NfsPathInfo PseudoInfo(string path)
        {
            DateTimeOffset boot = new DateTimeOffset(_BootUtc);
            return new NfsPathInfo(NfsSourceId.ForPseudo(path), NfsPathKind.Directory, (ulong)_DirectorySizeBytes, boot, boot, boot, _PseudoMode, new NfsFileHandleIdentity(IdentityScheme, "pseudo:" + path))
            {
                LinkCount = (uint)_DirectoryLinks,
                FileId = PseudoFileId(path)
            };
        }

        // Object IDs are positive 63-bit numbers; pseudo folders take file IDs with the top bit set, so they never collide.
        private static ulong PseudoFileId(string path)
        {
            const ulong topBit = 1UL << 63;
            return NfsFileHandleCodec.KeyOf(NfsSourceId.PseudoPrefix + path) | topBit;
        }

        // The names a caller sees in a pseudo folder: those that lead to an export it is admitted to.
        private List<string> VisibleChildren(NfsExportSnapshot snapshot, string path, NfsCallerContext? caller)
        {
            List<string> visible = new List<string>();
            foreach (string name in snapshot.ChildrenOf(path))
            {
                string full = path.Length == 0 ? name : path + "/" + name;
                if (snapshot.Below(full).Any(e => Admits(e, caller))) visible.Add(name);
            }
            return visible;
        }

        #endregion
    }
}
