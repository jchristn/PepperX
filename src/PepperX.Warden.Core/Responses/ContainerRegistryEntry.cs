namespace PepperX.Warden.Core.Responses
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A tenant's container as the management registry routes return it: the frontend record plus its RESP index
    /// mapping.
    /// </summary>
    public class ContainerRegistryEntry
    {
        /// <summary>
        /// Frontend container ID (<c>wct_...</c>).
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Frontend name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The PepperX container behind it.
        /// </summary>
        public string BackendName { get; set; } = String.Empty;

        /// <summary>
        /// Principal that created or adopted it.
        /// </summary>
        public string? CreatedBy { get; set; } = null;

        /// <summary>
        /// Lifecycle state.
        /// </summary>
        public ContainerStateEnum State { get; set; } = ContainerStateEnum.Active;

        /// <summary>
        /// The tenant's RESP database index for it, or null.
        /// </summary>
        public int? RespIndex { get; set; } = null;

        /// <summary>
        /// How NFS and SMB clients may use the container.
        /// </summary>
        public ContainerFileAccess FileAccess { get; set; } = new ContainerFileAccess();

        /// <summary>
        /// Active flag.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// Created (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last update (UTC).
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Build from a record.
        /// </summary>
        /// <param name="container">Record.</param>
        /// <param name="respIndex">Its RESP index, or null.</param>
        /// <returns>The entry. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> is null.</exception>
        public static ContainerRegistryEntry From(FrontendContainer container, int? respIndex)
        {
            ArgumentNullException.ThrowIfNull(container);
            ContainerRegistryEntry entry = new ContainerRegistryEntry();
            entry.Id = container.Id;
            entry.TenantId = container.TenantId;
            entry.Name = container.Name;
            entry.BackendName = container.BackendName;
            entry.CreatedBy = container.CreatedBy;
            entry.State = container.State;
            entry.RespIndex = respIndex;
            entry.FileAccess = container.FileAccess;
            entry.Active = container.Active;
            entry.CreatedUtc = container.CreatedUtc;
            entry.LastUpdateUtc = container.LastUpdateUtc;
            return entry;
        }
    }
}
