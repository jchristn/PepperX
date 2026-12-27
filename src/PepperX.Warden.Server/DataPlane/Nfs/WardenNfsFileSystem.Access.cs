namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using OpenNFS.Server.Requests;
    using OpenNFS.Server.Responses;
    using PepperX.Core.Enums;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// What a caller may do, for ACCESS and the NFSv4 OPEN, and the size shown to tenants.
    /// </summary>
    public sealed partial class WardenNfsFileSystem
    {
        private const NfsAccessRights _ReadingRights = NfsAccessRights.Read | NfsAccessRights.Lookup | NfsAccessRights.Execute;

        /// <summary>
        /// The rights a caller has on an object, by its permissions on the container and, when they are enforced, the mode bits. The
        /// answer to ACCESS is advice, which clients ask for without wanting to do it, so what it leaves out is not audited; a refused
        /// OPEN is. Every operation is authorized again.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The rights.</returns>
        public Task<NfsCheckAccessResponse> CheckAccessAsync(NfsCheckAccessRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            // MOUNT is AuthorizeAsync's decision. The root that joins containers answers anybody, as it does for GETATTR.
            if (request.Reason == NfsAccessCheckReason.Mount) return Task.FromResult(new NfsCheckAccessResponse(request.RequestedRights));
            if (WardenNfsSourceId.TryParse(request.SourcePath, out WardenNfsSourceId id) && id.IsPseudo) return Task.FromResult(new NfsCheckAccessResponse(_ReadingRights));
            bool open = request.Reason == NfsAccessCheckReason.Open;
            return RunAsync(open ? "OPEN" : "ACCESS", request.Caller, async principal =>
            {
                WardenNfsTarget target;
                bool old = WardenNfsSnapshotSourceId.TryParse(request.SourcePath, out WardenNfsSnapshotSourceId snapshotId);
                if (old && snapshotId.IsList)
                {
                    await RequireSnapshotListAsync(snapshotId, principal, request.Caller, "GETATTR", request.CancellationToken).ConfigureAwait(false);
                    return new NfsCheckAccessResponse(_ReadingRights);
                }

                if (old)
                {
                    WardenNfsSnapshotTarget found = await TryResolveSnapshotAsync(snapshotId, principal, request.Caller, open ? "READ" : "GETATTR", request.CancellationToken).ConfigureAwait(false)
                        ?? throw new FileNotFoundException("The snapshot, or the folder it was reached through, no longer exists.", request.SourcePath);
                    target = AsObject(found);
                }
                else
                {
                    target = await ResolveAsync(request.SourcePath, principal, request.Caller, open && (request.RequestedRights & NfsAccessRights.Read) != 0 ? "READ" : open ? "WRITE" : "GETATTR", request.CancellationToken).ConfigureAwait(false);
                    if (open && (request.RequestedRights & NfsAccessRights.Modify) != 0) await AuthorizeAsync(principal, request.Caller, "WRITE", target.Container, null, request.CancellationToken).ConfigureAwait(false);
                }

                // The client had the file open before this Warden started, and nothing is read or written unchecked.
                if (request.Reason == NfsAccessCheckReason.ReclaimOpen) return new NfsCheckAccessResponse(old ? _ReadingRights : request.RequestedRights);
                if (open)
                {
                    if ((request.RequestedRights & NfsAccessRights.Read) != 0) RequireData(target, _PermissionRead);
                    if ((request.RequestedRights & NfsAccessRights.Modify) != 0) RequireData(target, _PermissionWrite);
                    return new NfsCheckAccessResponse(old ? _ReadingRights : request.RequestedRights);
                }

                return new NfsCheckAccessResponse(await RightsOfAsync(target, request, old).ConfigureAwait(false));
            }, open);
        }

        /// <summary>
        /// The size and free space of the storage: how full the cluster is is not a tenant's to see, so a large size, all of it free,
        /// as over SMB.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The size.</returns>
        public Task<NfsGetSpaceResponse> GetSpaceAsync(NfsGetSpaceRequest request)
        {
            const ulong size = SmbFrontend.UnknownCapacityBytes;
            return Task.FromResult(new NfsGetSpaceResponse { TotalBytes = size, FreeBytes = size, AvailableBytes = size });
        }

        private async Task<NfsAccessRights> RightsOfAsync(WardenNfsTarget target, NfsCheckAccessRequest request, bool readOnly)
        {
            NfsAccessRights rights = NfsAccessRights.None;
            bool folder = target.IsDirectory;
            bool execute = Permits(target, _PermissionExecute);
            if (await MayAsync("READ").ConfigureAwait(false))
            {
                if (Permits(target, _PermissionRead)) rights |= NfsAccessRights.Read;
                if (execute) rights |= folder ? NfsAccessRights.Lookup : NfsAccessRights.Execute;
            }

            if (readOnly || !Permits(target, _PermissionWrite)) return rights;
            if (!folder)
            {
                if (await MayAsync("WRITE").ConfigureAwait(false)) rights |= NfsAccessRights.Modify | NfsAccessRights.Extend;
                return rights;
            }

            if (!execute) return rights;
            if (await MayAsync("RENAME").ConfigureAwait(false)) rights |= NfsAccessRights.Modify;
            if (await MayAsync("CREATE").ConfigureAwait(false)) rights |= NfsAccessRights.Extend;
            if (await MayAsync("REMOVE").ConfigureAwait(false)) rights |= NfsAccessRights.Delete;
            return rights;

            Task<bool> MayAsync(string operation)
            {
                return IsAllowedAsync(target.Principal, request.Caller, target.Container, operation, request.CancellationToken);
            }
        }

        // Whether a principal may do an operation in a container. Nothing is audited: it did not ask to do it.
        private async Task<bool> IsAllowedAsync(WardenNfsPrincipal principal, NfsCallerContext? caller, FrontendContainer container, string operation, CancellationToken token)
        {
            OperationScope scope = OperationScopeMap.ClassifyNfs(operation);
            if (container.FileAccess.Refusal(ProtocolEnum.Nfs, scope.OperationType) != null) return false;
            RequestContext context = _Auth.ContextFor(principal, caller, operation, null);
            if (context.IsAdmin || context.IsTenantAdmin) return true;
            AuthorizationDecision decision = await _Authorization.EvaluateAsync(principal.TenantId, principal.Authentication.PrincipalType ?? PrincipalTypeEnum.Credential, principal.Authentication.PrincipalId ?? String.Empty, scope.ResourceType, scope.OperationType, container.Id, scope.IsAdminClass, token).ConfigureAwait(false);
            return decision.IsPermitted;
        }
    }
}
