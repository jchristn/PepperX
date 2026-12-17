namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Per-tenant RESP database indexes (W7.5). A tenant's <c>SELECT n</c> (0 to
    /// <see cref="NamespaceOptions.RespDatabasesPerTenant"/> minus 1) reaches the container mapped to <c>n</c> in
    /// <c>containerrespindexes</c>, or else the tenant's container named <c>resp&lt;n&gt;</c>, created on first use when
    /// the principal may create containers. PepperX's global <c>RespDatabaseIndex</c> is never used: the RESP data plane
    /// selects the backend container by name (P1). <c>PUT /v1.0/containers/{c}/resp-index</c> is answered here and never
    /// forwarded. Thread-safe.
    /// </summary>
    public sealed class RespIndexService
    {
        /// <summary>
        /// The REST classification of <c>PUT /v1.0/containers/{container}/resp-index</c> (<c>Container:Update</c> on the
        /// container), used when a caller passes no scope.
        /// </summary>
        public static OperationScope SetIndexScope { get; } = OperationScopeMap.ClassifyRest("PUT", "/v1.0/containers/c/resp-index", out _);

        private readonly ContainerNamespaceService _Namespace;
        private readonly ContainerProvisioningService _Provisioning;
        private readonly AuthorizationEvaluator _Evaluator;
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="provisioning">Provisioning service; its namespace service, driver, and options are used.</param>
        /// <param name="evaluator">Authorization evaluator.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public RespIndexService(ContainerProvisioningService provisioning, AuthorizationEvaluator evaluator)
        {
            _Provisioning = provisioning ?? throw new ArgumentNullException(nameof(provisioning));
            _Evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
            _Namespace = provisioning.Namespace;
            _Database = _Namespace.Database;
        }

        /// <summary>
        /// Resolve a tenant's <c>SELECT n</c>. The mapped container wins; otherwise the tenant's <c>resp&lt;n&gt;</c>.
        /// When neither exists and <paramref name="createIfMissing"/> is true (the RESP data plane passes it on the
        /// first write after <c>SELECT</c>), <c>resp&lt;n&gt;</c> is created through the create flow, which authorizes
        /// <c>Container:Create</c>. Reading or writing the selected container is authorized by the caller.
        /// </summary>
        /// <param name="context">The authenticated request with its tenant resolved.</param>
        /// <param name="index">The index the client selected.</param>
        /// <param name="createIfMissing">Create <c>resp&lt;n&gt;</c> when nothing resolves.</param>
        /// <param name="createScope">The caller's create classification, or null for the REST one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Success with the active container; <see cref="ContainerOperationResultEnum.Invalid"/> for an index
        /// out of range; <see cref="ContainerOperationResultEnum.NotFound"/> with <see cref="ContainerOperationResult.Name"/>
        /// set to <c>resp&lt;n&gt;</c> when nothing resolves and nothing was created; or the create flow's failure.
        /// Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<ContainerOperationResult> ResolveSelectAsync(RequestContext context, int index, bool createIfMissing, OperationScope? createScope = null, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId)) return ContainerOperationResult.Fail(ContainerOperationResultEnum.Invalid, 401, "TenantNotResolved", "The request has no tenant.");
            if (index < 0 || index >= _Namespace.Options.RespDatabasesPerTenant)
            {
                return ContainerOperationResult.Fail(ContainerOperationResultEnum.Invalid, 400, "IndexOutOfRange", "DB index is out of range");
            }

            FrontendContainer? container = await ResolveMappedAsync(tenantId, index, token).ConfigureAwait(false);
            string name = ContainerNameRules.RespContainerName(index, _Namespace.Options);
            if (container == null) container = await _Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            if (container != null) return Selected(container, index);

            if (!createIfMissing)
            {
                ContainerOperationResult none = ContainerOperationResult.Fail(ContainerOperationResultEnum.NotFound, 404, "ContainerNotFound", "No container is selected by this index yet.");
                none.Name = name;
                none.RespIndex = index;
                return none;
            }

            ContainerOperationResult created = await _Provisioning.CreateAsync(context, name, null, createScope, token).ConfigureAwait(false);
            if (created.IsSuccess)
            {
                created.RespIndex = index;
                return created;
            }

            if (created.Outcome == ContainerOperationResultEnum.Conflict)
            {
                // Another connection created it first.
                FrontendContainer? raced = await _Namespace.ResolveCreatedAsync(tenantId, name, token).ConfigureAwait(false);
                if (raced != null) return Selected(raced, index);
            }

            created.Name = name;
            created.RespIndex = index;
            return created;
        }

        /// <summary>
        /// Every database index of a tenant that selects an active container now, by the rule of
        /// <see cref="ResolveSelectAsync"/>: the container mapped to the index, else the one named for it. Creates
        /// nothing and checks no permission. Uses one query for the mappings, one for the names, and one for each mapping.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The containers by index. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        public async Task<SortedDictionary<int, FrontendContainer>> ListResolvedAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            int count = _Namespace.Options.RespDatabasesPerTenant;
            SortedDictionary<int, FrontendContainer> resolved = new SortedDictionary<int, FrontendContainer>();
            foreach (ContainerRespIndex mapping in await _Database.ContainerRespIndexes.ListAsync(tenantId, token).ConfigureAwait(false))
            {
                if (mapping.RespIndex < 0 || mapping.RespIndex >= count) continue;
                FrontendContainer? container = await _Database.Containers.ReadAsync(tenantId, mapping.ContainerId, token).ConfigureAwait(false);
                if (container != null && container.State == ContainerStateEnum.Active) resolved[mapping.RespIndex] = container;
            }

            Dictionary<string, int> wanted = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                if (!resolved.ContainsKey(i)) wanted[ContainerNameRules.RespContainerName(i, _Namespace.Options)] = i;
            }

            foreach (FrontendContainer container in await _Database.Containers.ReadByNamesAsync(tenantId, wanted.Keys, token).ConfigureAwait(false))
            {
                int index;
                if (container.State == ContainerStateEnum.Active && wanted.TryGetValue(container.Name, out index)) resolved[index] = container;
            }

            return resolved;
        }

        /// <summary>
        /// Map or clear a container's RESP index in the request's tenant (<c>PUT /v1.0/containers/{c}/resp-index</c>):
        /// authorize <c>Container:Update</c> on the container, then change only the tenant's mapping. Never forwarded.
        /// </summary>
        /// <param name="context">The authenticated request with its tenant resolved.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="index">Index to claim (0 to <see cref="NamespaceOptions.RespDatabasesPerTenant"/> minus 1), or
        /// null to clear.</param>
        /// <param name="scope">The caller's classification, or null for <see cref="SetIndexScope"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Success (200) with the container and index; 400 for an index out of range; 404 for a missing
        /// container; 409 when another container in the tenant holds the index. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<ContainerOperationResult> SetIndexAsync(RequestContext context, string name, int? index, OperationScope? scope = null, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId)) return ContainerOperationResult.Fail(ContainerOperationResultEnum.Invalid, 401, "TenantNotResolved", "The request has no tenant.");
            if (String.IsNullOrEmpty(name)) return ContainerOperationResult.Fail(ContainerOperationResultEnum.Invalid, 400, "InvalidName", "A container name is required.");

            FrontendContainer? container = await _Database.Containers.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false);
            AuthorizationDecision decision = await _Evaluator.AuthorizeAsync(context, scope ?? SetIndexScope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted)
            {
                bool hidden = decision.Result == AuthorizationResultEnum.NotFound;
                ContainerOperationResult denied = ContainerOperationResult.Fail(ContainerOperationResultEnum.Denied, hidden ? 404 : 403, hidden ? "NotFound" : AuthorizationFailure.DeniedCode, hidden ? "Not found." : "Access denied: " + decision.Reason);
                denied.Decision = decision;
                return denied;
            }

            if (container == null || container.State != ContainerStateEnum.Active)
            {
                ContainerOperationResult missing = ContainerOperationResult.Fail(ContainerOperationResultEnum.NotFound, 404, "ContainerNotFound", "The container does not exist.");
                missing.Name = name;
                missing.Decision = decision;
                return missing;
            }

            if (index == null)
            {
                await _Database.ContainerRespIndexes.ClearAsync(tenantId, container.Id, token).ConfigureAwait(false);
                ContainerOperationResult cleared = ContainerOperationResult.Ok(200, container, "Cleared.");
                cleared.Decision = decision;
                return cleared;
            }

            if (index.Value < 0 || index.Value >= _Namespace.Options.RespDatabasesPerTenant)
            {
                ContainerOperationResult range = ContainerOperationResult.Fail(ContainerOperationResultEnum.Invalid, 400, "IndexOutOfRange", "The index must be between 0 and " + (_Namespace.Options.RespDatabasesPerTenant - 1) + ".");
                range.Name = name;
                range.Decision = decision;
                return range;
            }

            ContainerRespIndex? mapping = await _Database.ContainerRespIndexes.AssignAsync(tenantId, container.Id, index.Value, token).ConfigureAwait(false);
            if (mapping == null)
            {
                ContainerOperationResult taken = ContainerOperationResult.Fail(ContainerOperationResultEnum.Conflict, 409, "IndexInUse", "Another container in the tenant holds that index.");
                taken.Name = name;
                taken.RespIndex = index;
                taken.Decision = decision;
                return taken;
            }

            ContainerOperationResult ok = ContainerOperationResult.Ok(200, container, "Mapped.");
            ok.RespIndex = mapping.RespIndex;
            ok.Decision = decision;
            return ok;
        }

        /// <summary>
        /// The index mapped to a container in a tenant, for responses that show <c>RespDatabaseIndex</c>.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The index, or null.</returns>
        public async Task<int?> GetIndexAsync(string tenantId, string containerId, CancellationToken token = default)
        {
            ContainerRespIndex? mapping = await _Database.ContainerRespIndexes.ReadByContainerAsync(tenantId, containerId, token).ConfigureAwait(false);
            return mapping?.RespIndex;
        }

        private async Task<FrontendContainer?> ResolveMappedAsync(string tenantId, int index, CancellationToken token)
        {
            ContainerRespIndex? mapping = await _Database.ContainerRespIndexes.ReadAsync(tenantId, index, token).ConfigureAwait(false);
            if (mapping == null) return null;
            FrontendContainer? container = await _Database.Containers.ReadAsync(tenantId, mapping.ContainerId, token).ConfigureAwait(false);
            return container != null && container.State == ContainerStateEnum.Active ? container : null;
        }

        private static ContainerOperationResult Selected(FrontendContainer container, int index)
        {
            ContainerOperationResult ok = ContainerOperationResult.Ok(200, container, "Selected.");
            ok.RespIndex = index;
            return ok;
        }
    }
}
