namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/rolepermissionmaps</c> (create) and <c>PUT .../{mapGuid}</c> (update:
    /// only the active flag changes; map a different pair by creating a new map).
    /// </summary>
    public class RolePermissionMapRequest
    {
        /// <summary>
        /// Tenant role; required on create. Built-in roles cannot be mapped (clone them).
        /// </summary>
        public string? RoleId { get; set; } = null;

        /// <summary>
        /// Tenant or built-in permission; required on create.
        /// </summary>
        public string? PermissionId { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
