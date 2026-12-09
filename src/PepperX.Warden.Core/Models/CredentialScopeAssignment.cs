namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A scope grant on a credential: a role, or direct resource types and operations, at a scope (<c>credentialscopeassignments</c>).
    /// </summary>
    public class CredentialScopeAssignment
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.CredentialScopeAssignmentId();

        /// <summary>
        /// Owning tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Credential.
        /// </summary>
        public string CredentialId { get; set; } = String.Empty;

        /// <summary>
        /// Role by ID, or null.
        /// </summary>
        public string? RoleId { get; set; } = null;

        /// <summary>
        /// Role by name, or null.
        /// </summary>
        public string? RoleName { get; set; } = null;

        /// <summary>
        /// Tenant or resource scope.
        /// </summary>
        public ResourceScopeEnum ResourceScope { get; set; } = ResourceScopeEnum.Tenant;

        /// <summary>
        /// The resource for a resource-scoped grant, or null.
        /// </summary>
        public string? ResourceId { get; set; } = null;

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

        /// <summary>
        /// Direct operations granted (with <see cref="ResourceTypes"/>), for a grant without a role. Never null.
        /// </summary>
        public List<OperationTypeEnum> OperationTypes
        {
            get
            {
                return _OperationTypes;
            }
            set
            {
                _OperationTypes = value ?? new List<OperationTypeEnum>();
            }
        }

        /// <summary>
        /// Direct resource types granted, for a grant without a role. Never null.
        /// </summary>
        public List<ResourceTypeEnum> ResourceTypes
        {
            get
            {
                return _ResourceTypes;
            }
            set
            {
                _ResourceTypes = value ?? new List<ResourceTypeEnum>();
            }
        }

        private List<OperationTypeEnum> _OperationTypes = new List<OperationTypeEnum>();
        private List<ResourceTypeEnum> _ResourceTypes = new List<ResourceTypeEnum>();
    }
}
