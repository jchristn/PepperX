namespace PepperX.Core.Models
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Create or replace an SMB account (<c>POST</c> and <c>PUT /v1.0/admin/smb/accounts</c>). <c>Password</c> is taken on create
    /// only; change it with <c>PUT .../{name}/password</c>.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class SmbAccountRequest
    {
        /// <summary>
        /// Account name: 1 to 32 of letters, digits, <c>.</c>, <c>_</c>, <c>-</c>; unique ignoring case. On <c>PUT</c> it must
        /// equal the name in the path, or be left out.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// POSIX user ID, 0 to 4294967294. Default 65534.
        /// </summary>
        public long? Uid { get; set; } = null;

        /// <summary>
        /// POSIX primary group ID, 0 to 4294967294. Default 65534.
        /// </summary>
        public long? Gid { get; set; } = null;

        /// <summary>
        /// Further group IDs, at most 32.
        /// </summary>
        public List<long>? Groups { get; set; } = null;

        /// <summary>
        /// Password on create, at least <c>Smb.MinAccountPasswordLength</c> characters; null creates an account that cannot
        /// sign in until a password is set.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccountRequest()
        {
        }
    }
}
