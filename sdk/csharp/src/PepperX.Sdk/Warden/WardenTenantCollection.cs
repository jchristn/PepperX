namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Tenants (<c>/v1.0/tenants</c>), for system administrators. Deleting a tenant that still has containers is refused
    /// with 409 <c>TenantHasContainers</c>; <see cref="NukeAsync"/> deletes the tenant and everything it owns. Thread-safe.
    /// </summary>
    public sealed class WardenTenantCollection : WardenCollection<WardenTenant, WardenTenantRequest>
    {
        #region Constructors-and-Factories

        internal WardenTenantCollection(WardenTransport transport)
            : base(transport, "/v1.0/tenants")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Nuke a tenant: delete it and everything it owns (backend containers and their data, container and RESP index
        /// mappings, users, credentials, sessions, roles, permissions, assignments, request history, and audit records).
        /// One system audit record survives. System administrators only. Idempotent and resumable: when a backend container
        /// cannot be deleted the tenant stays (disabled) and a <see cref="WardenException"/> with code
        /// <c>TenantNukeIncomplete</c> carries the partial result (<see cref="WardenException.TenantNukeResult"/>); run it again.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="confirm">The confirmation: the tenant ID again. It is required and is not filled in for you.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was deleted.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request: 400 <c>ConfirmationRequired</c> when the confirmation does not
        /// match, 403 for a caller that is not a system administrator, 404 for a missing tenant, 409 <c>Protected</c> for a protected tenant,
        /// 503 <c>TenantNukeIncomplete</c>.</exception>
        public Task<WardenTenantNukeResult> NukeAsync(string tenantId, string confirm, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(confirm)) throw new ArgumentNullException(nameof(confirm));
            List<KeyValuePair<string, string>> parameters = new List<KeyValuePair<string, string>>();
            Add(parameters, "confirm", confirm);
            return Transport.SendAsync<WardenTenantNukeResult>(HttpMethod.Delete, ItemPath(tenantId) + "/nuke" + WardenTransport.Query(parameters), null, token);
        }

        #endregion
    }
}
