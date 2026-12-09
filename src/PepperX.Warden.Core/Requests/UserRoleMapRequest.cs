namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/userrolemaps</c> (create) and <c>PUT .../{mapGuid}</c> (update: only the
    /// active flag changes).
    /// </summary>
    public class UserRoleMapRequest
    {
        /// <summary>
        /// User; required on create.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Role; required on create.
        /// </summary>
        public string? RoleId { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
