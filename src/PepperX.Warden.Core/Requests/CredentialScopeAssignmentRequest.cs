namespace PepperX.Warden.Core.Requests
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/credentialscopeassignments</c> (create) and <c>PUT .../{assignmentGuid}</c>
    /// (update: scope, resource, and the active flag; null keeps a value). A grant names a role, or direct resource types
    /// and operations, not both.
    /// </summary>
    public class CredentialScopeAssignmentRequest
    {
        /// <summary>
        /// Credential; required on create.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Role by ID.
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
        /// Direct resource types (with <see cref="OperationTypes"/>) for a grant without a role.
        /// </summary>
        public List<ResourceTypeEnum>? ResourceTypes { get; set; } = null;

        /// <summary>
        /// Direct operations for a grant without a role.
        /// </summary>
        public List<OperationTypeEnum>? OperationTypes { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
