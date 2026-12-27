namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An SMB account defined in settings (<c>Smb.Accounts</c>, archive/FILE_PROTOCOLS_PLAN.md F9). Its password is never in the settings
    /// file: it comes from the environment variable <c>PEPPERX_SMB_ACCOUNT_PASSWORD_{NAME}</c> (the name upper-cased, with
    /// <c>.</c> and <c>-</c> as <c>_</c>). Such accounts list with <c>Source: Settings</c> and cannot be changed over the API.
    /// </summary>
    public class SmbAccountSetting
    {
        #region Public-Members

        /// <summary>
        /// Account name: 1 to 32 of letters, digits, <c>.</c>, <c>_</c>, <c>-</c>; unique ignoring case.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// POSIX user ID files are created with and permissions are checked against. 0 to 4294967294. Default 65534.
        /// </summary>
        public long Uid
        {
            get
            {
                return _Uid;
            }
            set
            {
                _Uid = Math.Clamp(value, 0L, FilesSettings.MaxPosixId);
            }
        }

        /// <summary>
        /// POSIX primary group ID. 0 to 4294967294. Default 65534.
        /// </summary>
        public long Gid
        {
            get
            {
                return _Gid;
            }
            set
            {
                _Gid = Math.Clamp(value, 0L, FilesSettings.MaxPosixId);
            }
        }

        /// <summary>
        /// Further POSIX group IDs, at most <see cref="SmbSettings.MaxAccountGroups"/>. Never null.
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

        #endregion

        #region Private-Members

        private long _Uid = SmbSettings.DefaultNobodyId;
        private long _Gid = SmbSettings.DefaultNobodyId;
        private List<long> _Groups = new List<long>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Copy the entry.
        /// </summary>
        /// <returns>A copy.</returns>
        public SmbAccountSetting Clone()
        {
            return new SmbAccountSetting
            {
                Name = Name,
                Uid = _Uid,
                Gid = _Gid,
                Groups = new List<long>(_Groups)
            };
        }

        #endregion
    }
}
