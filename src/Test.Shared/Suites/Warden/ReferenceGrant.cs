namespace Test.Shared.Suites.Warden
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// One grant as the reference authorizer sees it: written by the test from the requirements, never read from
    /// Warden's resolver.
    /// </summary>
    public sealed class ReferenceGrant
    {
        /// <summary>
        /// True for a deny.
        /// </summary>
        public bool Deny { get; set; } = false;

        /// <summary>
        /// Resource types (may hold <see cref="ResourceTypeEnum.All"/>).
        /// </summary>
        public HashSet<ResourceTypeEnum> Types { get; set; } = new HashSet<ResourceTypeEnum>();

        /// <summary>
        /// Operations (may hold <see cref="OperationTypeEnum.All"/> or <see cref="OperationTypeEnum.Write"/>).
        /// </summary>
        public HashSet<OperationTypeEnum> Operations { get; set; } = new HashSet<OperationTypeEnum>();

        /// <summary>
        /// True for a resource-scoped grant.
        /// </summary>
        public bool ResourceScoped { get; set; } = false;

        /// <summary>
        /// The resource of a resource-scoped grant.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Whether a tenant-scoped grant covers individual resources.
        /// </summary>
        public bool Inherits { get; set; } = true;
    }
}
