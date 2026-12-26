namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/users/{userGuid}/smb-password</c>.
    /// </summary>
    public class SmbPasswordRequest
    {
        /// <summary>
        /// The new SMB password: 12 to 256 characters, and not the user's login password.
        /// </summary>
        public string? Password { get; set; } = null;
    }
}
