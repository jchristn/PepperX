namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System.IO;
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Abstractions;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Exports, MOUNT, file handles, and the write verifier.
    /// </summary>
    public sealed partial class WardenNfsFileSystem : INfsExportProvider, INfsMountAuthorization, IFileHandleProvider, IFileHandleLifecycle, INfsWriteVerifierProvider
    {
        /// <summary>
        /// Path of the NFSv4 pseudo root, which joins the caller's containers.
        /// </summary>
        public const string PseudoRootExportPath = "/";

        /// <summary>
        /// File handles name the frontend container and object, signed with a key from Warden's secret, so they stay valid
        /// across restarts and replicas.
        /// </summary>
        public bool HandlesArePersistent
        {
            get
            {
                return true;
            }
        }

        /// <summary>
        /// The exports a caller sees: the pseudo root, and <c>/{container}</c> for each container of its tenant it may mount.
        /// A call without an accepted identity sees only the pseudo root, which it cannot mount.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The exports.</returns>
        public async Task<NfsGetExportsResponse> GetExportsAsync(NfsGetExportsRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            List<OpenNfsExportDefinition> result = new List<OpenNfsExportDefinition>
            {
                new OpenNfsExportDefinition(PseudoRootExportPath, WardenNfsSourceId.PseudoRoot, false)
            };
            if (request.Caller == null) return new NfsGetExportsResponse(result);
            WardenNfsPrincipal principal;
            try
            {
                principal = await _Auth.AuthenticateAsync(request.Caller, request.CancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                return new NfsGetExportsResponse(result);
            }

            SortedDictionary<string, FrontendContainer> visible = await VisibleAsync(principal, request.Caller, request.CancellationToken).ConfigureAwait(false);
            foreach (KeyValuePair<string, FrontendContainer> pair in visible)
            {
                result.Add(new OpenNfsExportDefinition(PseudoRootExportPath + pair.Key, WardenNfsSourceId.ForObject(pair.Value.Id, 0), false));
            }

            return new NfsGetExportsResponse(result);
        }

        /// <summary>
        /// MOUNT: the pseudo root is hidden from export lists and cannot be mounted; a container export is mounted when the
        /// caller authenticates and holds <c>Container:Read</c> on it (refusals are audited).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Allow, Deny, or Hide.</returns>
        public async Task<NfsAuthorizeMountResponse> AuthorizeAsync(NfsAuthorizeMountRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            NfsMountAccessDisposition refused = request.Operation == NfsMountOperation.ListExports ? NfsMountAccessDisposition.Hide : NfsMountAccessDisposition.Deny;
            string exportPath = request.ExportDefinition.ExportPath;
            if (String.Equals(exportPath, PseudoRootExportPath, StringComparison.Ordinal)) return new NfsAuthorizeMountResponse(refused);
            if (!WardenNfsSourceId.TryParse(request.ExportDefinition.SourcePath, out WardenNfsSourceId id) || id.IsPseudo) return new NfsAuthorizeMountResponse(refused);
            if (request.Operation == NfsMountOperation.ListExports) return new NfsAuthorizeMountResponse(await MayListAsync(request, id).ConfigureAwait(false) ? NfsMountAccessDisposition.Allow : refused);
            try
            {
                return await RunAsync("MOUNT", request.Caller, async principal =>
                {
                    FrontendContainer? container = await ContainerAsync(principal, id.ContainerId, request.CancellationToken).ConfigureAwait(false);
                    if (container == null) throw new FileNotFoundException("The container does not exist.");
                    await AuthorizeAsync(principal, request.Caller, "MOUNT", container, null, request.CancellationToken).ConfigureAwait(false);
                    _Logging?.Info(_Header + principal.Display + " of tenant " + principal.TenantId + " mounted " + exportPath);
                    return new NfsAuthorizeMountResponse(NfsMountAccessDisposition.Allow);
                }).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                return new NfsAuthorizeMountResponse(refused);
            }
            catch (UnauthorizedAccessException ex)
            {
                _Logging?.Info(_Header + "mount of " + exportPath + " refused: " + ex.Message);
                return new NfsAuthorizeMountResponse(refused);
            }
        }

        // An export list is not an operation on a container: whoever may not see one is simply not shown it.
        private async Task<bool> MayListAsync(NfsAuthorizeMountRequest request, WardenNfsSourceId id)
        {
            try
            {
                WardenNfsPrincipal principal = await _Auth.AuthenticateAsync(request.Caller, request.CancellationToken).ConfigureAwait(false);
                FrontendContainer? container = await ContainerAsync(principal, id.ContainerId, request.CancellationToken).ConfigureAwait(false);
                return container != null && container.FileAccess.Nfs;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// The file handle of a source identifier.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The handle.</returns>
        /// <exception cref="ArgumentException">The identifier was not issued by this frontend.</exception>
        public Task<NfsCreateFileHandleResponse> CreateAsync(NfsCreateFileHandleRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            string source = request.Target.SourcePath;
            if (WardenNfsSnapshotSourceId.TryParse(source, out WardenNfsSnapshotSourceId old)) return Task.FromResult(new NfsCreateFileHandleResponse(new NfsFileHandle(_Codec.EncodeSnapshot(old))));
            if (!WardenNfsSourceId.TryParse(source, out WardenNfsSourceId id)) throw new ArgumentException("Source identifier '" + source + "' was not issued by Warden.");
            byte[] handle = id.IsPseudo ? _Codec.EncodePseudo() : _Codec.EncodeObject(id.ContainerId, id.ObjectId);
            return Task.FromResult(new NfsCreateFileHandleResponse(new NfsFileHandle(handle)));
        }

        /// <summary>
        /// The source identifier of a file handle. Every handle resolves into the pseudo root's export, of which every
        /// object is a member; whether the caller may use the object is decided by each operation, in the caller's tenant.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The resolution; malformed when the handle was not issued by Warden or its signature fails.</returns>
        public Task<NfsResolveFileHandleResponse> ResolveAsync(NfsResolveFileHandleRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            WardenNfsSnapshotSourceId? old = _Codec.DecodeSnapshot(request.FileHandle.Bytes.Span);
            if (old != null) return Task.FromResult(new NfsResolveFileHandleResponse(new NfsFileHandleResolution(true, new NfsFileHandleTarget(PseudoRootExportPath, old.ToString(), IdentityOf(old)))));
            if (!_Codec.TryDecode(request.FileHandle.Bytes.Span, out byte kind, out string containerId, out long objectId))
                return Task.FromResult(new NfsResolveFileHandleResponse(new NfsFileHandleResolution(false) { IsMalformed = true }));
            NfsFileHandleTarget target = kind == WardenNfsHandleCodec.PseudoKind
                ? new NfsFileHandleTarget(PseudoRootExportPath, WardenNfsSourceId.PseudoRoot)
                : new NfsFileHandleTarget(PseudoRootExportPath, WardenNfsSourceId.ForObject(containerId, objectId), IdentityOf(containerId, objectId));
            return Task.FromResult(new NfsResolveFileHandleResponse(new NfsFileHandleResolution(true, target)));
        }

        /// <summary>
        /// Handles do not change when a name is renamed.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Task.</returns>
        public Task PathRenamedAsync(NfsFileHandlePathRenamedRequest request)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Handles of removed objects resolve stale by themselves.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Task.</returns>
        public Task PathRemovedAsync(NfsFileHandlePathRemovedRequest request)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// The write verifier: it changes when the node writes go to restarts or changes, so clients resend uncommitted writes.
        /// </summary>
        /// <returns>Eight bytes.</returns>
        public byte[] GetWriteVerifier()
        {
            return _Node.WriteVerifier;
        }
    }
}
