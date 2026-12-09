namespace PepperX.Warden.Core.Requests
{
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/userroleassignments</c> (create) and <c>PUT .../{assignmentGuid}</c>
    /// (update: scope, resource, inheritance, and the active flag; null keeps a value).
    /// </summary>
    public class UserRoleAssignmentRequest
    {
        /// <summary>
        /// User; required on create.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Role by ID; this or <see cref="RoleName"/> is required on create.
        /// </summary>
        public string? RoleId { get; set; } = null;

        /// <summary>
        /// Role by name.
        /// </summary>
        public string? RoleName { get; set; } = null;

        /// <summary>
        /// Tenant or resource scope; null keeps it (Tenant on create).
        /// </summary>
        public ResourceScopeEnum? ResourceScope { get; set; } = null;

        /// <summary>
        /// Resource (container) ID for resource scope.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Whether the grant covers child resources; null keeps it (true on create).
        /// </summary>
        public bool? InheritsToChildren { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
