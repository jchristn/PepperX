namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One effective grant as <c>GET /v1.0/whoami</c> and <c>GET /v1.0/token/details</c> report it, for the dashboard.
    /// </summary>
    public class PermissionSummary
    {
        /// <summary>
        /// Permission name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// <c>Permit</c> or <c>Deny</c>.
        /// </summary>
        public string Type { get; set; } = String.Empty;

        /// <summary>
        /// Resource types.
        /// </summary>
        public List<string> ResourceTypes { get; set; } = new List<string>();

        /// <summary>
        /// Operation types.
        /// </summary>
        public List<string> OperationTypes { get; set; } = new List<string>();

        /// <summary>
        /// Scope (tenant-wide or one resource).
        /// </summary>
        public string Scope { get; set; } = String.Empty;

        /// <summary>
        /// Resource ID for a resource-scoped grant, or null.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Role that grants it, or null for a direct grant.
        /// </summary>
        public string? Role { get; set; } = null;
    }
}
