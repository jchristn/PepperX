namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Warden's NFS listener (<c>dataPlane.nfs</c> in Warden's settings): NFSv3 with MOUNT and NLM, NFSv4.0, 4.1, and
    /// 4.2, RPC-with-TLS with client certificates, and Kerberos. Read with
    /// <see cref="WardenManagementClient.GetNfsListenerSettingsAsync"/>; update with
    /// <see cref="WardenManagementClient.UpdateNfsListenerSettingsAsync"/>, which sends only the properties that are not null.
    /// Changes need a restart, except <see cref="ServerHostnames"/>, which applies live.
    /// </summary>
    public class WardenNfsListenerSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the NFS listeners start (default false), or null.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Address the listeners bind: <c>*</c> (every IPv4 address, the default), or an IP address; or null.
        /// </summary>
        public string? Hostname { get; set; } = null;

        /// <summary>
        /// The host names clients mount; a Kerberos keytab needs an <c>nfs/</c> principal for each. Empty uses the
        /// machine's name. Applies live. Null leaves them unchanged.
        /// </summary>
        public List<string>? ServerHostnames { get; set; } = null;

        /// <summary>
        /// The NFS port, 1 to 65535 (default 2049), or null.
        /// </summary>
        public int? Port { get; set; } = null;

        /// <summary>
        /// The MOUNT port for NFSv3, 1 to 65535 (default 20048), or null.
        /// </summary>
        public int? MountPort { get; set; } = null;

        /// <summary>
        /// The NLM port for NFSv3 byte-range locks, 1 to 65535 (default 32803), or null.
        /// </summary>
        public int? LockManagerPort { get; set; } = null;

        /// <summary>
        /// The rpcbind port, 0 to turn it off or 1 to 65535 (default 111), or null.
        /// </summary>
        public int? RpcBindPort { get; set; } = null;

        /// <summary>
        /// The status monitor (NSM) port, where an NFSv3 client that restarted says so: 0 for a free port (the default) or 1 to 65535, or null.
        /// </summary>
        public int? NsmPort { get; set; } = null;

        /// <summary>
        /// Whether that is heard over UDP too (default false), or null. Such a message can be forged, and releases the client's locks.
        /// </summary>
        public bool? EnableNsmUdp { get; set; } = null;

        /// <summary>
        /// Serve NFSv3 with MOUNT and NLM (default true), or null.
        /// </summary>
        public bool? EnableV3 { get; set; } = null;

        /// <summary>
        /// Serve NFSv4.0 (default true), or null.
        /// </summary>
        public bool? EnableV40 { get; set; } = null;

        /// <summary>
        /// Serve NFSv4.1 (default true), or null.
        /// </summary>
        public bool? EnableV41 { get; set; } = null;

        /// <summary>
        /// Serve NFSv4.2 (default true), or null.
        /// </summary>
        public bool? EnableV42 { get; set; } = null;

        /// <summary>
        /// PEM file with the server certificate (and chain) for RPC-with-TLS, or null.
        /// </summary>
        public string? PemCertificateFile { get; set; } = null;

        /// <summary>
        /// PEM file with the certificate's private key, or null.
        /// </summary>
        public string? PemPrivateKeyFile { get; set; } = null;

        /// <summary>
        /// PEM bundle of certificate authorities a client certificate must also chain to, or null.
        /// </summary>
        public string? ClientCaPemFile { get; set; } = null;

        /// <summary>
        /// Refuse every connection that does not upgrade to TLS, for every tenant (default false), or null.
        /// </summary>
        public bool? RequireTls { get; set; } = null;

        /// <summary>
        /// Most concurrent NFS connections on this replica, 1 to 65536 (default 1024), or null.
        /// </summary>
        public int? MaxConnections { get; set; } = null;

        /// <summary>
        /// Largest READ and WRITE offered to clients in bytes, 65536 to 4194304 (default 1048576), or null.
        /// </summary>
        public int? MaxIoBytes { get; set; } = null;

        /// <summary>
        /// How long file attributes are cached in milliseconds, 0 to 10000 (default 1000), or null.
        /// </summary>
        public int? AttributeCacheMs { get; set; } = null;

        /// <summary>
        /// Longest wait for one node file call in milliseconds, 1000 to 300000 (default 30000), or null.
        /// </summary>
        public int? NodeTimeoutMs { get; set; } = null;

        /// <summary>
        /// Pooled HTTP connections to each node for file calls, 1 to 1024 (default 64), or null.
        /// </summary>
        public int? NodeConnections { get; set; } = null;

        /// <summary>
        /// Silence in seconds after which an NFSv3 client that holds locks is checked, and its locks released when its host does not
        /// answer: 0 (never) or 30 to 86400 (default 600), or null.
        /// </summary>
        public int? LockClientTimeoutSeconds { get; set; } = null;

        /// <summary>
        /// Whether every folder has a hidden <c>.snapshot</c> with the container's snapshots, for callers with
        /// <c>SnapshotContent:Read</c> (default true), or null.
        /// </summary>
        public bool? SnapshotDirectory { get; set; } = null;

        /// <summary>
        /// PROXY protocol settings, or null.
        /// </summary>
        public WardenProxyProtocolSettings? ProxyProtocol { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenNfsListenerSettings()
        {
        }

        #endregion
    }
}
