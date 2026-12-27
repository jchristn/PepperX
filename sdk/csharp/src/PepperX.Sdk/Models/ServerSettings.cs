namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Node settings as returned by <c>GET</c> and <c>PUT /v1.0/admin/settings</c>. After an update,
    /// <see cref="AppliedLive"/> names the settings that took effect at once, <see cref="RestartRequired"/> the ones that wait
    /// for the next start, and <see cref="Warnings"/> carries only mode-switch data-loss notices.
    /// </summary>
    public class ServerSettings
    {
        #region Public-Members

        /// <summary>Protocol listeners.</summary>
        public List<ProtocolSettings> Protocols
        {
            get
            {
                return _Protocols;
            }
            set
            {
                _Protocols = value ?? new List<ProtocolSettings>();
            }
        }

        /// <summary>Storage driver, <c>Disk</c> or <c>Memory</c>.</summary>
        public string StorageDriver { get; set; } = String.Empty;

        /// <summary>Extent directory for the disk driver.</summary>
        public string? StorageDirectory { get; set; } = null;

        /// <summary>Whether reads verify extent checksums.</summary>
        public bool VerifyChecksumOnRead { get; set; } = false;

        /// <summary>Metadata database type, <c>Postgresql</c> or <c>Memory</c>.</summary>
        public string DatabaseType { get; set; } = String.Empty;

        /// <summary>Database hostname.</summary>
        public string DatabaseHostname { get; set; } = String.Empty;

        /// <summary>Database port.</summary>
        public int DatabasePort { get; set; } = 0;

        /// <summary>Database name.</summary>
        public string DatabaseName { get; set; } = String.Empty;

        /// <summary>This node's identifier.</summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>Delete coordination mode, <c>Cluster</c> or <c>Local</c>.</summary>
        public string DeleteCoordinationMode { get; set; } = String.Empty;

        /// <summary>Whether request history is recorded.</summary>
        public bool RequestHistoryEnabled { get; set; } = false;

        /// <summary>Days request history is kept (Durable mode).</summary>
        public int RequestHistoryRetentionDays { get; set; } = 0;

        /// <summary>Most request-body bytes captured per entry.</summary>
        public int RequestHistoryMaxRequestBodyBytes { get; set; } = 0;

        /// <summary>Most response-body bytes captured per entry.</summary>
        public int RequestHistoryMaxResponseBodyBytes { get; set; } = 0;

        /// <summary>Request history ring size in Memory mode.</summary>
        public int RequestHistoryMemoryMaxEntries { get; set; } = 0;

        /// <summary>Minimum log severity.</summary>
        public string LogMinimumSeverity { get; set; } = String.Empty;

        /// <summary>The mode in the settings file, which applies at the next start. The running mode is in health and statistics.</summary>
        public ServerModeEnum Mode { get; set; } = ServerModeEnum.Durable;

        /// <summary>Same as <c>Memory.MaxMemoryBytes</c>, kept for older clients.</summary>
        public long MemoryMaxMemoryBytes { get; set; } = 0;

        /// <summary>Same as <c>Memory.EvictionPolicy</c>, kept for older clients.</summary>
        public string MemoryEvictionPolicy { get; set; } = String.Empty;

        /// <summary>Memory-mode storage settings.</summary>
        public MemorySettings Memory { get; set; } = new MemorySettings();

        /// <summary>Structured-value limits and timing.</summary>
        public StructuredValueSettings StructuredValues { get; set; } = new StructuredValueSettings();

        /// <summary>RESP settings that concern data types.</summary>
        public RespDataTypeSettings RespDataTypes { get; set; } = new RespDataTypeSettings();

        /// <summary>Lua scripts and functions.</summary>
        public ScriptingSettings Scripting { get; set; } = new ScriptingSettings();

        /// <summary>How data is stored on storage nodes.</summary>
        public DistributedStorageSettings Distributed { get; set; } = new DistributedStorageSettings();

        /// <summary>Analytics recording, retention, bounds, and privacy (the <c>Analytics</c> block).</summary>
        public AnalyticsSettings Analytics { get; set; } = new AnalyticsSettings();

        /// <summary>The SMB listener (the <c>Smb</c> block), without the account key. Its protocol entry is <c>SMB</c> with scheme <c>smb</c>.</summary>
        public SmbSettings Smb { get; set; } = new SmbSettings();

        /// <summary>The NFS listeners (the <c>Nfs</c> block), without the file handle secret.</summary>
        public NfsSettings Nfs { get; set; } = new NfsSettings();

        /// <summary>How file content, folders, and locks are kept (the <c>Files</c> block).</summary>
        public FilesSettings Files { get; set; } = new FilesSettings();

        /// <summary>After an update, the settings (by settings-file path, for example <c>Storage.Memory.EvictionPolicy</c>) that took effect at once. Empty on a read.</summary>
        public List<string> AppliedLive
        {
            get
            {
                return _AppliedLive;
            }
            set
            {
                _AppliedLive = value ?? new List<string>();
            }
        }

        /// <summary>After an update, the settings that apply at the next start. Empty on a read.</summary>
        public List<string> RestartRequired
        {
            get
            {
                return _RestartRequired;
            }
            set
            {
                _RestartRequired = value ?? new List<string>();
            }
        }

        /// <summary>Data-loss notices for a mode switch (D14). Empty otherwise.</summary>
        public List<string> Warnings
        {
            get
            {
                return _Warnings;
            }
            set
            {
                _Warnings = value ?? new List<string>();
            }
        }

        /// <summary>Names of the settings that have one value for the whole cluster. This controller alone cannot change them. See <see cref="ClusterSettings"/>.</summary>
        public List<string> SetForCluster
        {
            get
            {
                return _SetForCluster;
            }
            set
            {
                _SetForCluster = value ?? new List<string>();
            }
        }

        /// <summary>After <see cref="PepperXRestClient.UpdateClusterSettingsAsync"/>, the settings of the cluster and which controllers use them. Null otherwise.</summary>
        public ClusterSettings? Cluster { get; set; } = null;

        #endregion

        #region Private-Members

        private List<ProtocolSettings> _Protocols = new List<ProtocolSettings>();
        private List<string> _AppliedLive = new List<string>();
        private List<string> _RestartRequired = new List<string>();
        private List<string> _Warnings = new List<string>();
        private List<string> _SetForCluster = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty settings.
        /// </summary>
        public ServerSettings()
        {
        }

        #endregion
    }
}
