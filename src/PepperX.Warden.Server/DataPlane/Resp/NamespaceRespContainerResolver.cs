namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// The RESP data plane's view of the container namespace (W12.4 over W7.1, W7.2, W7.5). <c>SELECT n</c> resolves
    /// through <see cref="RespIndexService.ResolveSelectAsync"/> (the container mapped to <c>n</c>, else the tenant's
    /// <c>resp&lt;n&gt;</c>); <c>PEPPERX.SELECT name</c> resolves the tenant's active container of that name. When
    /// nothing resolves and the principal may create containers, the container is created through
    /// <see cref="ContainerProvisioningService.CreateAsync"/> (W7.2, which authorizes <c>Container:Create</c> again and
    /// audits), the way PepperX creates <c>resp&lt;n&gt;</c> and selected names on first use (P1). The RESP handler
    /// selects at <c>SELECT</c> time (it sends <c>PEPPERX.SELECT &lt;backend&gt;</c> at once), so creation happens
    /// when the container is selected rather than on the first write after it.
    /// <para>
    /// Whether the principal may create is checked first with an evaluator that has no audit sink, so a read-only
    /// principal's <c>SELECT</c> of an unused index (and the implicit <c>SELECT 0</c> at authentication) is not
    /// recorded as a denied create. The caller's <see cref="RequestContext"/> is never modified: the services run on a
    /// copy, because <see cref="AuthorizationEvaluator.AuthorizeAsync"/> fills the context it is given.
    /// </para>
    /// Thread-safe.
    /// </summary>
    public sealed class NamespaceRespContainerResolver : IRespContainerResolver
    {
        /// <summary>
        /// Snapshot and backup ownership (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>), or null: lets
        /// <see cref="FindSnapshotContainerAsync"/> find a container the tenant deleted.
        /// </summary>
        public OwnershipService? Ownership { get; set; } = null;

        private readonly ContainerNamespaceService _Namespace;
        private readonly ContainerProvisioningService _Provisioning;
        private readonly RespIndexService _Indexes;
        private readonly AuthorizationEvaluator _Quiet;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="provisioning">The create flow; its namespace service is used for resolution.</param>
        /// <param name="indexes">Per-tenant RESP database indexes.</param>
        /// <param name="authorization">The authorization evaluator; its permission resolver is shared by the quiet
        /// may-create check.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public NamespaceRespContainerResolver(ContainerProvisioningService provisioning, RespIndexService indexes, AuthorizationEvaluator authorization)
        {
            _Provisioning = provisioning ?? throw new ArgumentNullException(nameof(provisioning));
            _Indexes = indexes ?? throw new ArgumentNullException(nameof(indexes));
            ArgumentNullException.ThrowIfNull(authorization);
            _Namespace = provisioning.Namespace;
            _Quiet = new AuthorizationEvaluator(authorization.Resolver);
        }

        /// <inheritdoc />
        public async Task<RespContainerTarget?> ResolveIndexAsync(RequestContext context, int index, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (String.IsNullOrEmpty(context.TenantId)) return null;
            ContainerOperationResult found = await _Indexes.ResolveSelectAsync(Copy(context), index, false, null, token).ConfigureAwait(false);
            if (found.IsSuccess) return ToTarget(found.Container);
            if (found.Outcome != ContainerOperationResultEnum.NotFound) return null;
            if (!await MayCreateAsync(context, token).ConfigureAwait(false)) return null;

            ContainerOperationResult created = await _Indexes.ResolveSelectAsync(Copy(context), index, true, null, token).ConfigureAwait(false);
            return created.IsSuccess ? ToTarget(created.Container) : null;
        }

        /// <inheritdoc />
        public async Task<RespContainerTarget?> ResolveNameAsync(RequestContext context, string name, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId)) return null;
            if (!ContainerNameRules.IsValidName(name) || ContainerNameRules.IsReserved(name, _Namespace.Options)) return null;

            FrontendContainer? container = await _Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            if (container != null) return ToTarget(container);
            if (!await MayCreateAsync(context, token).ConfigureAwait(false)) return null;

            ContainerOperationResult created = await _Provisioning.CreateAsync(Copy(context), name, null, null, token).ConfigureAwait(false);
            if (created.IsSuccess) return ToTarget(created.Container);
            if (created.Outcome == ContainerOperationResultEnum.Conflict)
            {
                // Another connection created it first.
                FrontendContainer? raced = await _Namespace.ResolveCreatedAsync(tenantId, name, token).ConfigureAwait(false);
                if (raced != null) return ToTarget(raced);
            }

            return null;
        }

        /// <inheritdoc />
        public async Task<RespContainerTarget?> FindSnapshotContainerAsync(RequestContext context, string name, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId) || String.IsNullOrEmpty(name)) return null;
            FrontendContainer? container = await _Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            if (container == null && Ownership != null)
            {
                // No live container has the name, so every record that names it is of a deleted one.
                container = await Ownership.FindRetiredAsync(tenantId, name, Array.Empty<FrontendContainer>(), token).ConfigureAwait(false);
            }

            return ToTarget(container);
        }

        /// <inheritdoc />
        public async Task<SortedDictionary<int, RespContainerTarget>> ListIndexesAsync(RequestContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            SortedDictionary<int, RespContainerTarget> targets = new SortedDictionary<int, RespContainerTarget>();
            if (String.IsNullOrEmpty(context.TenantId)) return targets;
            foreach (KeyValuePair<int, FrontendContainer> entry in await _Indexes.ListResolvedAsync(context.TenantId, token).ConfigureAwait(false))
            {
                RespContainerTarget? target = ToTarget(entry.Value);
                if (target != null) targets[entry.Key] = target;
            }

            return targets;
        }

        private async Task<bool> MayCreateAsync(RequestContext context, CancellationToken token)
        {
            AuthorizationDecision decision = await _Quiet.AuthorizeAsync(Copy(context), ContainerProvisioningService.CreateScope, null, token).ConfigureAwait(false);
            return decision.IsPermitted;
        }

        private static RequestContext Copy(RequestContext context)
        {
            RequestContext copy = new RequestContext();
            copy.RequestId = context.RequestId;
            copy.CorrelationId = context.CorrelationId;
            copy.TraceId = context.TraceId;
            copy.Protocol = context.Protocol;
            copy.Method = context.Method;
            copy.RawUrl = context.RawUrl;
            copy.SourceIp = context.SourceIp;
            copy.UserAgent = context.UserAgent;
            copy.TenantId = context.TenantId;
            copy.ReceivedUtc = context.ReceivedUtc;
            copy.Authentication = context.Authentication;
            return copy;
        }

        private static RespContainerTarget? ToTarget(FrontendContainer? container)
        {
            if (container == null || String.IsNullOrEmpty(container.Name) || String.IsNullOrEmpty(container.BackendName)) return null;
            return new RespContainerTarget(container.Name, container.BackendName, container.Id);
        }
    }
}
