namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A role: a named set of permissions (<c>userroles</c>).
    /// </summary>
    public class UserRole
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.RoleId();

        /// <summary>
        /// Owning tenant, or null for a built-in record.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Role name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Description, or null.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Whether this is a built-in role (null tenant, refreshed at startup, not editable through tenant APIs).
        /// </summary>
        public bool IsBuiltIn { get; set; } = false;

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
