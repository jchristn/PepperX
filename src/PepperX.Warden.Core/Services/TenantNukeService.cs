namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// The tenant nuke (decided by the user, 2026-12-09): deletes everything a tenant owns, its backend containers and
    /// their data in PepperX included, then the tenant. Order:
    /// <list type="number">
    /// <item>Refuse a protected tenant (no override exists).</item>
    /// <item>Disable the tenant and revoke its sessions, so nothing can use it while the nuke runs.</item>
    /// <item>Delete every backend container with its objects (<c>force</c>), marking each record <c>Deleting</c> first
    /// and removing it once the node confirms. A container the node will not delete stays, with its state.</item>
    /// <item>If any container remains, stop: the tenant stays disabled, its identity records and history stay, one
    /// <see cref="AuditEventTypeEnum.TenantNukeIncomplete"/> system event is recorded, and the result lists what
    /// remains. Calling the nuke again resumes from there; a container left <c>Deleting</c> whose backend is already gone
    /// is also finished by the reconciler.</item>
    /// <item>Otherwise remove the RESP index mappings, backup and snapshot ownership, MCP sessions, nonces, request history, and the
    /// tenant's audit records, then the tenant with its users, credentials, sessions, roles, permissions, maps,
    /// assignments, and credential scopes (one transaction), and record one
    /// <see cref="AuditEventTypeEnum.TenantNuked"/> event at system level (no tenant), so it outlives the tenant.</item>
    /// </list>
    /// Resumable: every step skips what is already gone, so an incomplete nuke finishes when run again. A nuke of a
    /// tenant that no longer exists (a repeat after completion) finds nothing and the route answers 404. The caller
    /// checks who may nuke (system administrators only) and the confirmation. Thread-safe; two concurrent nukes of one tenant each finish or report what remains.
    /// </summary>
    public sealed class TenantNukeService
    {
        /// <summary>
        /// Removes the tenant's scripts and function libraries from the nodes, or null when Warden serves no RESP.
        /// </summary>
        public IScriptScopeCleaner? Scripts { get; set; } = null;

        private const string _Header = "[TenantNuke] ";
        private readonly DatabaseDriverBase _Database;
        private readonly IBackendContainerClient _Backend;
        private readonly ContainerNamespaceService? _Namespace;
        private readonly AuditService? _Audit;
        private readonly AuthzVersionMonitor? _Versions;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="backend">Backend container client (deletes with data).</param>
        /// <param name="ns">Namespace service whose caches are invalidated, or null.</param>
        /// <param name="audit">Audit service, or null to record nothing.</param>
        /// <param name="versions">Authorization version monitor to publish the change (W5.8), or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public TenantNukeService(DatabaseDriverBase database, IBackendContainerClient backend, ContainerNamespaceService? ns = null, AuditService? audit = null, AuthzVersionMonitor? versions = null, LoggingModule? logging = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _Namespace = ns;
            _Audit = audit;
            _Versions = versions;
            _Logging = logging;
        }

        /// <summary>
        /// Nuke a tenant.
        /// </summary>
        /// <param name="caller">The authorized request (a system administrator), recorded on the audit event.</param>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was removed and, when <see cref="TenantNukeResult.Completed"/> is false, what remains. Never
        /// null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="caller"/> is null.</exception>
        /// <exception cref="IdentityRuleException">The tenant does not exist (<see cref="IdentityRuleEnum.NotFound"/>) or
        /// is protected (<see cref="IdentityRuleEnum.Protected"/>), or the caller is not a system administrator
        /// (<see cref="IdentityRuleEnum.Forbidden"/>).</exception>
        public async Task<TenantNukeResult> NukeAsync(RequestContext caller, string tenantId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(caller);
            if (!AdminFlagPolicy.IsSystemAdministrator(caller)) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "Only a system administrator may nuke a tenant.");
            Tenant tenant = IdentityRules.Found(String.IsNullOrEmpty(tenantId) ? null : await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false), "Tenant");
            if (tenant.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected tenant cannot be nuked.");

            TenantNukeResult result = new TenantNukeResult();
            result.TenantId = tenant.Id;
            result.TenantName = tenant.Name;

            // Also when it is disabled already: a failed DELETE that disabled it must see that it may not enable it again.
            tenant.Active = false;
            await _Database.Tenants.UpdateAsync(tenant, token).ConfigureAwait(false);

            await _Database.Sessions.RevokeByTenantAsync(tenant.Id, "Tenant nuked", token).ConfigureAwait(false);
            await NotifyAsync(tenant.Id, token).ConfigureAwait(false);
            long disabledAt = Stopwatch.GetTimestamp();

            // Counted first: deleting a container mapping cascades to its RESP index.
            result.RespIndexesDeleted = (await _Database.ContainerRespIndexes.ListAsync(tenant.Id, token).ConfigureAwait(false)).Count;
            List<FrontendContainer> containers = await ListContainersAsync(tenant.Id, token).ConfigureAwait(false);
            foreach (FrontendContainer container in containers)
            {
                token.ThrowIfCancellationRequested();
                NukeRemainingContainer? left = await DeleteContainerAsync(container, token).ConfigureAwait(false);
                if (left == null) result.ContainersDeleted++;
                else result.RemainingContainers.Add(left);
            }

            // After the sessions are gone, so that nothing is loaded again.
            bool scriptsRemain = false;
            IScriptScopeCleaner? scripts = Scripts;
            if (scripts != null)
            {
                result.ScriptFailures = await scripts.RemoveAsync(tenant.Id, Stopwatch.GetElapsedTime(disabledAt), token).ConfigureAwait(false);
                scriptsRemain = result.ScriptFailures.Count > 0 && scripts.IsRequired;
                if (result.ScriptFailures.Count > 0) _Logging?.Warn(_Header + "tenant " + tenant.Id + " scripts not removed: " + String.Join("; ", result.ScriptFailures));
            }

            if (result.RemainingContainers.Count > 0 || scriptsRemain)
            {
                result.Completed = false;
                result.AuditRecordId = await RecordAsync(AuditEventTypeEnum.TenantNukeIncomplete, caller, result, 503, token).ConfigureAwait(false);
                _Logging?.Warn(_Header + "tenant " + tenant.Id + " not finished: " + result.RemainingContainers.Count + " container(s) remain" + (scriptsRemain ? ", and scripts" : String.Empty));
                return result;
            }

            await _Database.Tenants.PurgeAuxiliaryAsync(tenant.Id, token).ConfigureAwait(false);

            EnumerationQuery one = new EnumerationQuery { MaxResults = 1 };
            result.UsersDeleted = (await _Database.Users.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.CredentialsDeleted = (await _Database.Credentials.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.SessionsDeleted = (await _Database.Sessions.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.RolesDeleted = (await _Database.Roles.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.PermissionsDeleted = (await _Database.Permissions.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.RolePermissionMapsDeleted = (await _Database.RolePermissionMaps.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.UserRoleAssignmentsDeleted = (await _Database.UserRoleAssignments.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.UserRoleMapsDeleted = (await _Database.UserRoleMaps.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;
            result.CredentialScopeAssignmentsDeleted = (await _Database.CredentialScopeAssignments.EnumerateAsync(tenant.Id, one, token).ConfigureAwait(false)).TotalRecords;

            result.RequestHistoryDeleted = await _Database.RequestHistory.DeleteManyAsync(tenant.Id, null, token).ConfigureAwait(false);
            if (_Audit != null) await _Audit.FlushAsync(token).ConfigureAwait(false);
            result.AuditRecordsDeleted = await _Database.AuditRecords.DeleteManyAsync(tenant.Id, null, token).ConfigureAwait(false);
            await _Database.Tenants.DeleteAsync(tenant.Id, token).ConfigureAwait(false);

            // Events written in the background while the nuke ran (sign-in, bypass) can land after the purge above.
            if (_Audit != null) await _Audit.FlushAsync(token).ConfigureAwait(false);
            result.AuditRecordsDeleted += await _Database.AuditRecords.DeleteManyAsync(tenant.Id, null, token).ConfigureAwait(false);
            result.Completed = true;
            result.AuditRecordId = await RecordAsync(AuditEventTypeEnum.TenantNuked, caller, result, 200, token).ConfigureAwait(false);
            await NotifyAsync(tenant.Id, token).ConfigureAwait(false);
            _Logging?.Info(_Header + "tenant " + tenant.Id + " nuked: " + Describe(result));
            return result;
        }

        /// <summary>
        /// Summarize a result for logs and the audit record. Never contains a secret.
        /// </summary>
        /// <param name="result">Result.</param>
        /// <returns>The text. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
        public static string Describe(TenantNukeResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            string text = "tenant " + result.TenantId + " (" + result.TenantName + ")"
                + (result.Completed ? " nuked" : " nuke incomplete")
                + ": containers " + Count(result.ContainersDeleted)
                + ", remaining containers " + Count(result.RemainingContainers.Count)
                + (result.ScriptFailures.Count > 0 ? ", nodes that kept scripts " + Count(result.ScriptFailures.Count) : String.Empty)
                + ", resp indexes " + Count(result.RespIndexesDeleted)
                + ", users " + Count(result.UsersDeleted)
                + ", credentials " + Count(result.CredentialsDeleted)
                + ", sessions " + Count(result.SessionsDeleted)
                + ", roles " + Count(result.RolesDeleted)
                + ", permissions " + Count(result.PermissionsDeleted)
                + ", role permission maps " + Count(result.RolePermissionMapsDeleted)
                + ", role assignments " + Count(result.UserRoleAssignmentsDeleted)
                + ", role maps " + Count(result.UserRoleMapsDeleted)
                + ", credential scopes " + Count(result.CredentialScopeAssignmentsDeleted)
                + ", request history " + Count(result.RequestHistoryDeleted)
                + ", audit records " + Count(result.AuditRecordsDeleted);
            return text;
        }

        private async Task<List<FrontendContainer>> ListContainersAsync(string tenantId, CancellationToken token)
        {
            List<FrontendContainer> all = new List<FrontendContainer>();
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000, Ordering = EnumerationOrderEnum.CreatedAscending };
            while (true)
            {
                EnumerationResult<FrontendContainer> page = await _Database.Containers.EnumerateAsync(tenantId, query, token).ConfigureAwait(false);
                all.AddRange(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                query.ContinuationToken = page.ContinuationToken;
            }

            return all;
        }

        private async Task<NukeRemainingContainer?> DeleteContainerAsync(FrontendContainer container, CancellationToken token)
        {
            ContainerStateEnum state = container.State;
            if (state == ContainerStateEnum.Active)
            {
                if (await _Database.Containers.TransitionAsync(container.TenantId, container.Id, state, ContainerStateEnum.Deleting, token).ConfigureAwait(false))
                {
                    state = ContainerStateEnum.Deleting;
                }
                else
                {
                    FrontendContainer? now = await _Database.Containers.ReadAsync(container.TenantId, container.Id, token).ConfigureAwait(false);
                    if (now == null) return null;
                    state = now.State;
                }
            }

            container.State = state;
            if (_Namespace != null) await _Namespace.InvalidateAsync(container, token).ConfigureAwait(false);

            BackendResult answer = await _Backend.DeleteAsync(container.BackendName, true, token).ConfigureAwait(false);
            BackendOutcomeEnum gone = answer.Outcome;
            if (gone == BackendOutcomeEnum.Unavailable)
            {
                BackendResult exists = await _Backend.ExistsAsync(container.BackendName, token).ConfigureAwait(false);
                if (exists.Outcome == BackendOutcomeEnum.NotFound) gone = BackendOutcomeEnum.NotFound;
            }

            if (gone != BackendOutcomeEnum.Success && gone != BackendOutcomeEnum.NotFound)
            {
                NukeRemainingContainer left = new NukeRemainingContainer();
                left.ContainerId = container.Id;
                left.Name = container.Name;
                left.BackendName = container.BackendName;
                left.State = state.ToString();
                left.Reason = "the node answered " + answer;
                return left;
            }

            await _Database.ContainerRespIndexes.ClearAsync(container.TenantId, container.Id, token).ConfigureAwait(false);
            await _Database.Containers.DeleteAsync(container.TenantId, container.Id, token).ConfigureAwait(false);
            if (_Namespace != null) await _Namespace.InvalidateAsync(container, token).ConfigureAwait(false);
            return null;
        }

        private async Task<string?> RecordAsync(AuditEventTypeEnum eventType, RequestContext caller, TenantNukeResult result, int statusCode, CancellationToken token)
        {
            if (_Audit == null) return null;
            AuditRecord record = AuditRecordFactory.FromContext(eventType, caller);
            record.TenantId = null;
            record.ResourceId = result.TenantId;
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Tenant);
            record.StatusCode = statusCode;
            record.StatusDescription = Describe(result);
            bool stored = await _Audit.RecordAsync(record, token).ConfigureAwait(false);
            return stored ? record.Id : null;
        }

        private async Task NotifyAsync(string tenantId, CancellationToken token)
        {
            if (_Versions == null) return;
            try
            {
                await _Versions.NotifyWriteAsync(tenantId, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "authorization version publish failed: " + ex.Message);
            }
        }

        private static string Count(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
