namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// The container registry on the management port (W7, W15.2): a tenant's containers (list, enumerate, read, RESP
    /// index, file access), and for system administrators the reconciler's findings, adopt, and release (W7.7). Adopt, release, and
    /// the RESP index authorize inside the W7 services, so PreRouting leaves them to the service (one decision, one
    /// audit record). Without the container services these routes answer 503. Thread-safe.
    /// </summary>
    public sealed class ContainerRoutes
    {
        private const string _Tag = "Containers";
        private readonly ManagementApi _Api;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public ContainerRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            const string basePath = "/v1.0/tenants/{tenantGuid}/containers";
            OpenApiSchemaMetadata error = OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema);

            _Api.Get(server, "/v1.0/containers/findings", r => _Api.HandleAsync(r, c => FindingsAsync(r)), o => ManagementOpenApi.List(o, _Tag, "System administrators only. The reconciler's current findings (orphaned wx- containers, stale Provisioning or Deleting rows, missing backends) on the replica holding the reconciler lease. ?refresh=true runs a pass first.", nameof(ReconcileFinding))
                .WithParameter(OpenApiParameterMetadata.Query("refresh", "Run a reconcile pass first", false, null)));

            _Api.Post(server, basePath + "/adopt", r => _Api.HandleAsync(r, c => AdoptAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Tenant(o), _Tag, "System administrators only. Map an existing PepperX container (not a wx- name) into the tenant under a frontend name.", nameof(ContainerAdoptRequest), nameof(ContainerRegistryEntry), 201)
                .WithResponse(503, OpenApiResponseMetadata.Json("Node unavailable", error)));

            _Api.Post(server, basePath + "/{containerGuid}/release", r => _Api.HandleAsync(r, c => ReleaseAsync(c, r)), o => ManagementOpenApi.NoContent(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "containerGuid"), _Tag, "System administrators only. Remove the container from the tenant and keep the backend container and its data."));

            _Api.Put(server, basePath + "/{containerGuid}/resp-index", r => _Api.HandleAsync(r, c => RespIndexAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "containerGuid"), _Tag, "Map (index) or clear (null) the tenant's RESP database index for the container. Needs Container:Update on it.", nameof(RespIndexRequest), nameof(ContainerRegistryEntry), 200));

            _Api.Put(server, basePath + "/{containerGuid}/file-access", r => _Api.HandleAsync(r, c => FileAccessAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "containerGuid"), _Tag, "Offer the container over NFS or SMB, or withdraw it, or make it read-only for both; fields left out keep their values. Every container starts offered over both. It holds for connected clients too, and never grants more than the tenant's file-protocol settings and the caller's roles do. REST, S3, RESP, websockets, and MCP are not affected. Needs Container:Update on it.", nameof(ContainerFileAccessRequest), nameof(ContainerRegistryEntry), 200));

            _Api.Get(server, basePath, r => _Api.HandleAsync(r, c => ListAsync(c, r, QueryParameters.Enumeration(r))), o => ManagementOpenApi.List(ManagementOpenApi.Tenant(o), _Tag, "The tenant's containers the caller may read, as an EnumerationResult.", nameof(ContainerRegistryEntry)));
            _Api.Post(server, basePath + "/enumerate", r => _Api.HandleAsync(r, c => ListAsync(c, r, ManagementApi.ReadBody<EnumerationQuery>(r))), o => ManagementOpenApi.Enumerate(ManagementOpenApi.Tenant(o), _Tag, "Same as the GET list with the EnumerationQuery in the body.", nameof(ContainerRegistryEntry)));
            _Api.Get(server, basePath + "/{containerGuid}", r => _Api.HandleAsync(r, c => ReadAsync(r)), o => ManagementOpenApi.Read(ManagementOpenApi.Tenant(o), _Tag, "Read one container of the tenant.", "containerGuid", nameof(ContainerRegistryEntry)));
        }

        private async Task<object> FindingsAsync(ApiRequest request)
        {
            ContainerReconciler? reconciler = _Api.Reconciler;
            if (reconciler == null) throw new ManagementException(503, "BackendUnavailable", "The reconciler is not running.");
            string? refresh = QueryParameters.Text(request, "refresh");
            List<ReconcileFinding> findings = String.Equals(refresh, "true", StringComparison.OrdinalIgnoreCase)
                ? await reconciler.RunOnceAsync(request.CancellationToken).ConfigureAwait(false)
                : reconciler.Findings;
            EnumerationQuery query = QueryParameters.Enumeration(request);
            int skip = Math.Max(0, query.Skip);
            List<ReconcileFinding> page = new List<ReconcileFinding>();
            for (int i = skip; i < findings.Count && page.Count < query.MaxResults; i++) page.Add(findings[i]);
            long remaining = Math.Max(0, findings.Count - skip - page.Count);
            return EnumerationResult<ReconcileFinding>.Build(query, findings.Count, remaining, page, null);
        }

        private async Task<object> AdoptAsync(RequestContext context, ApiRequest request)
        {
            ContainerProvisioningService provisioning = Provisioning();
            ContainerAdoptRequest body = ManagementApi.ReadBody<ContainerAdoptRequest>(request);
            string tenantId = ManagementApi.Tenant(request);
            ContainerOperationResult result = await provisioning.AdoptAsync(context, tenantId, body.BackendName ?? String.Empty, body.Name ?? String.Empty, request.CancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess) throw Failure(context, ContainerProvisioningService.AdoptScope, result);
            return ManagementApi.Created(request, ContainerRegistryEntry.From(result.Container!, null));
        }

        private async Task<object> ReleaseAsync(RequestContext context, ApiRequest request)
        {
            ContainerProvisioningService provisioning = Provisioning();
            string tenantId = ManagementApi.Tenant(request);
            string containerId = ManagementApi.Parameter(request, "containerGuid");
            ContainerOperationResult result = await provisioning.ReleaseAsync(context, tenantId, containerId, request.CancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess) throw Failure(context, ContainerProvisioningService.ReleaseScope, result);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> RespIndexAsync(RequestContext context, ApiRequest request)
        {
            RespIndexService indexes = _Api.RespIndexes ?? throw new ManagementException(503, "BackendUnavailable", "The container services are not available.");
            string tenantId = ManagementApi.Tenant(request);
            string containerId = ManagementApi.Parameter(request, "containerGuid");
            RespIndexRequest body = ManagementApi.ReadBody<RespIndexRequest>(request);
            FrontendContainer? container = await _Api.Database.Containers.ReadAsync(tenantId, containerId, request.CancellationToken).ConfigureAwait(false);
            if (container == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Container not found.");
            OperationScope scope = OperationScopeMap.ClassifyManagement("PUT", "/v1.0/tenants/t/containers/c/resp-index", out Dictionary<string, string>? _);
            ContainerOperationResult result = await indexes.SetIndexAsync(context, container.Name, body.Index, scope, request.CancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess) throw Failure(context, scope, result);
            return ContainerRegistryEntry.From(result.Container ?? container, result.RespIndex);
        }

        private async Task<object> FileAccessAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string containerId = ManagementApi.Parameter(request, "containerGuid");
            ContainerFileAccessRequest body = ManagementApi.ReadBody<ContainerFileAccessRequest, ContainerFileAccess>(request);
            if (body.Nfs == null && body.Smb == null && body.ReadOnly == null) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "Give at least one of nfs, smb, and readOnly.");
            if (!await _Api.Database.Containers.ChangeFileAccessAsync(tenantId, containerId, body.Nfs, body.Smb, body.ReadOnly, request.CancellationToken).ConfigureAwait(false)) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Container not found.");
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            ContainerRegistryEntry entry = await EntryAsync(tenantId, containerId, request).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.ContainerFileAccessUpdated, context, tenantId, ResourceTypeEnum.Container, containerId, "file access of " + entry.Name + ": " + entry.FileAccess, 200, request.CancellationToken).ConfigureAwait(false);
            return entry;
        }

        private async Task<object> ListAsync(RequestContext context, ApiRequest request, EnumerationQuery query)
        {
            string tenantId = ManagementApi.Tenant(request);
            EnumerationResult<FrontendContainer> page = await _Api.Database.Containers.EnumerateAsync(tenantId, query, request.CancellationToken).ConfigureAwait(false);
            Dictionary<string, int> indexes = await IndexesAsync(tenantId, request).ConfigureAwait(false);
            bool filter = context.Authorization.Bypass == null;
            PrincipalTypeEnum? principalType = context.Authentication.PrincipalType;
            string? principalId = principalType == PrincipalTypeEnum.Credential ? context.Authentication.Credential?.Id : context.Authentication.User?.Id;
            List<ContainerRegistryEntry> visible = new List<ContainerRegistryEntry>();
            foreach (FrontendContainer container in page.Objects)
            {
                if (filter && principalType != null && principalId != null)
                {
                    AuthorizationDecision decision = await _Api.Authorization.EvaluateAsync(tenantId, principalType.Value, principalId, ResourceTypeEnum.Container, OperationTypeEnum.Read, container.Id, false, request.CancellationToken).ConfigureAwait(false);
                    if (!decision.IsPermitted) continue;
                }

                int index;
                visible.Add(ContainerRegistryEntry.From(container, indexes.TryGetValue(container.Id, out index) ? index : null));
            }

            EnumerationResult<ContainerRegistryEntry> result = EnumerationResult<ContainerRegistryEntry>.Build(query, page.TotalRecords, page.RecordsRemaining, visible, page.ContinuationToken);
            result.EndOfResults = page.EndOfResults;
            result.MaxResults = page.MaxResults;
            result.Skip = page.Skip;
            return result;
        }

        private async Task<object> ReadAsync(ApiRequest request)
        {
            return await EntryAsync(ManagementApi.Tenant(request), ManagementApi.Parameter(request, "containerGuid"), request).ConfigureAwait(false);
        }

        private async Task<ContainerRegistryEntry> EntryAsync(string tenantId, string containerId, ApiRequest request)
        {
            FrontendContainer? container = await _Api.Database.Containers.ReadAsync(tenantId, containerId, request.CancellationToken).ConfigureAwait(false);
            if (container == null) throw new IdentityRuleException(IdentityRuleEnum.NotFound, "Container not found.");
            ContainerRespIndex? mapping = await _Api.Database.ContainerRespIndexes.ReadByContainerAsync(tenantId, containerId, request.CancellationToken).ConfigureAwait(false);
            return ContainerRegistryEntry.From(container, mapping?.RespIndex);
        }

        private async Task<Dictionary<string, int>> IndexesAsync(string tenantId, ApiRequest request)
        {
            Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ContainerRespIndex index in await _Api.Database.ContainerRespIndexes.ListAsync(tenantId, request.CancellationToken).ConfigureAwait(false))
            {
                map[index.ContainerId] = index.RespIndex;
            }

            return map;
        }

        private ContainerProvisioningService Provisioning()
        {
            return _Api.Provisioning ?? throw new ManagementException(503, "BackendUnavailable", "The container services are not available.");
        }

        private static ManagementException Failure(RequestContext context, OperationScope scope, ContainerOperationResult result)
        {
            if (result.Outcome == ContainerOperationResultEnum.Denied && result.Decision != null)
            {
                // The same body as every other denial: AuthorizationDenied with what was needed in the details.
                ErrorResponse denied = AuthorizationFailure.Build(context, scope, result.Decision);
                return new ManagementException(AuthorizationFailure.StatusCode(context, result.Decision), denied.Error, denied.Message, denied.Details);
            }

            return new ManagementException(result.StatusCode, result.Error ?? "Error", result.Message);
        }
    }
}
