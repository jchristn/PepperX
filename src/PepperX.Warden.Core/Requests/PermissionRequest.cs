namespace PepperX.Warden.Core.Requests
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/permissions</c> (create) and <c>PUT .../permissions/{permissionGuid}</c>
    /// (update). On update a null field keeps its value.
    /// </summary>
    public class PermissionRequest
    {
        /// <summary>
        /// Name; required on create.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Permit or deny; null keeps it (Permit on create).
        /// </summary>
        public PermissionTypeEnum? PermissionType { get; set; } = null;

        /// <summary>
        /// Resource types; required on create.
        /// </summary>
        public List<ResourceTypeEnum>? ResourceTypes { get; set; } = null;

        /// <summary>
        /// Operations; required on create.
        /// </summary>
        public List<OperationTypeEnum>? OperationTypes { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
