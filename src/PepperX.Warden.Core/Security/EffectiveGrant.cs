namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// One expanded grant (<c>AUTHENTICATION.md</c>, Effective Permissions Resolution step 5): a permission's resource
    /// types, operations, and type, at the scope of the assignment that brought it in. Immutable and thread-safe.
    /// </summary>
    public sealed class EffectiveGrant
    {
        /// <summary>
        /// The permission's ID, or the credential grant's ID for a direct grant, or <c>fallback</c>. Never null.
        /// </summary>
        public string PermissionId { get; }

        /// <summary>
        /// The permission's name. Never null.
        /// </summary>
        public string PermissionName { get; }

        /// <summary>
        /// Permit or deny.
        /// </summary>
        public PermissionTypeEnum PermissionType { get; }

        /// <summary>
        /// Resource types, possibly <see cref="ResourceTypeEnum.All"/>. Never null.
        /// </summary>
        public IReadOnlyList<ResourceTypeEnum> ResourceTypes { get; }

        /// <summary>
        /// Operations, possibly <see cref="OperationTypeEnum.All"/> or <see cref="OperationTypeEnum.Write"/>. Never null.
        /// </summary>
        public IReadOnlyList<OperationTypeEnum> OperationTypes { get; }

        /// <summary>
        /// Scope of the assignment.
        /// </summary>
        public ResourceScopeEnum ResourceScope { get; }

        /// <summary>
        /// Resource ID for a resource-scoped grant, otherwise null.
        /// </summary>
        public string? ResourceId { get; }

        /// <summary>
        /// Whether a tenant-scoped grant also covers operations on individual resources.
        /// </summary>
        public bool InheritsToChildren { get; }

        /// <summary>
        /// Where the grant came from.
        /// </summary>
        public GrantSourceEnum Source { get; }

        /// <summary>
        /// The role that carried the permission, or null for a direct grant.
        /// </summary>
        public string? RoleId { get; }

        /// <summary>
        /// The role's name, or null for a direct grant.
        /// </summary>
        public string? RoleName { get; }

        /// <summary>
        /// The assignment, map, or credential grant that brought the permission in, or null for the fallback.
        /// </summary>
        public string? AssignmentId { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="permissionId">Permission ID.</param>
        /// <param name="permissionName">Permission name.</param>
        /// <param name="permissionType">Permit or deny.</param>
        /// <param name="resourceTypes">Resource types.</param>
        /// <param name="operationTypes">Operations.</param>
        /// <param name="resourceScope">Scope.</param>
        /// <param name="resourceId">Resource ID when resource-scoped.</param>
        /// <param name="inheritsToChildren">Tenant grant covers individual resources.</param>
        /// <param name="source">Source.</param>
        /// <param name="roleId">Role ID, or null.</param>
        /// <param name="roleName">Role name, or null.</param>
        /// <param name="assignmentId">Assignment ID, or null.</param>
        /// <exception cref="ArgumentException"><paramref name="permissionId"/> is null or empty.</exception>
        /// <exception cref="ArgumentNullException">A list is null.</exception>
        public EffectiveGrant(string permissionId, string? permissionName, PermissionTypeEnum permissionType, IEnumerable<ResourceTypeEnum> resourceTypes, IEnumerable<OperationTypeEnum> operationTypes, ResourceScopeEnum resourceScope, string? resourceId, bool inheritsToChildren, GrantSourceEnum source, string? roleId, string? roleName, string? assignmentId)
        {
            ArgumentException.ThrowIfNullOrEmpty(permissionId);
            ArgumentNullException.ThrowIfNull(resourceTypes);
            ArgumentNullException.ThrowIfNull(operationTypes);
            PermissionId = permissionId;
            PermissionName = permissionName ?? String.Empty;
            PermissionType = permissionType;
            ResourceTypes = new List<ResourceTypeEnum>(resourceTypes);
            OperationTypes = new List<OperationTypeEnum>(operationTypes);
            ResourceScope = resourceScope;
            ResourceId = resourceScope == ResourceScopeEnum.Resource ? resourceId : null;
            InheritsToChildren = inheritsToChildren;
            Source = source;
            RoleId = roleId;
            RoleName = roleName;
            AssignmentId = assignmentId;
        }

        /// <summary>
        /// Whether the grant names a resource type (directly or through <see cref="ResourceTypeEnum.All"/>).
        /// </summary>
        /// <param name="resourceType">Resource type.</param>
        /// <returns>True when covered.</returns>
        public bool CoversResourceType(ResourceTypeEnum resourceType)
        {
            foreach (ResourceTypeEnum r in ResourceTypes)
            {
                if (r == ResourceTypeEnum.All || r == resourceType) return true;
            }

            return false;
        }

        /// <summary>
        /// Whether the grant's scope covers a target: a resource-scoped grant covers only its own resource; a
        /// tenant-scoped grant covers tenant-level operations, and individual resources only when it inherits.
        /// </summary>
        /// <param name="resourceId">Target resource ID, or null for a tenant-level operation.</param>
        /// <returns>True when covered.</returns>
        public bool CoversResource(string? resourceId)
        {
            if (ResourceScope == ResourceScopeEnum.Resource) return resourceId != null && String.Equals(ResourceId, resourceId, StringComparison.Ordinal);
            return resourceId == null || InheritsToChildren;
        }
    }
}
