namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// An SMB account on this controller (archive/FILE_PROTOCOLS_PLAN.md F9, design/files/DX.md "SMB accounts"). Neither the password
    /// nor its NT one-way function value is ever returned.
    /// </summary>
    public class SmbAccount
    {
        /// <summary>
        /// Account name, the user name clients type.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// POSIX user ID.
        /// </summary>
        public long Uid { get; set; } = 0;

        /// <summary>
        /// POSIX primary group ID.
        /// </summary>
        public long Gid { get; set; } = 0;

        /// <summary>
        /// Further POSIX group IDs. Never null.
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
        /// Whether the account has a password (an account without one cannot sign in).
        /// </summary>
        public bool HasPassword { get; set; } = false;

        /// <summary>
        /// When the password was last set, UTC; null for settings accounts and accounts without one.
        /// </summary>
        public DateTime? PasswordSetUtc { get; set; } = null;

        /// <summary>
        /// Where the account is defined.
        /// </summary>
        public SmbAccountSourceEnum Source { get; set; } = SmbAccountSourceEnum.Api;

        /// <summary>
        /// Creation time, UTC (start time for settings accounts).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last change, UTC.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        private List<long> _Groups = new List<long>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbAccount()
        {
        }
    }
}
