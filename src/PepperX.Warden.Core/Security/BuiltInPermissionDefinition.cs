namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// One permission of a built-in role, as code defines it (W5.2). Immutable and thread-safe.
    /// </summary>
    public sealed class BuiltInPermissionDefinition
    {
        /// <summary>
        /// Name. Never null.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Permit or deny.
        /// </summary>
        public PermissionTypeEnum PermissionType { get; }

        /// <summary>
        /// Resource types. Never null or empty.
        /// </summary>
        public IReadOnlyList<ResourceTypeEnum> ResourceTypes { get; }

        /// <summary>
        /// Operations. Never null or empty.
        /// </summary>
        public IReadOnlyList<OperationTypeEnum> OperationTypes { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="permissionType">Permit or deny.</param>
        /// <param name="resourceTypes">Resource types; at least one.</param>
        /// <param name="operationTypes">Operations; at least one.</param>
        /// <exception cref="ArgumentException">A value is null or empty.</exception>
        public BuiltInPermissionDefinition(string name, PermissionTypeEnum permissionType, IReadOnlyList<ResourceTypeEnum> resourceTypes, IReadOnlyList<OperationTypeEnum> operationTypes)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            if (resourceTypes == null || resourceTypes.Count == 0) throw new ArgumentException("At least one resource type is required.", nameof(resourceTypes));
            if (operationTypes == null || operationTypes.Count == 0) throw new ArgumentException("At least one operation is required.", nameof(operationTypes));
            Name = name;
            PermissionType = permissionType;
            ResourceTypes = new List<ResourceTypeEnum>(resourceTypes);
            OperationTypes = new List<OperationTypeEnum>(operationTypes);
        }
    }
}
