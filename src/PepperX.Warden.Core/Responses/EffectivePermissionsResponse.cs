namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A principal's computed effective permissions (<c>AUTHENTICATION.md</c>, Effective Permissions Inspection), in the
    /// shape of the <c>whoami</c> summary so the dashboard renders both the same way.
    /// </summary>
    public class EffectivePermissionsResponse
    {
        /// <summary>
        /// Tenant ID. Never null.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// <c>User</c> or <c>Credential</c>. Never null.
        /// </summary>
        public string PrincipalType { get; set; } = String.Empty;

        /// <summary>
        /// Principal ID. Never null.
        /// </summary>
        public string PrincipalId { get; set; } = String.Empty;

        /// <summary>
        /// True when the principal bypasses RBAC in this tenant (a user with <c>IsAdmin</c> or <c>IsTenantAdmin</c>), or
        /// holds every operation on every resource type.
        /// </summary>
        public bool FullAccess { get; set; } = false;

        /// <summary>
        /// The bypass that applies (<c>IsAdmin</c> or <c>IsTenantAdmin</c>), or null. A credential never has one.
        /// </summary>
        public string? Bypass { get; set; } = null;

        /// <summary>
        /// Names of the roles that contribute grants. Never null.
        /// </summary>
        public List<string> Roles { get; set; } = new List<string>();

        /// <summary>
        /// Each effective grant. Never null.
        /// </summary>
        public List<PermissionSummary> Permissions { get; set; } = new List<PermissionSummary>();
    }
}
