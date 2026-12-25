namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Set an SMB account's password (<c>PUT /v1.0/admin/smb/accounts/{name}/password</c>): either <c>Password</c>, or
    /// <c>Generate: true</c> for one the server makes and returns once.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SmbAccountPasswordRequest
    {
        /// <summary>
        /// New password, at least <c>Smb.MinAccountPasswordLength</c> characters.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// Generate a password and return it once.
        /// </summary>
        public bool Generate { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccountPasswordRequest()
        {
        }
    }
}
