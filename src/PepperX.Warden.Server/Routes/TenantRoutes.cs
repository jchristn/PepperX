namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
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
    /// Tenants (W15.2): the list, create, and delete are for system administrators; read is for tenant members and
    /// update for tenant administrators (the operation scope map decides). Deleting a tenant that still has containers is
    /// refused with 409 <c>TenantHasContainers</c> (decided by the user, 2026-12-09); the tenant nuke
    /// (<c>DELETE /v1.0/tenants/{tenantGuid}/nuke</c>, system administrators only, with a confirmation) removes the
    /// containers and everything else. Thread-safe.
    /// </summary>
    public sealed class TenantRoutes
    {
        /// <summary>
        /// Error code for a tenant delete refused because containers remain.
        /// </summary>
        public const string HasContainersCode = "TenantHasContainers";

        /// <summary>
        /// Error code for a nuke that could not delete every backend container.
        /// </summary>
        public const string NukeIncompleteCode = "TenantNukeIncomplete";

        /// <summary>
        /// The error code when a tenant is not deleted because a node still holds its scripts or function libraries.
        /// </summary>
        public const string ScriptsRemainCode = "TenantScriptsRemain";

        private const string _Tag = "Tenants";
        private readonly ManagementApi _Api;
        private readonly TenantService _Tenants;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public TenantRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
            _Tenants = new TenantService(api.Database);
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            _Api.Delete(server, "/v1.0/tenants/{tenantGuid}/nuke", r => _Api.HandleAsync(r, c => NukeAsync(c, r)), o => ManagementOpenApi.Tenant(o)
                .WithTag(_Tag)
                .WithDescription("System administrators only. Delete the tenant and everything it owns: backend containers and their data in PepperX, container and RESP index mappings, users, credentials, sessions, roles, permissions, assignments, credential scopes, request history, and audit records. Confirm with ?confirm=<tenantGuid> or a body {\"confirm\": \"<tenantGuid>\"}. Protected tenants are refused. Resumable, not idempotent: when a backend container cannot be deleted, or with scripting enabled a node keeps the tenant's scripts, the tenant stays (disabled) and the 503 body's details list what remains; run it again to finish. Once a nuke has completed the tenant is gone, so repeating it answers 404. One system audit record with the counts survives.")
                .WithParameter(OpenApiParameterMetadata.Query("confirm", "The tenant ID, echoed", false, null))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef(nameof(TenantNukeRequest)), "Confirmation", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("Nuked", OpenApiSchemaMetadata.CreateRef(nameof(TenantNukeResult))))
                .WithResponse(400, OpenApiResponseMetadata.Json("Missing or wrong confirmation", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema)))
                .WithResponse(403, OpenApiResponseMetadata.Json("Not a system administrator", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema)))
                .WithResponse(404, OpenApiResponseMetadata.Json("No such tenant", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema)))
                .WithResponse(409, OpenApiResponseMetadata.Json("Protected tenant", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema)))
                .WithResponse(503, OpenApiResponseMetadata.Json("Incomplete; details is the TenantNukeResult", OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema))));

            _Api.Collection(server, "/v1.0/tenants", "tenantGuid", _Tag, nameof(Tenant), nameof(TenantRequest),
                async (c, r, q) => await _Tenants.EnumerateAsync(q, r.CancellationToken).ConfigureAwait(false),
                CreateAsync,
                async (c, r, id) => await _Tenants.ReadAsync(id, r.CancellationToken).ConfigureAwait(false),
                UpdateAsync,
                DeleteAsync,
                writeNotes: "Tenant names are unique ignoring case: a name another tenant has is 409 Conflict, on create and on rename.");
        }

        private async Task<object> CreateAsync(RequestContext context, ApiRequest request)
        {
            TenantRequest body = ManagementApi.ReadBody<TenantRequest>(request);
            Tenant tenant = new Tenant();
            tenant.Name = body.Name ?? String.Empty;
            tenant.AccountId = String.IsNullOrEmpty(body.AccountId) ? null : body.AccountId;
            tenant.ParentId = String.IsNullOrEmpty(body.ParentId) ? null : body.ParentId;
            tenant.Region = body.Region;
            tenant.RestBaseDomain = body.RestBaseDomain;
            tenant.S3BaseDomain = body.S3BaseDomain;
            tenant.Active = body.Active ?? true;
            Tenant created = await _Tenants.CreateAsync(tenant, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(created.Id, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.TenantCreated, context, created.Id, ResourceTypeEnum.Tenant, created.Id, "tenant " + created.Name + " created", 201, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateAsync(RequestContext context, ApiRequest request, string id)
        {
            TenantRequest body = ManagementApi.ReadBody<TenantRequest>(request);
            Tenant existing = await _Tenants.ReadAsync(id, request.CancellationToken).ConfigureAwait(false);
            bool system = AdminFlagPolicy.IsSystemAdministrator(context);
            if (!system && body.Active != null && body.Active.Value != existing.Active) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "Only a system administrator may enable or disable a tenant.");
            if (!system && body.AccountId != null && !String.Equals(body.AccountId, existing.AccountId ?? String.Empty, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Forbidden, "Only a system administrator may move a tenant to another account.");
            if (existing.IsProtected && body.Active == false) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected tenant cannot be disabled.");
            if (body.Name != null) existing.Name = body.Name;
            if (body.Region != null) existing.Region = body.Region.Length == 0 ? null : body.Region;
            if (body.RestBaseDomain != null) existing.RestBaseDomain = body.RestBaseDomain;
            if (body.S3BaseDomain != null) existing.S3BaseDomain = body.S3BaseDomain;
            if (body.Active != null) existing.Active = body.Active.Value;
            Tenant updated = await _Tenants.UpdateAsync(existing, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(id, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.TenantUpdated, context, id, ResourceTypeEnum.Tenant, id, "tenant " + updated.Name + " updated", 200, request.CancellationToken).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteAsync(RequestContext context, ApiRequest request, string id)
        {
            Tenant existing = await _Tenants.ReadAsync(id, request.CancellationToken).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected tenant cannot be deleted.");
            EnumerationQuery one = new EnumerationQuery();
            one.MaxResults = 1;
            long containers = (await _Api.Database.Containers.EnumerateAsync(id, one, request.CancellationToken).ConfigureAwait(false)).TotalRecords;
            if (containers > 0)
            {
                Dictionary<string, object> details = new Dictionary<string, object>();
                details["containerCount"] = containers;
                throw new ManagementException(409, HasContainersCode, "The tenant still has " + containers + " container(s). Delete or release them first, or nuke the tenant.", details);
            }

            bool wasActive = existing.Active;
            DateTime? disabledAt = null;
            IScriptScopeCleaner? scripts = _Api.Scripts;
            if (scripts != null)
            {
                // Disabled first, so that no replica lets the tenant load anything after the removal.
                if (scripts.IsRequired && wasActive) disabledAt = await DisableAsync(existing, request.CancellationToken).ConfigureAwait(false);
                List<string> failures;
                try
                {
                    failures = await scripts.RemoveAsync(id, TimeSpan.Zero, request.CancellationToken).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await EnableAsync(id, disabledAt).ConfigureAwait(false);
                    throw;
                }

                if (failures.Count > 0 && scripts.IsRequired)
                {
                    await EnableAsync(id, disabledAt).ConfigureAwait(false);
                    throw new ManagementException(503, ScriptsRemainCode, "The tenant was not deleted: its scripts and functions could not be removed from " + failures.Count + " node(s). Delete it again.", failures);
                }

                foreach (string failure in failures) _Api.Logging?.Warn("[TenantRoutes] scripts of deleted tenant " + id + " may remain: " + failure);
            }

            await _Api.Database.Tenants.PurgeAuxiliaryAsync(id, request.CancellationToken).ConfigureAwait(false);
            await _Tenants.DeleteAsync(id, request.CancellationToken).ConfigureAwait(false);
            await _Api.NotifyAsync(id, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(AuditEventTypeEnum.TenantDeleted, context, null, ResourceTypeEnum.Tenant, id, "tenant " + existing.Name + " deleted", 204, request.CancellationToken).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<DateTime?> DisableAsync(Tenant tenant, CancellationToken token)
        {
            tenant.Active = false;
            Tenant? disabled = await _Api.Database.Tenants.UpdateAsync(tenant, token).ConfigureAwait(false);
            await _Api.NotifyAsync(tenant.Id, token).ConfigureAwait(false);
            return disabled?.LastUpdateUtc;
        }

        private async Task EnableAsync(string id, DateTime? disabledAt)
        {
            // Whoever changed the tenant since (a nuke, an administrator) decides about it now.
            if (disabledAt == null) return;
            Tenant? tenant = await _Api.Database.Tenants.ReadAsync(id, CancellationToken.None).ConfigureAwait(false);
            if (tenant == null || tenant.Active || tenant.LastUpdateUtc != disabledAt.Value) return;
            tenant.Active = true;
            await _Api.Database.Tenants.UpdateAsync(tenant, CancellationToken.None).ConfigureAwait(false);
            await _Api.NotifyAsync(id, CancellationToken.None).ConfigureAwait(false);
        }

        private async Task<object> NukeAsync(RequestContext context, ApiRequest request)
        {
            string id = ManagementApi.Tenant(request);
            string? confirm = QueryParameters.Text(request, "confirm");
            if (String.IsNullOrEmpty(confirm)) confirm = ManagementApi.ReadBody<TenantNukeRequest>(request).Confirm;
            if (!String.Equals(confirm, id, StringComparison.Ordinal))
            {
                throw new ManagementException(400, "ConfirmationRequired", "Confirm the nuke by passing the tenant ID as ?confirm=" + id + " or in the body as {\"confirm\": \"" + id + "\"}.");
            }

            TenantNukeService? nuke = _Api.TenantNuke;
            if (nuke == null) throw new ManagementException(503, "BackendUnavailable", "The container services are not available, so the tenant's containers cannot be deleted.");
            TenantNukeResult result = await nuke.NukeAsync(context, id, request.CancellationToken).ConfigureAwait(false);
            if (!result.Completed)
            {
                throw new ManagementException(503, NukeIncompleteCode, result.RemainingContainers.Count + " backend container(s) could not be deleted, and " + result.ScriptFailures.Count + " node(s) may still hold the tenant's scripts. The tenant is disabled and kept; run the nuke again.", result);
            }

            // The tenant is gone: record this request's history at system level so no row points at it.
            context.TenantId = null;
            return result;
        }
    }
}
