namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The <c>Smb</c> block of the settings response, without the account key.
    /// </summary>
    public class SmbSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the SMB listener runs (<c>Smb.Enabled</c>). Changes at the next start.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Address the listener binds (<c>Smb.Hostname</c>), <c>*</c> for every address.
        /// </summary>
        public string Hostname { get; set; } = "*";

        /// <summary>
        /// TCP port (<c>Smb.Port</c>).
        /// </summary>
        public int Port { get; set; } = 445;

        /// <summary>
        /// Lowest dialect accepted (<c>Smb.MinDialect</c>): 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1.
        /// </summary>
        public string MinDialect { get; set; } = String.Empty;

        /// <summary>
        /// Highest dialect offered (<c>Smb.MaxDialect</c>).
        /// </summary>
        public string MaxDialect { get; set; } = String.Empty;

        /// <summary>
        /// NetBIOS name as set (<c>Smb.ServerName</c>), or null for the host name.
        /// </summary>
        public string? ServerName { get; set; } = null;

        /// <summary>
        /// The NetBIOS name the server uses.
        /// </summary>
        public string EffectiveServerName { get; set; } = String.Empty;

        /// <summary>
        /// Whether guest sessions are accepted (<c>Smb.AllowGuest</c>).
        /// </summary>
        public bool AllowGuest { get; set; } = false;

        /// <summary>
        /// Whether snapshots are offered as previous versions (<c>Smb.PreviousVersions</c>).
        /// </summary>
        public bool PreviousVersions { get; set; } = true;

        /// <summary>
        /// POSIX user ID of guests (<c>Smb.GuestUid</c>).
        /// </summary>
        public long GuestUid { get; set; } = 65534;

        /// <summary>
        /// POSIX group ID of guests (<c>Smb.GuestGid</c>).
        /// </summary>
        public long GuestGid { get; set; } = 65534;

        /// <summary>
        /// Shortest password an account may have (<c>Smb.MinAccountPasswordLength</c>).
        /// </summary>
        public int MinAccountPasswordLength { get; set; } = 12;

        /// <summary>
        /// Most connections at once (<c>Smb.MaxConnections</c>).
        /// </summary>
        public int MaxConnections { get; set; } = 1024;

        /// <summary>
        /// Most credits, and so requests waiting at once, of one connection (<c>Smb.MaxCredits</c>).
        /// </summary>
        public int MaxCredits { get; set; } = 8192;

        /// <summary>
        /// Whether <c>Smb.AccountKey</c> is set. The key itself is never shown.
        /// </summary>
        public bool AccountKeySet { get; set; } = false;

        /// <summary>
        /// Names of the accounts defined in <c>Smb.Accounts</c>.
        /// </summary>
        public List<string> Accounts
        {
            get
            {
                return _Accounts;
            }
            set
            {
                _Accounts = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Accounts = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbSettings()
        {
        }

        #endregion
    }
}
