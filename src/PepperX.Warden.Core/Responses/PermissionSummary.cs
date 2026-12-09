namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Security;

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
        /// <c>permit</c> or <c>deny</c>.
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

        /// <summary>
        /// Summarize an effective grant, with every enum value camelCase like the rest of Warden's JSON.
        /// </summary>
        /// <param name="grant">Grant.</param>
        /// <returns>The summary. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="grant"/> is null.</exception>
        public static PermissionSummary From(EffectiveGrant grant)
        {
            ArgumentNullException.ThrowIfNull(grant);
            PermissionSummary summary = new PermissionSummary();
            summary.Name = grant.PermissionName;
            summary.Type = EnumText.Of(grant.PermissionType);
            foreach (ResourceTypeEnum r in grant.ResourceTypes) summary.ResourceTypes.Add(EnumText.Of(r));
            foreach (OperationTypeEnum o in grant.OperationTypes) summary.OperationTypes.Add(EnumText.Of(o));
            summary.Scope = EnumText.Of(grant.ResourceScope);
            summary.ResourceId = grant.ResourceId;
            summary.Role = grant.RoleName;
            return summary;
        }
    }
}
