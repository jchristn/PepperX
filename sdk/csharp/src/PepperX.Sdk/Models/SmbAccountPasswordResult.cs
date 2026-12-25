namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The answer to setting or generating an SMB account's password.
    /// </summary>
    public class SmbAccountPasswordResult
    {
        /// <summary>
        /// Account name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The generated password. Set only when the password was generated; it is shown this once and never again.
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// When the password was set, UTC.
        /// </summary>
        public DateTime PasswordSetUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccountPasswordResult()
        {
        }
    }
}
