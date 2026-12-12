namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A tenant (<c>tenants</c>).
    /// </summary>
    public class Tenant
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.TenantId();

        /// <summary>
        /// Owning account, or null.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Parent tenant, or null.
        /// </summary>
        public string? ParentId { get; set; } = null;

        /// <summary>
        /// Display name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Region label, or null.
        /// </summary>
        public string? Region { get; set; } = null;

        /// <summary>
        /// Host that selects this tenant on the S3 port, or null; <c>{bucket}.{S3BaseDomain}</c> is a virtual-hosted request (S17).
        /// </summary>
        public string? S3BaseDomain { get; set; } = null;

        /// <summary>
        /// Host that selects this tenant on the REST port, or null.
        /// </summary>
        public string? RestBaseDomain { get; set; } = null;

        /// <summary>
        /// Protected records cannot be deleted or renamed.
        /// </summary>
        public bool IsProtected { get; set; } = false;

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
