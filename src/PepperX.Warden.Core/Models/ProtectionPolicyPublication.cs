namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// One tenant, or every tenant, that may choose a protection policy for its containers. A policy without a record is not published.
    /// </summary>
    public class ProtectionPolicyPublication
    {
        /// <summary>
        /// Value of <see cref="TenantId"/> that stands for every tenant, those created later included.
        /// </summary>
        public const string AllTenants = "*";

        /// <summary>
        /// Identifier, a 24-character PrettyId with the <c>ppp_</c> prefix. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.ProtectionPolicyPublicationId();

        /// <summary>
        /// Protection policy, an ID of PepperX.
        /// </summary>
        public string PolicyId { get; set; } = String.Empty;

        /// <summary>
        /// Tenant, or <see cref="AllTenants"/>.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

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
