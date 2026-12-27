namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Settings;

    /// <summary>
    /// The <c>Smb</c> settings in <c>GET /v1.0/admin/settings</c>, without the account key.
    /// </summary>
    public class SmbSettingsView
    {
        /// <summary>
        /// <c>Smb.Enabled</c>.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// <c>Smb.Hostname</c>.
        /// </summary>
        public string Hostname { get; set; } = "*";

        /// <summary>
        /// <c>Smb.Port</c>.
        /// </summary>
        public int Port { get; set; } = 445;

        /// <summary>
        /// <c>Smb.MinDialect</c>.
        /// </summary>
        public string MinDialect { get; set; } = String.Empty;

        /// <summary>
        /// <c>Smb.MaxDialect</c>.
        /// </summary>
        public string MaxDialect { get; set; } = String.Empty;

        /// <summary>
        /// <c>Smb.ServerName</c> as set, or null for the host name.
        /// </summary>
        public string? ServerName { get; set; } = null;

        /// <summary>
        /// The NetBIOS name the server uses.
        /// </summary>
        public string EffectiveServerName { get; set; } = String.Empty;

        /// <summary>
        /// <c>Smb.AllowGuest</c>.
        /// </summary>
        public bool AllowGuest { get; set; } = false;

        /// <summary>
        /// <c>Smb.PreviousVersions</c>.
        /// </summary>
        public bool PreviousVersions { get; set; } = true;

        /// <summary>
        /// <c>Smb.GuestUid</c>.
        /// </summary>
        public long GuestUid { get; set; } = SmbSettings.DefaultNobodyId;

        /// <summary>
        /// <c>Smb.GuestGid</c>.
        /// </summary>
        public long GuestGid { get; set; } = SmbSettings.DefaultNobodyId;

        /// <summary>
        /// <c>Smb.MinAccountPasswordLength</c>.
        /// </summary>
        public int MinAccountPasswordLength { get; set; } = 12;

        /// <summary>
        /// <c>Smb.MaxConnections</c>.
        /// </summary>
        public int MaxConnections { get; set; } = 1024;

        /// <summary>
        /// <c>Smb.MaxCredits</c>.
        /// </summary>
        public int MaxCredits { get; set; } = 8192;

        /// <summary>
        /// Whether <c>Smb.AccountKey</c> is set (the key itself is never shown).
        /// </summary>
        public bool AccountKeySet { get; set; } = false;

        /// <summary>
        /// Names of the accounts in <c>Smb.Accounts</c>.
        /// </summary>
        public List<string> Accounts { get; set; } = new List<string>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SmbSettingsView()
        {
        }

        /// <summary>
        /// The view of a settings section.
        /// </summary>
        /// <param name="smb">Section.</param>
        /// <returns>View.</returns>
        public static SmbSettingsView FromSettings(SmbSettings smb)
        {
            ArgumentNullException.ThrowIfNull(smb);
            SmbSettingsView view = new SmbSettingsView
            {
                Enabled = smb.Enabled,
                Hostname = smb.Hostname,
                Port = smb.Port,
                MinDialect = smb.MinDialect,
                MaxDialect = smb.MaxDialect,
                ServerName = smb.ServerName,
                EffectiveServerName = smb.EffectiveServerName(),
                AllowGuest = smb.AllowGuest,
                PreviousVersions = smb.PreviousVersions,
                GuestUid = smb.GuestUid,
                GuestGid = smb.GuestGid,
                MinAccountPasswordLength = smb.MinAccountPasswordLength,
                MaxConnections = smb.MaxConnections,
                MaxCredits = smb.MaxCredits,
                AccountKeySet = !String.IsNullOrWhiteSpace(smb.AccountKey)
            };
            foreach (SmbAccountSetting account in smb.Accounts) view.Accounts.Add(account.Name);
            return view;
        }
    }
}
