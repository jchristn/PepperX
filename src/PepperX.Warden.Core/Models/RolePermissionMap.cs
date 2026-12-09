namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A role-to-permission mapping (<c>rolepermissionmaps</c>).
    /// </summary>
    public class RolePermissionMap
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.RolePermissionMapId();

        /// <summary>
        /// Owning tenant, or null for a built-in record.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Role.
        /// </summary>
        public string RoleId { get; set; } = String.Empty;

        /// <summary>
        /// Permission.
        /// </summary>
        public string PermissionId { get; set; } = String.Empty;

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
