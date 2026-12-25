namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An SMB account on the controllers: a user name and password for SMB clients, with the POSIX IDs files are created
    /// with. Neither the password nor its NT one-way function value is ever returned.
    /// </summary>
    public class SmbAccount
    {
        #region Public-Members

        /// <summary>
        /// User name, 1 to 32 of letters, digits, '.', '_', '-'; unique ignoring case.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// POSIX user ID files are created with.
        /// </summary>
        public long Uid { get; set; } = 0;

        /// <summary>
        /// POSIX group ID files are created with.
        /// </summary>
        public long Gid { get; set; } = 0;

        /// <summary>
        /// Supplementary POSIX group IDs.
        /// </summary>
        public List<long> Groups
        {
            get
            {
                return _Groups;
            }
            set
            {
                _Groups = value ?? new List<long>();
            }
        }

        /// <summary>
        /// Whether a password is set. Without one the account cannot sign in.
        /// </summary>
        public bool HasPassword { get; set; } = false;

        /// <summary>
        /// When the password was last set, UTC, or null.
        /// </summary>
        public DateTime? PasswordSetUtc { get; set; } = null;

        /// <summary>
        /// Where the account is defined. A <see cref="SmbAccountSourceEnum.Settings"/> account cannot be changed or
        /// deleted over the API (409).
        /// </summary>
        public SmbAccountSourceEnum Source { get; set; } = SmbAccountSourceEnum.Api;

        /// <summary>
        /// When the account was created, UTC.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the account last changed, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private List<long> _Groups = new List<long>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccount()
        {
        }

        #endregion
    }
}
