namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A tenant's roles (<c>/v1.0/tenants/{tenantGuid}/roles</c>). The list holds the tenant's own roles; the built-in
    /// roles (<c>TenantAdmin</c>, <c>ContainerAdmin</c>, <c>Editor</c>, <c>Viewer</c>, <c>Auditor</c>, and others) come
    /// from <see cref="BuiltInAsync"/> and can be cloned. Thread-safe.
    /// </summary>
    public sealed class WardenRoleCollection : WardenCollection<WardenRole, WardenRoleRequest>
    {
        #region Constructors-and-Factories

        internal WardenRoleCollection(WardenTransport transport, string tenantPath)
            : base(transport, tenantPath + "/roles")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The built-in roles.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The built-in roles.</returns>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<List<WardenRole>> BuiltInAsync(CancellationToken token = default)
        {
            return Transport.SendAsync<List<WardenRole>>(HttpMethod.Get, Path + "/builtin", null, token);
        }

        /// <summary>
        /// Clone a role (built-in or the tenant's own) with its permissions into a new tenant role.
        /// </summary>
        /// <param name="roleId">Role to clone.</param>
        /// <param name="request">The new role's name and description.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new role.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenRole> CloneAsync(string roleId, WardenRoleRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<WardenRole>(HttpMethod.Post, ItemPath(roleId) + "/clone", request, token);
        }

        #endregion
    }
}
