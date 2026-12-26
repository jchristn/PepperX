namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Warden's SMB listener (<c>dataPlane.smb</c> in Warden's settings): SMB 2.0.2 to 3.1.1, always signed. Read with
    /// <see cref="WardenManagementClient.GetSmbListenerSettingsAsync"/>; update with
    /// <see cref="WardenManagementClient.UpdateSmbListenerSettingsAsync"/>, which sends only the properties that are not null.
    /// Changes need a restart, except <see cref="ServerHostnames"/>, which applies live.
    /// </summary>
    public class WardenSmbListenerSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the SMB listener starts (default false), or null.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Address the listener binds: <c>*</c> (every IPv4 address, the default), or an IP address; or null.
        /// </summary>
        public string? Hostname { get; set; } = null;

        /// <summary>
        /// The host names clients connect to, shown on the Connect page. Empty uses the machine's name. Applies live. Null leaves
        /// them unchanged.
        /// </summary>
        public List<string>? ServerHostnames { get; set; } = null;

        /// <summary>
        /// The SMB port, 1 to 65535 (default 445), or null. Windows connects only to 445.
        /// </summary>
        public int? Port { get; set; } = null;

        /// <summary>
        /// The lowest dialect accepted: <c>2.0.2</c> (the default), <c>2.1</c>, <c>3.0</c>, <c>3.0.2</c>, or <c>3.1.1</c>; or null.
        /// </summary>
        public string? MinDialect { get; set; } = null;

        /// <summary>
        /// The highest dialect offered (default <c>3.1.1</c>), or null.
        /// </summary>
        public string? MaxDialect { get; set; } = null;

        /// <summary>
        /// Most concurrent SMB connections on this replica, 1 to 65536 (default 1024), or null.
        /// </summary>
        public int? MaxConnections { get; set; } = null;

        /// <summary>
        /// Longest wait for one node file call in milliseconds, 1000 to 300000 (default 30000), or null.
        /// </summary>
        public int? NodeTimeoutMs { get; set; } = null;

        /// <summary>
        /// Pooled HTTP connections to each node for file calls, 1 to 1024 (default 64), or null.
        /// </summary>
        public int? NodeConnections { get; set; } = null;

        /// <summary>
        /// Whether snapshots are offered as previous versions, to callers with <c>SnapshotContent:Read</c> (default true), or null.
        /// </summary>
        public bool? PreviousVersions { get; set; } = null;

        /// <summary>
        /// PROXY protocol settings, or null.
        /// </summary>
        public WardenProxyProtocolSettings? ProxyProtocol { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenSmbListenerSettings()
        {
        }

        #endregion
    }
}
