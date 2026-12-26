namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A frontend container (<c>containers</c>, D2): the name a tenant sees, mapped to a backend container name that is
    /// unique in PepperX and never shown to tenants.
    /// </summary>
    public class FrontendContainer
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId with the <c>wct_</c> prefix. Generated on construction. This is the
        /// <c>ResourceId</c> of resource-scoped grants.
        /// </summary>
        public string Id { get; set; } = IdGenerator.ContainerId();

        /// <summary>
        /// Owning tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Frontend name: PepperX's container naming rules, unique within the tenant.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Backend container name in PepperX, unique across the cluster. Never shown to tenants.
        /// </summary>
        public string BackendName { get; set; } = String.Empty;

        /// <summary>
        /// Principal that created or adopted the container, or null.
        /// </summary>
        public string? CreatedBy { get; set; } = null;

        /// <summary>
        /// Lifecycle state.
        /// </summary>
        public ContainerStateEnum State { get; set; } = ContainerStateEnum.Provisioning;

        /// <summary>
        /// Whether the record is in effect.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// How NFS and SMB clients may use the container. Never null.
        /// </summary>
        public ContainerFileAccess FileAccess { get; set; } = new ContainerFileAccess();

        /// <summary>
        /// Creation time (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last update time (UTC); every state change sets it.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
