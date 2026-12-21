namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// The container create and delete flows (W7.2, W7.3), reserved names (W7.6), and adoption and release (W7.7).
    /// Every data plane calls these flows for container creation and deletion (REST <c>PUT /v1.0/containers</c>, S3
    /// <c>CreateBucket</c>, WebSocket <c>ContainerCreate</c>, MCP <c>pepperx_container_create</c>, RESP first write after
    /// <c>SELECT</c>, and the matching deletes), passing its own classified <see cref="OperationScope"/>. The record is
    /// written before the node is called and finished after it answers; when a replica stops in between, the
    /// reconciler (W7.4) finishes or rolls back. Backend data is never deleted except by an explicit tenant delete.
    /// Thread-safe.
    /// </summary>
    public sealed class ContainerProvisioningService
    {
        /// <summary>
        /// The REST create classification (<c>PUT /v1.0/containers</c>, <c>Container:Create</c>), used when a caller
        /// passes no scope.
        /// </summary>
        public static OperationScope CreateScope { get; } = Classify("PUT", "/v1.0/containers", false);

        /// <summary>
        /// The REST delete classification (<c>DELETE /v1.0/containers/{container}</c>, <c>Container:Delete</c>).
        /// </summary>
        public static OperationScope DeleteScope { get; } = Classify("DELETE", "/v1.0/containers/c", false);

        /// <summary>
        /// The adoption classification (system administrators only).
        /// </summary>
        public static OperationScope AdoptScope { get; } = Classify("POST", "/v1.0/tenants/t/containers/adopt", true);

        /// <summary>
        /// The release classification (system administrators only).
        /// </summary>
        public static OperationScope ReleaseScope { get; } = Classify("POST", "/v1.0/tenants/t/containers/c/release", true);

        /// <summary>
        /// The namespace service (resolution and invalidation).
        /// </summary>
        public ContainerNamespaceService Namespace { get; }

        /// <summary>
        /// The backend client.
        /// </summary>
        public IBackendContainerClient Backend { get; }

        /// <summary>
        /// Snapshot and backup ownership (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>), or null. When set, a delete first
        /// records the owner of every snapshot and backup the node holds of the container, so the tenant keeps them.
        /// </summary>
        public OwnershipService? Ownership { get; set; } = null;

        private const string _Header = "[ContainerProvisioning] ";
        private readonly DatabaseDriverBase _Database;
        /// <summary>
        /// Error code of a protection that the caller may not set.
        /// </summary>
        public const string ProtectionNotAllowed = "ProtectionNotAllowed";

        /// <summary>
        /// Message for a policy that the tenant may not choose. It is the same whether or not the policy exists.
        /// </summary>
        public const string PolicyNotOffered = "The tenant is not offered this protection policy. Choose one from GET /v1.0/tenants/{tenantId}/protection-policies of the management API, or name none to follow the default.";

        /// <summary>
        /// Message for a container that the caller may not mark volatile.
        /// </summary>
        public const string VolatileNotAllowed = "Only a system administrator may change Volatile.";

        /// <summary>
        /// Message for a policy that the storage cannot hold now, without what is known about the storage nodes.
        /// </summary>
        public const string PolicyNotAvailable = "The storage cannot hold data under this protection policy at the moment. Choose another policy, or ask a system administrator.";

        private readonly AuthorizationEvaluator _Evaluator;
        private readonly AuditService? _Audit;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="ns">Namespace service; its driver and options are used.</param>
        /// <param name="backend">Backend client.</param>
        /// <param name="evaluator">Authorization evaluator.</param>
        /// <param name="audit">Audit service, or null to record nothing.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ContainerProvisioningService(ContainerNamespaceService ns, IBackendContainerClient backend, AuthorizationEvaluator evaluator, AuditService? audit = null, LoggingModule? logging = null)
        {
            Namespace = ns ?? throw new ArgumentNullException(nameof(ns));
            Backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _Evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
            _Database = ns.Database;
            _Audit = audit;
            _Logging = logging;
        }

        /// <summary>
        /// Create a container in the request's tenant (W7.2): validate the name, authorize <c>Container:Create</c>,
        /// reject a name the tenant already uses, insert a <c>Provisioning</c> record with a fresh backend name, create
        /// the backend container, then mark the record <c>Active</c>, or delete it on a definite failure. A backend 409
        /// on the fresh name is retried once with another name. When the node does not answer, the flow checks whether
        /// the container exists; if that is unknown too, the record stays <c>Provisioning</c> for the reconciler.
        /// </summary>
        /// <param name="context">The authenticated request with its tenant resolved.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="body">The client's create body (JSON object), or null; its name and RESP index are replaced.</param>
        /// <param name="scope">The caller's classification, or null for <see cref="CreateScope"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; on success 201 with the active container. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<ContainerOperationResult> CreateAsync(RequestContext context, string name, string? body = null, OperationScope? scope = null, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId)) return NoTenant();
            ContainerOperationResult? invalid = CheckName(name, "name");
            if (invalid != null) return invalid;

            AuthorizationDecision decision = await _Evaluator.AuthorizeAsync(context, scope ?? CreateScope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(decision, name);
            string? problem = AdminFlagPolicy.IsSystemAdministrator(context) ? null : await ProtectionProblemAsync(tenantId, body, token).ConfigureAwait(false);
            if (problem != null) return Fail(ContainerOperationResultEnum.Invalid, 403, ProtectionNotAllowed, problem, name, decision);

            return await ProvisionAsync(context, tenantId, name, body, context.Authentication.PrincipalId, decision, null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a container in the request's tenant as a clone (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN13): the same flow as
        /// <see cref="CreateAsync"/> (name rules, <c>Container:Create</c>, a <c>Provisioning</c> record with a fresh backend
        /// name, activation or removal), except that the node creates the container itself when <paramref name="create"/>
        /// asks it to clone into the backend name it is given. The caller authorizes the source first.
        /// </summary>
        /// <param name="context">The authenticated request with its tenant resolved.</param>
        /// <param name="name">Frontend name of the new container.</param>
        /// <param name="create">Asks the node to create the clone under a backend name, and returns its answer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; on success the node's status (201 or 202) with the active container and the node's answer
        /// in <see cref="ContainerOperationResult.Backend"/>. When the caller waited and the copy failed (the node answers 409
        /// <c>CloneFailed</c>), a failure whose container is active, because it exists with a partial copy. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="create"/> is null.</exception>
        public async Task<ContainerOperationResult> CloneAsync(RequestContext context, string name, Func<string, CancellationToken, Task<BackendResult>> create, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(create);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId)) return NoTenant();
            ContainerOperationResult? invalid = CheckName(name, "name");
            if (invalid != null) return invalid;

            AuthorizationDecision decision = await _Evaluator.AuthorizeAsync(context, CreateScope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(decision, name);
            return await ProvisionAsync(context, tenantId, name, null, context.Authentication.PrincipalId, decision, create, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a container in a tenant on Warden's own behalf (the first-run example container): the same flow as
        /// <see cref="CreateAsync"/> without a request, so without an authorization decision. The record has no
        /// <see cref="FrontendContainer.CreatedBy"/>, and the audit records are system events (no principal).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; on success 201 with the active container. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        public async Task<ContainerOperationResult> CreateAsSystemAsync(string tenantId, string name, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ContainerOperationResult? invalid = CheckName(name, "name");
            if (invalid != null) return invalid;
            return await ProvisionAsync(null, tenantId, name, null, null, null, null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Delete a container in the request's tenant (W7.3): authorize <c>Container:Delete</c> on the container, mark
        /// it <c>Deleting</c> (it stops resolving at once), delete the backend container, then delete the record. When
        /// the node refuses (for example 409 because the container is not empty and <paramref name="force"/> is false),
        /// the container goes back to <c>Active</c>. When the node does not answer, the flow checks whether the backend
        /// container still exists; if that is unknown, the record stays <c>Deleting</c> for the reconciler.
        /// </summary>
        /// <param name="context">The authenticated request with its tenant resolved.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="force">Delete the container's objects too.</param>
        /// <param name="scope">The caller's classification, or null for <see cref="DeleteScope"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; on success 204. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<ContainerOperationResult> DeleteAsync(RequestContext context, string name, bool force = false, OperationScope? scope = null, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId)) return NoTenant();
            if (String.IsNullOrEmpty(name)) return Fail(ContainerOperationResultEnum.Invalid, 400, "InvalidName", "A container name is required.", name, null);

            FrontendContainer? container = await _Database.Containers.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false);
            AuthorizationDecision decision = await _Evaluator.AuthorizeAsync(context, scope ?? DeleteScope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(decision, name);
            if (container == null) return Missing(name, decision);
            if (container.State == ContainerStateEnum.Provisioning) return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerBusy", "The container is still being created.", name, decision);
            if (container.State == ContainerStateEnum.Active)
            {
                if (!await _Database.Containers.TransitionAsync(tenantId, container.Id, ContainerStateEnum.Active, ContainerStateEnum.Deleting, token).ConfigureAwait(false))
                {
                    FrontendContainer? now = await _Database.Containers.ReadAsync(tenantId, container.Id, token).ConfigureAwait(false);
                    if (now == null) return Missing(name, decision);
                    if (now.State != ContainerStateEnum.Deleting) return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerBusy", "The container changed during the delete.", name, decision);
                }

                container.State = ContainerStateEnum.Deleting;
            }

            await Namespace.InvalidateAsync(container, token).ConfigureAwait(false);
            OwnershipService? ownership = Ownership;
            if (ownership != null) await ownership.RetireAsync(container, token).ConfigureAwait(false);
            BackendResult answer = await Backend.DeleteAsync(container.BackendName, force, token).ConfigureAwait(false);
            BackendOutcomeEnum gone = answer.Outcome;
            if (gone == BackendOutcomeEnum.Unavailable)
            {
                BackendResult exists = await Backend.ExistsAsync(container.BackendName, token).ConfigureAwait(false);
                if (exists.Outcome == BackendOutcomeEnum.NotFound) gone = BackendOutcomeEnum.Success;
                else if (exists.Outcome == BackendOutcomeEnum.Success) gone = BackendOutcomeEnum.Rejected;
            }

            if (gone == BackendOutcomeEnum.Success || gone == BackendOutcomeEnum.NotFound)
            {
                await _Database.Containers.DeleteInStateAsync(tenantId, container.Id, ContainerStateEnum.Deleting, token).ConfigureAwait(false);
                await Namespace.InvalidateAsync(container, token).ConfigureAwait(false);
                await AuditAsync(AuditEventTypeEnum.ContainerDeleted, context, container, 204, "container " + container.Name + " deleted", token).ConfigureAwait(false);
                ContainerOperationResult ok = ContainerOperationResult.Ok(204, null, "Deleted.");
                ok.Name = name;
                ok.Decision = decision;
                ok.Backend = answer;
                return ok;
            }

            if (gone == BackendOutcomeEnum.Unavailable)
            {
                ContainerOperationResult pending = Fail(ContainerOperationResultEnum.BackendUnavailable, 503, "BackendUnavailable", "The node did not answer; the delete will be finished or rolled back shortly.", name, decision);
                pending.Container = container;
                pending.Backend = answer;
                return pending;
            }

            await _Database.Containers.TransitionAsync(tenantId, container.Id, ContainerStateEnum.Deleting, ContainerStateEnum.Active, token).ConfigureAwait(false);
            container.State = ContainerStateEnum.Active;
            await Namespace.InvalidateAsync(container, token).ConfigureAwait(false);
            bool unavailable = answer.Outcome == BackendOutcomeEnum.Unavailable;
            ContainerOperationResult refused = Fail(
                unavailable ? ContainerOperationResultEnum.BackendUnavailable : ContainerOperationResultEnum.BackendRejected,
                unavailable ? 503 : (answer.StatusCode > 0 ? answer.StatusCode : 502),
                unavailable ? "BackendUnavailable" : (answer.Outcome == BackendOutcomeEnum.Conflict ? "NotEmpty" : "BackendRejected"),
                unavailable ? "The node did not answer; the container was kept." : "The node did not delete the container.",
                name,
                decision);
            refused.Container = container;
            refused.Backend = answer;
            return refused;
        }

        /// <summary>
        /// Adopt an existing backend container into a tenant under a frontend name (W7.7, system administrators only):
        /// for containers created before Warden, through the plain stacks. The backend name must not carry the backend
        /// prefix (Warden's own containers are never adopted) and neither name may be reserved. Audited.
        /// </summary>
        /// <param name="context">The authenticated request of a system administrator.</param>
        /// <param name="tenantId">Target tenant.</param>
        /// <param name="backendName">Existing backend container name.</param>
        /// <param name="name">Frontend name in the tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; on success 201 with the active container. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<ContainerOperationResult> AdoptAsync(RequestContext context, string tenantId, string backendName, string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuthorizationDecision decision = await _Evaluator.AuthorizeAsync(context, AdoptScope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(decision, name);
            if (String.IsNullOrEmpty(tenantId) || await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false) == null)
            {
                return Fail(ContainerOperationResultEnum.NotFound, 404, "TenantNotFound", "The tenant does not exist.", name, decision);
            }

            ContainerOperationResult? invalid = CheckName(name, "name") ?? CheckName(backendName, "backend name");
            if (invalid != null) return invalid;
            if (ContainerNameRules.HasBackendPrefix(backendName, Namespace.Options))
            {
                return Fail(ContainerOperationResultEnum.Reserved, 400, "ReservedName", "Containers named with the backend prefix belong to Warden and cannot be adopted.", name, decision);
            }

            if (await _Database.Containers.ReadByBackendNameAsync(backendName, token).ConfigureAwait(false) != null)
            {
                return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerMapped", "The backend container is already mapped.", name, decision);
            }

            BackendResult exists = await Backend.ExistsAsync(backendName, token).ConfigureAwait(false);
            if (exists.Outcome == BackendOutcomeEnum.NotFound) return Fail(ContainerOperationResultEnum.NotFound, 404, "BackendContainerNotFound", "The backend container does not exist.", name, decision);
            if (exists.Outcome != BackendOutcomeEnum.Success) return Fail(ContainerOperationResultEnum.BackendUnavailable, 503, "BackendUnavailable", "The node did not answer.", name, decision);

            FrontendContainer record = new FrontendContainer();
            record.TenantId = tenantId;
            record.Name = name;
            record.BackendName = backendName;
            record.CreatedBy = context.Authentication.PrincipalId;
            record.State = ContainerStateEnum.Active;
            FrontendContainer? created = await _Database.Containers.CreateAsync(record, token).ConfigureAwait(false);
            if (created == null) return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerExists", "The tenant already has a container with that name, or the backend container is mapped.", name, decision);

            await Namespace.InvalidateAsync(created, token).ConfigureAwait(false);
            await AuditAsync(AuditEventTypeEnum.ContainerAdopted, context, created, 201, "existing container adopted as " + created.Name, token).ConfigureAwait(false);
            ContainerOperationResult ok = ContainerOperationResult.Ok(201, created, "Adopted.");
            ok.Decision = decision;
            return ok;
        }

        /// <summary>
        /// Release a container from its tenant without deleting the backend container (W7.7, system administrators
        /// only). The record and its RESP index mapping are deleted; the backend container and its data stay in
        /// PepperX (a released <c>wx-</c> container becomes an orphan finding). Audited.
        /// </summary>
        /// <param name="context">The authenticated request of a system administrator.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="containerId">Frontend container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; on success 200 with the released record. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<ContainerOperationResult> ReleaseAsync(RequestContext context, string tenantId, string containerId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuthorizationDecision decision = await _Evaluator.AuthorizeAsync(context, ReleaseScope, containerId, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(decision, null);
            if (String.IsNullOrEmpty(tenantId) || String.IsNullOrEmpty(containerId)) return Missing(null, decision);
            FrontendContainer? container = await _Database.Containers.ReadAsync(tenantId, containerId, token).ConfigureAwait(false);
            if (container == null) return Missing(null, decision);
            if (container.State != ContainerStateEnum.Active) return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerBusy", "The container is being created or deleted.", container.Name, decision);
            if (!await _Database.Containers.DeleteInStateAsync(tenantId, containerId, ContainerStateEnum.Active, token).ConfigureAwait(false))
            {
                return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerBusy", "The container changed during the release.", container.Name, decision);
            }

            await Namespace.InvalidateAsync(container, token).ConfigureAwait(false);
            await AuditAsync(AuditEventTypeEnum.ContainerReleased, context, container, 200, "container " + container.Name + " released; backend data kept", token).ConfigureAwait(false);
            ContainerOperationResult ok = ContainerOperationResult.Ok(200, container, "Released.");
            ok.Decision = decision;
            return ok;
        }

        /// <summary>
        /// Check a frontend or backend name: PepperX's naming rules (400 <c>InvalidName</c>) and the reserved names
        /// (400 <c>ReservedName</c>, W7.6).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="what">What the name is, for the message.</param>
        /// <returns>A failure, or null when the name may be used.</returns>
        public ContainerOperationResult? CheckName(string? name, string what)
        {
            if (!ContainerNameRules.IsValidName(name))
            {
                return Fail(ContainerOperationResultEnum.Invalid, 400, "InvalidName", "The " + what + " must be 3 to 63 lowercase letters, digits, or hyphens, starting and ending with a letter or digit.", name, null);
            }

            if (ContainerNameRules.IsReserved(name, Namespace.Options))
            {
                return Fail(ContainerOperationResultEnum.Reserved, 400, "ReservedName", "The " + what + " is reserved.", name, null);
            }

            return null;
        }

        private async Task<ContainerOperationResult> ProvisionAsync(RequestContext? context, string tenantId, string name, string? body, string? createdBy, AuthorizationDecision? decision, Func<string, CancellationToken, Task<BackendResult>>? create, CancellationToken token)
        {
            FrontendContainer? existing = await _Database.Containers.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false);
            if (existing != null) return Exists(name, decision);

            FrontendContainer record = new FrontendContainer();
            record.TenantId = tenantId;
            record.Name = name;
            record.CreatedBy = createdBy;
            record.State = ContainerStateEnum.Provisioning;
            FrontendContainer? created = null;
            for (int i = 0; i < 2 && created == null; i++)
            {
                record.BackendName = ContainerNameRules.NewBackendName(Namespace.Options.BackendPrefix);
                created = await _Database.Containers.CreateAsync(record, token).ConfigureAwait(false);
                if (created == null && await _Database.Containers.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false) != null) return Exists(name, decision);
            }

            if (created == null)
            {
                return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerExists", "The container could not be reserved.", name, decision);
            }

            for (int attempt = 0; ; attempt++)
            {
                BackendResult answer = create != null
                    ? await create(created.BackendName, token).ConfigureAwait(false)
                    : await Backend.CreateAsync(created.BackendName, body, token).ConfigureAwait(false);
                if (answer.Outcome == BackendOutcomeEnum.Success)
                {
                    return await ActivateAsync(context, created, answer, decision, token).ConfigureAwait(false);
                }

                if (create != null && IsFailedClone(answer))
                {
                    // The caller waited for the copy and it failed: the container exists on the node with a partial copy. It
                    // stays the tenant's, so the tenant can read its clone record and delete it, as the node's answer says.
                    ContainerOperationResult partial = await ActivateAsync(context, created, answer, decision, token).ConfigureAwait(false);
                    if (!partial.IsSuccess) return partial;
                    ContainerOperationResult copyFailed = Fail(ContainerOperationResultEnum.BackendRejected, answer.StatusCode, "CloneFailed", "The copy failed; the container holds part of the snapshot.", name, decision);
                    copyFailed.Container = partial.Container;
                    copyFailed.Backend = answer;
                    return copyFailed;
                }

                if (answer.Outcome == BackendOutcomeEnum.Conflict && attempt == 0 && !CannotProtect(answer) && create == null)
                {
                    string fresh = ContainerNameRules.NewBackendName(Namespace.Options.BackendPrefix);
                    if (await _Database.Containers.ChangeBackendNameAsync(tenantId, created.Id, fresh, token).ConfigureAwait(false))
                    {
                        _Logging?.Warn(_Header + "backend name collision for " + created.Id + ", retrying with a new name");
                        created.BackendName = fresh;
                        continue;
                    }
                }

                if (answer.Outcome == BackendOutcomeEnum.Unavailable)
                {
                    BackendResult exists = await Backend.ExistsAsync(created.BackendName, token).ConfigureAwait(false);
                    if (exists.Outcome == BackendOutcomeEnum.Success) return await ActivateAsync(context, created, answer, decision, token).ConfigureAwait(false);
                    if (exists.Outcome == BackendOutcomeEnum.Unavailable)
                    {
                        await AuditAsync(AuditEventTypeEnum.ContainerProvisionFailed, context, created, 503, "container " + created.Name + " left provisioning for reconciliation: the node did not answer", token).ConfigureAwait(false);
                        ContainerOperationResult pending = Fail(ContainerOperationResultEnum.BackendUnavailable, 503, "BackendUnavailable", "The node did not answer; the container will be finished or rolled back shortly.", name, decision);
                        pending.Container = created;
                        pending.Backend = answer;
                        return pending;
                    }
                }

                await _Database.Containers.DeleteInStateAsync(tenantId, created.Id, ContainerStateEnum.Provisioning, token).ConfigureAwait(false);
                // A clone's refusal (no such snapshot, snapshots not kept in this mode) is the node's own answer.
                bool relayed = answer.Outcome == BackendOutcomeEnum.Rejected || CannotProtect(answer) || (create != null && answer.Outcome != BackendOutcomeEnum.Unavailable && answer.StatusCode > 0);
                int status = relayed ? answer.StatusCode : (answer.Outcome == BackendOutcomeEnum.Unavailable ? 503 : 502);
                await AuditAsync(AuditEventTypeEnum.ContainerProvisionFailed, context, created, status, "container " + created.Name + " not created: the node answered " + answer, token).ConfigureAwait(false);
                if (CannotProtect(answer) && (context == null || !AdminFlagPolicy.IsSystemAdministrator(context)))
                    return Fail(ContainerOperationResultEnum.BackendRejected, status, "PolicyUnsatisfiable", PolicyNotAvailable, name, decision);
                ContainerOperationResult failed = Fail(
                    answer.Outcome == BackendOutcomeEnum.Unavailable ? ContainerOperationResultEnum.BackendUnavailable : ContainerOperationResultEnum.BackendRejected,
                    status,
                    answer.Outcome == BackendOutcomeEnum.Unavailable ? "BackendUnavailable" : "BackendRejected",
                    "The node did not create the container.",
                    name,
                    decision);
                failed.Backend = answer;
                return failed;
            }
        }

        private async Task<ContainerOperationResult> ActivateAsync(RequestContext? context, FrontendContainer created, BackendResult answer, AuthorizationDecision? decision, CancellationToken token)
        {
            bool moved = await _Database.Containers.TransitionAsync(created.TenantId, created.Id, ContainerStateEnum.Provisioning, ContainerStateEnum.Active, token).ConfigureAwait(false);
            FrontendContainer? now = await _Database.Containers.ReadAsync(created.TenantId, created.Id, token).ConfigureAwait(false);
            if (now == null || now.State != ContainerStateEnum.Active || !String.Equals(now.BackendName, created.BackendName, StringComparison.Ordinal))
            {
                _Logging?.Warn(_Header + "container " + created.Id + " changed while it was being created (moved " + moved + ")");
                ContainerOperationResult lost = Fail(ContainerOperationResultEnum.BackendUnavailable, 503, "BackendUnavailable", "The container record changed while it was being created; retry.", created.Name, decision);
                lost.Backend = answer;
                return lost;
            }

            await Namespace.InvalidateAsync(now, token).ConfigureAwait(false);
            await AuditAsync(AuditEventTypeEnum.ContainerProvisioned, context, now, 201, "container " + now.Name + " created", token).ConfigureAwait(false);
            int status = answer.IsSuccess && (answer.StatusCode == 201 || answer.StatusCode == 202) ? answer.StatusCode : 201;
            ContainerOperationResult ok = ContainerOperationResult.Ok(status, now, "Created.");
            ok.Decision = decision;
            ok.Backend = answer;
            return ok;
        }

        private async Task AuditAsync(AuditEventTypeEnum eventType, RequestContext? context, FrontendContainer container, int statusCode, string description, CancellationToken token)
        {
            if (_Audit == null) return;

            // Without a request the event is Warden's own (the first-run example container): a system record.
            AuditRecord record = context != null
                ? AuditRecordFactory.FromContext(eventType, context)
                : AuditRecordFactory.System(eventType, container.TenantId, null);
            record.TenantId = container.TenantId;
            record.ResourceId = container.Id;
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Container);
            record.StatusCode = statusCode;
            record.StatusDescription = description;
            await _Audit.RecordAsync(record, token).ConfigureAwait(false);
        }

        private static OperationScope Classify(string method, string path, bool management)
        {
            OperationScope scope = management
                ? OperationScopeMap.ClassifyManagement(method, path, out _)
                : OperationScopeMap.ClassifyRest(method, path, out _);
            if (!scope.IsMapped) throw new InvalidOperationException("The operation scope map has no entry for " + method + " " + path + ".");
            return scope;
        }

        private async Task<string?> ProtectionProblemAsync(string tenantId, string? body, CancellationToken token)
        {
            if (String.IsNullOrEmpty(body)) return null;
            using (JsonDocument document = JsonDocument.Parse(body))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) return null;

                // PepperX reads names without regard to case, so every spelling and repetition counts.
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Null) continue;
                    if (String.Equals(property.Name, "Volatile", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind != JsonValueKind.False) return VolatileNotAllowed;
                    if (!String.Equals(property.Name, "ProtectionPolicyId", StringComparison.OrdinalIgnoreCase)) continue;
                    string? policyId = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText();
                    if (!String.IsNullOrEmpty(policyId) && !await ProtectionPublicationService.IsPublishedAsync(_Database, tenantId, policyId, token).ConfigureAwait(false)) return PolicyNotOffered;
                }

                return null;
            }
        }

        private static bool CannotProtect(BackendResult answer)
        {
            return answer.Outcome == BackendOutcomeEnum.Conflict && answer.Body != null && answer.Body.Contains("\"PolicyUnsatisfiable\"", StringComparison.Ordinal);
        }

        private static bool IsFailedClone(BackendResult answer)
        {
            if (answer.Outcome != BackendOutcomeEnum.Conflict || String.IsNullOrEmpty(answer.Body)) return false;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(answer.Body))
                {
                    return document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("Error", out JsonElement error)
                        && error.ValueKind == JsonValueKind.String
                        && String.Equals(error.GetString(), "CloneFailed", StringComparison.Ordinal);
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static ContainerOperationResult NoTenant()
        {
            return ContainerOperationResult.Fail(ContainerOperationResultEnum.Invalid, 401, "TenantNotResolved", "The request has no tenant.");
        }

        private static ContainerOperationResult Denied(AuthorizationDecision decision, string? name)
        {
            bool hidden = decision.Result == AuthorizationResultEnum.NotFound;
            return Fail(ContainerOperationResultEnum.Denied, hidden ? 404 : 403, hidden ? "NotFound" : AuthorizationFailure.DeniedCode, hidden ? "Not found." : "Access denied: " + decision.Reason, name, decision);
        }

        private static ContainerOperationResult Exists(string name, AuthorizationDecision? decision)
        {
            return Fail(ContainerOperationResultEnum.Conflict, 409, "ContainerExists", "The tenant already has a container with that name.", name, decision);
        }

        private static ContainerOperationResult Missing(string? name, AuthorizationDecision decision)
        {
            return Fail(ContainerOperationResultEnum.NotFound, 404, "ContainerNotFound", "The container does not exist.", name, decision);
        }

        private static ContainerOperationResult Fail(ContainerOperationResultEnum outcome, int statusCode, string error, string message, string? name, AuthorizationDecision? decision)
        {
            ContainerOperationResult result = ContainerOperationResult.Fail(outcome, statusCode, error, message);
            result.Name = name;
            result.Decision = decision;
            return result;
        }
    }
}
