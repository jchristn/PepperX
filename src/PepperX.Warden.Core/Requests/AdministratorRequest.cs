namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/admins</c> (create) and <c>PUT /v1.0/admins/{adminGuid}</c> (update). On update a null
    /// field keeps its value; a password changes the password and revokes the administrator's sessions.
    /// </summary>
    public class AdministratorRequest
    {
        /// <summary>
        /// Account the administrator manages, or null.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// First name.
        /// </summary>
        public string? FirstName { get; set; } = null;

        /// <summary>
        /// Last name.
        /// </summary>
        public string? LastName { get; set; } = null;

        /// <summary>
        /// Email; required on create.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// Password; required on create. Never returned or logged.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// Telephone.
        /// </summary>
        public string? Telephone { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it (true on create).
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
