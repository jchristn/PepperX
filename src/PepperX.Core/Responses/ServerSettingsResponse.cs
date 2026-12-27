namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Settings;

    /// <summary>
    /// Non-secret view of a node's configuration, for administrative dashboards.
    /// Credentials are deliberately absent: the settings file holds a database password and S3 static
    /// keys, and neither is required to answer "how is this node configured".
    /// </summary>
    public class ServerSettingsResponse
    {
        #region Public-Members

        /// <summary>
        /// Protocol listeners and their configuration. Never null.
        /// </summary>
        public List<ProtocolEndpoint> Protocols
        {
            get
            {
                return _Protocols;
            }
            set
            {
                _Protocols = value ?? new List<ProtocolEndpoint>();
            }
        }

        /// <summary>
        /// Storage driver in use.
        /// </summary>
        public string StorageDriver { get; set; } = String.Empty;

        /// <summary>
        /// Path of the first volume, when this controller hosts its storage node in-process. Null otherwise.
        /// </summary>
        public string? StorageDirectory { get; set; } = null;

        /// <summary>
        /// Whether checksums are verified on every read.
        /// </summary>
        public bool VerifyChecksumOnRead { get; set; } = false;

        /// <summary>
        /// Longest key in bytes (<c>Storage.MaxKeyBytes</c>, 1 to 2048): object writes in both modes, and every
        /// command that creates or renames a key in Durable mode.
        /// </summary>
        public int MaxKeyBytes { get; set; } = 1024;

        /// <summary>
        /// Database engine in use.
        /// </summary>
        public string DatabaseType { get; set; } = String.Empty;

        /// <summary>
        /// Database hostname.
        /// </summary>
        public string DatabaseHostname { get; set; } = String.Empty;

        /// <summary>
        /// Database port.
        /// </summary>
        public int DatabasePort { get; set; } = 0;

        /// <summary>
        /// Database name.
        /// </summary>
        public string DatabaseName { get; set; } = String.Empty;

        /// <summary>
        /// Identifier this node registers under in the cluster.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// How deletes coordinate with in-flight reads across nodes.
        /// </summary>
        public string DeleteCoordinationMode { get; set; } = String.Empty;

        /// <summary>
        /// Whether request history is being captured.
        /// </summary>
        public bool RequestHistoryEnabled { get; set; } = true;

        /// <summary>
        /// Days of request history retained.
        /// </summary>
        public int RequestHistoryRetentionDays { get; set; } = 0;

        /// <summary>
        /// Maximum captured request-body size, in bytes.
        /// </summary>
        public int RequestHistoryMaxRequestBodyBytes { get; set; } = 0;

        /// <summary>
        /// Maximum captured response-body size, in bytes.
        /// </summary>
        public int RequestHistoryMaxResponseBodyBytes { get; set; } = 0;

        /// <summary>
        /// Minimum log severity emitted.
        /// </summary>
        public string LogMinimumSeverity { get; set; } = String.Empty;

        /// <summary>
        /// The mode the settings select (D23). After an update that switches modes this is the mode of the next
        /// start, not the running one.
        /// </summary>
        public string Mode { get; set; } = String.Empty;

        /// <summary>
        /// Memory mode: the memory limit in bytes (<c>0</c> derives it from available memory).
        /// </summary>
        public long MemoryMaxMemoryBytes { get; set; } = 0;

        /// <summary>
        /// Memory mode: the eviction policy by its Redis name.
        /// </summary>
        public string MemoryEvictionPolicy { get; set; } = String.Empty;

        /// <summary>
        /// The <c>Storage.Memory</c> block (section 4): limit, eviction policy and sampling, object cap, active expiry,
        /// and lock stripes. Used in Memory mode; stored and reported in Durable mode.
        /// </summary>
        public MemoryStorageSettings Memory
        {
            get
            {
                return _Memory;
            }
            set
            {
                _Memory = value ?? new MemoryStorageSettings();
            }
        }

        /// <summary>
        /// The structured-value <c>Storage</c> settings (section 4).
        /// </summary>
        public StructuredValueSettingsView StructuredValues
        {
            get
            {
                return _StructuredValues;
            }
            set
            {
                _StructuredValues = value ?? new StructuredValueSettingsView();
            }
        }

        /// <summary>
        /// The S3 settings and the user metadata limit (S3_IMPROVEMENTS_PLAN.md S23.4). No credentials.
        /// </summary>
        public S3SettingsView S3
        {
            get
            {
                return _S3;
            }
            set
            {
                _S3 = value ?? new S3SettingsView();
            }
        }

        /// <summary>
        /// The RESP data-type settings (section 4): keyspace notifications, transactions, pub/sub, and streams.
        /// </summary>
        public RespDataTypeSettingsView RespDataTypes
        {
            get
            {
                return _RespDataTypes;
            }
            set
            {
                _RespDataTypes = value ?? new RespDataTypeSettingsView();
            }
        }

        /// <summary>
        /// The <c>Storage.Distributed</c> settings of this controller, without the cluster key.
        /// </summary>
        public DistributedStorageSettingsView Distributed { get; set; } = new DistributedStorageSettingsView();

        /// <summary>
        /// The <c>Snapshots</c> settings.
        /// </summary>
        public PepperX.Core.Settings.SnapshotSettings Snapshots { get; set; } = new PepperX.Core.Settings.SnapshotSettings();

        /// <summary>
        /// The <c>Files</c> settings: inline content, piece lists, manifest records, and default POSIX attributes.
        /// </summary>
        public PepperX.Core.Settings.FilesSettings Files { get; set; } = new PepperX.Core.Settings.FilesSettings();

        /// <summary>
        /// The <c>Nfs</c> section: NFS on this controller. The filehandle secret is never shown.
        /// </summary>
        public PepperX.Core.Settings.NfsSettings Nfs { get; set; } = new PepperX.Core.Settings.NfsSettings();

        /// <summary>
        /// SMB settings (archive/FILE_PROTOCOLS_PLAN.md FP8.4), without the account key.
        /// </summary>
        public SmbSettingsView Smb { get; set; } = new SmbSettingsView();

        /// <summary>
        /// The <c>Resp.Scripting</c> settings: Lua scripts and functions.
        /// </summary>
        public ScriptingSettingsView Scripting
        {
            get
            {
                return _Scripting;
            }
            set
            {
                _Scripting = value ?? new ScriptingSettingsView();
            }
        }

        /// <summary>
        /// <c>RequestHistory.MemoryMaxEntries</c>: the Memory-mode request history ring buffer (D24).
        /// </summary>
        public int RequestHistoryMemoryMaxEntries { get; set; } = 0;

        /// <summary>
        /// The <c>Analytics</c> block (M25.8): recorder, tiers, retention, bounds, and capture options.
        /// </summary>
        public AnalyticsSettingsView Analytics
        {
            get
            {
                return _Analytics;
            }
            set
            {
                _Analytics = value ?? new AnalyticsSettingsView();
            }
        }

        /// <summary>
        /// After an update: the settings that changed and took effect at once, by their settings-file path (for example <c>Storage.Memory.EvictionPolicy</c>).
        /// </summary>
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

        /// <summary>
        /// After an update: the settings that changed and take effect at the next start.
        /// </summary>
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

        /// <summary>
        /// Warnings about the update: a mode switch and the data it discards (D14). Settings that wait for a restart are listed in <see cref="RestartRequired"/>.
        /// </summary>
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

        /// <summary>
        /// Names of the settings that have one value for the whole cluster, as <c>PUT /v1.0/admin/settings</c> spells them. This controller alone cannot change them.
        /// </summary>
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

        /// <summary>
        /// After an update with <c>scope=cluster</c>: the settings of the cluster, and which controllers use them. Null otherwise.
        /// </summary>
        public ClusterSettingsResponse? Cluster { get; set; } = null;

        #endregion

        #region Private-Members

        private List<ProtocolEndpoint> _Protocols = new List<ProtocolEndpoint>();
        private List<string> _SetForCluster = new List<string>();
        private List<string> _Warnings = new List<string>();
        private List<string> _AppliedLive = new List<string>();
        private List<string> _RestartRequired = new List<string>();
        private MemoryStorageSettings _Memory = new MemoryStorageSettings();
        private StructuredValueSettingsView _StructuredValues = new StructuredValueSettingsView();
        private RespDataTypeSettingsView _RespDataTypes = new RespDataTypeSettingsView();
        private ScriptingSettingsView _Scripting = new ScriptingSettingsView();
        private S3SettingsView _S3 = new S3SettingsView();
        private AnalyticsSettingsView _Analytics = new AnalyticsSettingsView();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty settings response.
        /// </summary>
        public ServerSettingsResponse()
        {
        }

        /// <summary>
        /// Build a redacted response from a node's settings.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="nodeId">Resolved node identifier.</param>
        /// <returns>Settings response.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public static ServerSettingsResponse FromSettings(PepperXSettings settings, string nodeId)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            ServerSettingsResponse ret = new ServerSettingsResponse
            {
                StorageDriver = settings.Storage.Driver.ToString(),
                StorageDirectory = settings.GetMode() == PepperX.Core.Enums.ServerModeEnum.Durable && settings.Storage.Distributed.Seeds.Count == 0 && settings.Storage.Distributed.InProcessStorageNode.Volumes.Count > 0 ? settings.Storage.Distributed.InProcessStorageNode.Volumes[0].Path : null,
                VerifyChecksumOnRead = settings.Storage.VerifyChecksumOnRead,
                MaxKeyBytes = settings.Storage.MaxKeyBytes,
                DatabaseType = settings.Database.Type.ToString(),
                DatabaseHostname = settings.Database.Hostname,
                DatabasePort = settings.Database.Port,
                DatabaseName = settings.Database.DatabaseName,
                NodeId = nodeId ?? String.Empty,
                DeleteCoordinationMode = settings.Cluster.DeleteCoordinationMode.ToString(),
                Mode = settings.GetMode().ToString(),
                MemoryMaxMemoryBytes = settings.Storage.Memory.MaxMemoryBytes,
                MemoryEvictionPolicy = settings.Storage.Memory.EvictionPolicy,
                RequestHistoryEnabled = settings.RequestHistory.Enabled,
                RequestHistoryRetentionDays = settings.RequestHistory.RetentionDays,
                RequestHistoryMaxRequestBodyBytes = settings.RequestHistory.MaxRequestBodyBytes,
                RequestHistoryMaxResponseBodyBytes = settings.RequestHistory.MaxResponseBodyBytes,
                LogMinimumSeverity = settings.Logging.MinimumSeverity,
                Memory = settings.Storage.Memory.Clone(),
                Distributed = DistributedStorageSettingsView.FromSettings(settings.Storage.Distributed),
                Snapshots = settings.Snapshots.Clone(),
                Files = settings.Files.Clone(),
                Nfs = settings.Nfs.Clone(),
                Smb = SmbSettingsView.FromSettings(settings.Smb),
                StructuredValues = StructuredValueSettingsView.FromSettings(settings.Storage),
                RespDataTypes = RespDataTypeSettingsView.FromSettings(settings.Resp),
                Scripting = ScriptingSettingsView.FromSettings(settings.Resp.Scripting),
                S3 = S3SettingsView.FromSettings(settings),
                RequestHistoryMemoryMaxEntries = settings.RequestHistory.MemoryMaxEntries,
                Analytics = AnalyticsSettingsView.FromSettings(settings.Analytics)
            };

            ret.Protocols.Add(new ProtocolEndpoint("REST", settings.Rest.Enabled, settings.Rest.Hostname, settings.Rest.Port, settings.Rest.Ssl ? "https" : "http", settings.PublicPorts.Rest));
            ret.Protocols.Add(new ProtocolEndpoint("S3", settings.S3.Enabled, settings.S3.Hostname, settings.S3.Port, settings.S3.Ssl ? "https" : "http", settings.PublicPorts.S3));
            ret.Protocols.Add(new ProtocolEndpoint("RESP", settings.Resp.Enabled, settings.Rest.Hostname, settings.Resp.Port, "redis", settings.PublicPorts.Resp));
            ret.Protocols.Add(new ProtocolEndpoint("WebSockets", settings.Websocket.Enabled, settings.Websocket.Hostname, settings.Websocket.Port, "ws", settings.PublicPorts.Websocket));
            ret.Protocols.Add(new ProtocolEndpoint("MCP", settings.Mcp.Enabled, settings.Mcp.Hostname, settings.Mcp.HttpPort, "http", settings.PublicPorts.McpHttp));
            ret.Protocols.Add(new ProtocolEndpoint("NFS", settings.Nfs.Enabled, settings.Nfs.Hostname, settings.Nfs.Port, "nfs", settings.PublicPorts.Nfs));
            ret.Protocols.Add(new ProtocolEndpoint("MOUNT", settings.Nfs.Enabled && settings.Nfs.EnableV3, settings.Nfs.Hostname, settings.Nfs.MountPort, "mount", settings.PublicPorts.NfsMount));
            ret.Protocols.Add(new ProtocolEndpoint("SMB", settings.Smb.Enabled, settings.Smb.Hostname, settings.Smb.Port, "smb", settings.PublicPorts.Smb));

            return ret;
        }

        #endregion
    }
}
