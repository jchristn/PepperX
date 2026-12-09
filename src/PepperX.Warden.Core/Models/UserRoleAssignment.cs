namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A role assignment binding a user to a role at a scope (<c>userroleassignments</c>).
    /// </summary>
    public class UserRoleAssignment
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.UserRoleAssignmentId();

        /// <summary>
        /// Owning tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// User.
        /// </summary>
        public string UserId { get; set; } = String.Empty;

        /// <summary>
        /// Role by ID, or null when <see cref="RoleName"/> is used.
        /// </summary>
        public string? RoleId { get; set; } = null;

        /// <summary>
        /// Role by name (the fallback for built-ins), or null.
        /// </summary>
        public string? RoleName { get; set; } = null;

        /// <summary>
        /// Tenant or resource scope.
        /// </summary>
        public ResourceScopeEnum ResourceScope { get; set; } = ResourceScopeEnum.Tenant;

        /// <summary>
        /// The resource for a resource-scoped assignment, or null.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Whether a tenant-scoped assignment also covers resources inside the tenant.
        /// </summary>
        public bool InheritsToChildren { get; set; } = true;

        /// <summary>
        /// Protected records cannot be deleted or renamed.
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is in effect.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// Creation time (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last update time (UTC).
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
