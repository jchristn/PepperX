namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// Which tenant owns a node snapshot or backup, and the container it was taken of (S10 in
    /// <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>). The node keeps snapshots and backups after their container is deleted, and
    /// finds them by the container's backend name; this record is how Warden still knows the tenant, the frontend name,
    /// and the container ID once the container's own record is gone.
    /// </summary>
    public class OwnershipRecord
    {
        /// <summary>
        /// Identifier, a PrettyId with the <c>own_</c> prefix. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.OwnershipId();

        /// <summary>
        /// Snapshot or backup.
        /// </summary>
        public OwnershipKindEnum Kind { get; set; } = OwnershipKindEnum.Snapshot;

        /// <summary>
        /// The node's ID of the snapshot (<c>snp_</c>) or backup (<c>bkp_</c>).
        /// </summary>
        public string ResourceId { get; set; } = String.Empty;

        /// <summary>
        /// Owning tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Frontend container ID (<c>wct_</c>) of the container it was taken of, or null when unknown.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// The container's frontend name in the tenant, or null when unknown.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// The container's backend name on the node, or null when unknown.
        /// </summary>
        public string? BackendName { get; set; } = null;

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
        /// The container this record names, as a frontend container record (Active), or null when the record names none.
        /// </summary>
        /// <returns>The container, or null.</returns>
        public FrontendContainer? ToContainer()
        {
            if (String.IsNullOrEmpty(ContainerId) || String.IsNullOrEmpty(ContainerName) || String.IsNullOrEmpty(BackendName)) return null;
            FrontendContainer container = new FrontendContainer();
            container.Id = ContainerId;
            container.TenantId = TenantId;
            container.Name = ContainerName;
            container.BackendName = BackendName;
            container.State = ContainerStateEnum.Active;
            container.CreatedUtc = CreatedUtc;
            container.LastUpdateUtc = LastUpdateUtc;
            return container;
        }
    }
}
