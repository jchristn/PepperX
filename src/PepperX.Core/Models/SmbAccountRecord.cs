namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An API SMB account as stored: the account plus its NT one-way function value encrypted at rest. Never returned by a
    /// route.
    /// </summary>
    public class SmbAccountRecord
    {
        /// <summary>
        /// Account name.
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
        /// The NT one-way function value encrypted with the account key (<c>v1.</c> plus base64), or null without a password.
        /// </summary>
        public string? EncryptedNtHash { get; set; } = null;

        /// <summary>
        /// When the password was last set, UTC, or null.
        /// </summary>
        public DateTime? PasswordSetUtc { get; set; } = null;

        /// <summary>
        /// Creation time, UTC.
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
        public SmbAccountRecord()
        {
        }

        /// <summary>
        /// Copy the record.
        /// </summary>
        /// <returns>A copy.</returns>
        public SmbAccountRecord Clone()
        {
            return new SmbAccountRecord
            {
                Name = Name,
                Uid = Uid,
                Gid = Gid,
                Groups = new List<long>(_Groups),
                EncryptedNtHash = EncryptedNtHash,
                PasswordSetUtc = PasswordSetUtc,
                CreatedUtc = CreatedUtc,
                LastUpdateUtc = LastUpdateUtc
            };
        }
    }
}
