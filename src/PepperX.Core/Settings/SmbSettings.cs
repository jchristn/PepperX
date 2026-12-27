namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;

    /// <summary>
    /// SMB on a controller (archive/FILE_PROTOCOLS_PLAN.md FP8, "Settings"; design/files/DX.md "Settings: controller"). Shares and API
    /// accounts are records (<c>/v1.0/admin/smb/shares</c>, <c>/v1.0/admin/smb/accounts</c>); this section holds the listener,
    /// the dialect range, guest access, and accounts defined in settings. Numeric fields are clamped on assignment; dialect names
    /// and account names are checked by <see cref="Validate"/>.
    /// </summary>
    public class SmbSettings
    {
        #region Public-Members

        /// <summary>
        /// The POSIX ID of nobody, the default guest and account ID.
        /// </summary>
        public const long DefaultNobodyId = 65534L;

        /// <summary>
        /// Most further groups one account may list.
        /// </summary>
        public const int MaxAccountGroups = 32;

        /// <summary>
        /// Smallest <see cref="MinAccountPasswordLength"/>.
        /// </summary>
        public const int MinPasswordLengthFloor = 8;

        /// <summary>
        /// Largest <see cref="MinAccountPasswordLength"/>, and the longest password accepted.
        /// </summary>
        public const int MaxPasswordLength = 128;

        /// <summary>
        /// Longest <see cref="ServerName"/> (a NetBIOS name).
        /// </summary>
        public const int MaxServerNameLength = 15;

        /// <summary>
        /// Most connections <see cref="MaxConnections"/> allows.
        /// </summary>
        public const int MaxConnectionsCeiling = 1000000;

        /// <summary>
        /// Most credits <see cref="MaxCredits"/> allows.
        /// </summary>
        public const int MaxCreditsCeiling = 65535;

        /// <summary>
        /// The dialect names accepted by <see cref="MinDialect"/> and <see cref="MaxDialect"/>, lowest first (F5).
        /// </summary>
        public static readonly IReadOnlyList<string> Dialects = new List<string> { "2.0.2", "2.1", "3.0", "3.0.2", "3.1.1" };

        /// <summary>
        /// Whether the SMB listener runs on this controller. Default false. Restart.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Address the listener binds: <c>*</c> for every address (default), or an IP address. Restart.
        /// </summary>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                _Hostname = String.IsNullOrWhiteSpace(value) ? "*" : value.Trim();
            }
        }

        /// <summary>
        /// Listen port. 1 to 65535, default 445 (F13). Restart.
        /// </summary>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                _Port = Math.Clamp(value, 1, 65535);
            }
        }

        /// <summary>
        /// Lowest dialect offered: <c>2.0.2</c> (default, F5), <c>2.1</c>, <c>3.0</c>, <c>3.0.2</c>, or <c>3.1.1</c>. Restart.
        /// </summary>
        public string MinDialect { get; set; } = "2.0.2";

        /// <summary>
        /// Highest dialect offered, at or above <see cref="MinDialect"/>. Default <c>3.1.1</c>. Restart.
        /// </summary>
        public string MaxDialect { get; set; } = "3.1.1";

        /// <summary>
        /// NetBIOS name the server gives itself: 1 to 15 letters, digits, and <c>-</c>. Null (default) uses the host name, upper
        /// case, cut to 15 characters. Restart.
        /// </summary>
        public string? ServerName { get; set; } = null;

        /// <summary>
        /// Whether shares offer the snapshots of their container as previous versions: Windows lists them on the Previous Versions
        /// tab, and a path may hold the time of one (<c>@GMT-2026.03.07-14.30.05</c>). Live.
        /// </summary>
        public bool PreviousVersions { get; set; } = true;

        /// <summary>
        /// Whether anyone may sign in: a user name without an account gets a guest session, whatever the password. A share also
        /// needs <c>GuestAccess</c> other than <c>None</c>. A name that has an account still needs that account's password.
        /// Guest sessions cannot sign or encrypt, so while this is true the controller does not require signing and does not
        /// require encryption of SMB 3 sessions; Windows 11 refuses guest access by default. Default true, like the node's other protocols, which have no sign-in. Live (new connections).
        /// </summary>
        public bool AllowGuest { get; set; } = true;

        /// <summary>
        /// POSIX user ID of guest sessions. 0 to 4294967294, default 65534. Live.
        /// </summary>
        public long GuestUid
        {
            get
            {
                return _GuestUid;
            }
            set
            {
                _GuestUid = Math.Clamp(value, 0L, FilesSettings.MaxPosixId);
            }
        }

        /// <summary>
        /// POSIX group ID of guest sessions. 0 to 4294967294, default 65534. Live.
        /// </summary>
        public long GuestGid
        {
            get
            {
                return _GuestGid;
            }
            set
            {
                _GuestGid = Math.Clamp(value, 0L, FilesSettings.MaxPosixId);
            }
        }

        /// <summary>
        /// Accounts defined in settings (F9), each with its password in <c>PEPPERX_SMB_ACCOUNT_PASSWORD_{NAME}</c>. Never null.
        /// Read at start.
        /// </summary>
        public List<SmbAccountSetting> Accounts
        {
            get
            {
                return _Accounts;
            }
            set
            {
                _Accounts = value ?? new List<SmbAccountSetting>();
            }
        }

        /// <summary>
        /// Shortest password an API account may be given. 8 to 128, default 12. Live.
        /// </summary>
        public int MinAccountPasswordLength
        {
            get
            {
                return _MinAccountPasswordLength;
            }
            set
            {
                _MinAccountPasswordLength = Math.Clamp(value, MinPasswordLengthFloor, MaxPasswordLength);
            }
        }

        /// <summary>
        /// Most SMB connections served at once; a connection beyond it is closed at once. 1 to 1,000,000, default 1024. Restart.
        /// </summary>
        public int MaxConnections
        {
            get
            {
                return _MaxConnections;
            }
            set
            {
                _MaxConnections = Math.Clamp(value, 1, MaxConnectionsCeiling);
            }
        }

        /// <summary>
        /// Most SMB credits a connection holds, which is how many requests (of up to 64 KiB each) its client may have waiting at
        /// once. 1 to 65535, default 8192, as Windows Server and Samba grant. Live, for new connections.
        /// </summary>
        public int MaxCredits
        {
            get
            {
                return _MaxCredits;
            }
            set
            {
                _MaxCredits = Math.Clamp(value, 1, MaxCreditsCeiling);
            }
        }

        /// <summary>
        /// The 32-byte key (base64) that encrypts the NT one-way function values of API accounts at rest (AES-256-GCM, the
        /// format Warden uses for credential secrets). Every controller of a cluster needs the same key. Null (default): a key
        /// is generated once and kept in the database beside the accounts, which protects a database dump only together with
        /// this setting; set it (or <c>PEPPERX_SMB_ACCOUNT_KEY</c>) to keep the key out of the database. Restart.
        /// </summary>
        public string? AccountKey { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly Regex _AccountName = new Regex("^[A-Za-z0-9._-]{1,32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex _NetBiosName = new Regex("^[A-Za-z0-9-]{1,15}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private string _Hostname = "*";
        private int _Port = 445;
        private long _GuestUid = DefaultNobodyId;
        private long _GuestGid = DefaultNobodyId;
        private List<SmbAccountSetting> _Accounts = new List<SmbAccountSetting>();
        private int _MinAccountPasswordLength = 12;
        private int _MaxConnections = 1024;
        private int _MaxCredits = 8192;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with defaults.
        /// </summary>
        public SmbSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an account name is valid (1 to 32 of letters, digits, <c>.</c>, <c>_</c>, <c>-</c>).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidAccountName(string? name)
        {
            return name != null && _AccountName.IsMatch(name);
        }

        /// <summary>
        /// The environment variable that holds a settings account's password.
        /// </summary>
        /// <param name="name">Account name.</param>
        /// <returns>Variable name.</returns>
        public static string PasswordVariable(string name)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            return "PEPPERX_SMB_ACCOUNT_PASSWORD_" + name.ToUpperInvariant().Replace('.', '_').Replace('-', '_');
        }

        /// <summary>
        /// The position of a dialect name in <see cref="Dialects"/>, or -1.
        /// </summary>
        /// <param name="dialect">Name.</param>
        /// <returns>Index, or -1.</returns>
        public static int DialectIndex(string? dialect)
        {
            if (dialect == null) return -1;
            for (int i = 0; i < Dialects.Count; i++)
            {
                if (String.Equals(Dialects[i], dialect.Trim(), StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        /// <summary>
        /// The NetBIOS name the server uses: <see cref="ServerName"/>, or the host name upper-cased and cut to 15 characters.
        /// </summary>
        /// <returns>Name.</returns>
        public string EffectiveServerName()
        {
            if (!String.IsNullOrWhiteSpace(ServerName)) return ServerName.Trim().ToUpperInvariant();
            string host = Environment.MachineName;
            int dot = host.IndexOf('.');
            if (dot > 0) host = host.Substring(0, dot);
            System.Text.StringBuilder name = new System.Text.StringBuilder();
            foreach (char c in host.ToUpperInvariant())
            {
                if (name.Length == MaxServerNameLength) break;
                name.Append(Char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '-');
            }
            return name.Length == 0 ? "PEPPERX" : name.ToString();
        }

        /// <summary>
        /// Validate the section: dialect names and their order, the server name, and the settings accounts.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            error = null;
            int min = DialectIndex(MinDialect);
            int max = DialectIndex(MaxDialect);
            if (min < 0)
            {
                error = "Smb.MinDialect '" + MinDialect + "' is not a dialect. Use one of " + String.Join(", ", Dialects) + ".";
                return false;
            }
            if (max < 0)
            {
                error = "Smb.MaxDialect '" + MaxDialect + "' is not a dialect. Use one of " + String.Join(", ", Dialects) + ".";
                return false;
            }
            if (min > max)
            {
                error = "Smb.MinDialect " + MinDialect + " is above Smb.MaxDialect " + MaxDialect + ". Set the lowest version at or below the highest.";
                return false;
            }
            if (ServerName != null && !_NetBiosName.IsMatch(ServerName.Trim()))
            {
                error = "Smb.ServerName '" + ServerName + "' is not a NetBIOS name. Use 1 to 15 letters, digits, and '-'.";
                return false;
            }
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SmbAccountSetting account in _Accounts)
            {
                if (account == null || !IsValidAccountName(account.Name))
                {
                    error = "Smb.Accounts has an account named '" + account?.Name + "'. Names are 1 to 32 of letters, digits, '.', '_', and '-'.";
                    return false;
                }
                if (!names.Add(account.Name))
                {
                    error = "Smb.Accounts lists '" + account.Name + "' twice (names ignore case).";
                    return false;
                }
                if (account.Groups.Count > MaxAccountGroups)
                {
                    error = "Smb.Accounts '" + account.Name + "' lists " + account.Groups.Count + " groups; the most is " + MaxAccountGroups + ".";
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Copy the section.
        /// </summary>
        /// <returns>A copy.</returns>
        public SmbSettings Clone()
        {
            List<SmbAccountSetting> accounts = new List<SmbAccountSetting>();
            foreach (SmbAccountSetting account in _Accounts) accounts.Add(account.Clone());
            return new SmbSettings
            {
                Enabled = Enabled,
                Hostname = _Hostname,
                Port = _Port,
                MinDialect = MinDialect,
                MaxDialect = MaxDialect,
                ServerName = ServerName,
                AllowGuest = AllowGuest,
                PreviousVersions = PreviousVersions,
                GuestUid = _GuestUid,
                GuestGid = _GuestGid,
                Accounts = accounts,
                MinAccountPasswordLength = _MinAccountPasswordLength,
                MaxConnections = _MaxConnections,
                MaxCredits = _MaxCredits,
                AccountKey = AccountKey
            };
        }

        #endregion
    }
}
