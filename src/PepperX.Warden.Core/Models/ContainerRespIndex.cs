namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A per-tenant RESP database index mapping (<c>containerrespindexes</c>, W7.5): <c>SELECT n</c> in the tenant
    /// selects the mapped frontend container. An index maps to at most one container per tenant and a container has at
    /// most one index.
    /// </summary>
    public class ContainerRespIndex
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId with the <c>cri_</c> prefix. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.ContainerRespIndexId();

        /// <summary>
        /// Owning tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// RESP database index, 0 to <c>Namespace.RespDatabasesPerTenant</c> minus 1.
        /// </summary>
        public int RespIndex { get; set; } = 0;

        /// <summary>
        /// Frontend container ID.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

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
    }
}
