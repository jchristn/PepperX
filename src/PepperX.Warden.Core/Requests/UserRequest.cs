namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/users</c> (create) and <c>PUT .../users/{userGuid}</c> (update). On
    /// update a null field keeps its value; a password changes the password and revokes the user's sessions.
    /// <see cref="IsAdmin"/> is set only by a system administrator and <see cref="IsTenantAdmin"/> only by a system
    /// administrator or a tenant administrator of the tenant (<see cref="Security.AdminFlagPolicy"/>).
    /// </summary>
    public class UserRequest
    {
        /// <summary>
        /// First name.
        /// </summary>
        public string? FirstName { get; set; } = null;

        /// <summary>
        /// Last name.
        /// </summary>
        public string? LastName { get; set; } = null;

        /// <summary>
        /// Email, unique in the tenant; required on create.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// Password; required on create. Never returned or logged.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// System administrator flag; null keeps it (false on create).
        /// </summary>
        public bool? IsAdmin { get; set; } = null;

        /// <summary>
        /// Tenant administrator flag; null keeps it (false on create).
        /// </summary>
        public bool? IsTenantAdmin { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it (true on create). Disabling revokes the user's sessions.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
