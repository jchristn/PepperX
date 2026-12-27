namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// An SMB account to create, or the IDs to replace an account's with. An update replaces <see cref="Uid"/>,
    /// <see cref="Gid"/>, and <see cref="Groups"/>, keeps the password, and refuses <see cref="Password"/>.
    /// </summary>
    public class SmbAccountRequest
    {
        #region Public-Members

        /// <summary>
        /// User name, 1 to 32 of letters, digits, '.', '_', '-'. Required when creating; on update it may repeat the name
        /// in the path, and accounts cannot be renamed.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// POSIX user ID, 0 to 4294967294. Null uses 65534.
        /// </summary>
        public long? Uid { get; set; } = null;

        /// <summary>
        /// POSIX group ID, 0 to 4294967294. Null uses 65534.
        /// </summary>
        public long? Gid { get; set; } = null;

        /// <summary>
        /// Supplementary POSIX group IDs, at most 32.
        /// </summary>
        public List<long>? Groups { get; set; } = null;

        /// <summary>
        /// Password, at least <c>Smb.MinAccountPasswordLength</c> characters. Only when creating; without one the account
        /// cannot sign in until a password is set.
        /// </summary>
        public string? Password { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccountRequest()
        {
        }

        #endregion
    }
}
