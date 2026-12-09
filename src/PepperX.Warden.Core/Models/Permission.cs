namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A permission: resource types and operations it permits or denies (<c>permissions</c>).
    /// </summary>
    public class Permission
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.PermissionId();

        /// <summary>
        /// Owning tenant, or null for a built-in record.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Permission name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Permit or deny.
        /// </summary>
        public PermissionTypeEnum PermissionType { get; set; } = PermissionTypeEnum.Permit;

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
        /// Resource types covered; <c>All</c> is the wildcard. Never null.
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

        /// <summary>
        /// Operations covered; <c>All</c> is the wildcard. Never null.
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

        private List<ResourceTypeEnum> _ResourceTypes = new List<ResourceTypeEnum>();
        private List<OperationTypeEnum> _OperationTypes = new List<OperationTypeEnum>();
    }
}
