namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// One reconciler finding (W7.4), shown to system administrators (<c>GET /v1.0/containers/findings</c>).
    /// </summary>
    public class ReconcileFinding
    {
        /// <summary>
        /// Kind.
        /// </summary>
        public ReconcileFindingKindEnum Kind { get; set; } = ReconcileFindingKindEnum.Orphaned;

        /// <summary>
        /// Backend container name.
        /// </summary>
        public string BackendName { get; set; } = String.Empty;

        /// <summary>
        /// Tenant of the mapping, or null for an orphan.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Frontend container ID, or null for an orphan.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Frontend name, or null for an orphan.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// When the finding was first seen (UTC).
        /// </summary>
        public DateTime DetectedUtc { get; set; } = DateTime.UtcNow;
    }
}
