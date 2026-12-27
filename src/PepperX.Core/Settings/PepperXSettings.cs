namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Root application settings aggregating every subsystem. All sub-settings are non-null.
    /// </summary>
    public class PepperXSettings
    {
        #region Public-Members

        /// <summary>
        /// UTC time the settings file was created.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Logging settings. Never null.
        /// </summary>
        public LoggingSettings Logging
        {
            get
            {
                return _Logging;
            }
            set
            {
                _Logging = value ?? new LoggingSettings();
            }
        }

        /// <summary>
        /// Database settings. Never null.
        /// </summary>
        public DatabaseSettings Database
        {
            get
            {
                return _Database;
            }
            set
            {
                _Database = value ?? new DatabaseSettings();
            }
        }

        /// <summary>
        /// Storage settings. Never null.
        /// </summary>
        public StorageSettings Storage
        {
            get
            {
                return _Storage;
            }
            set
            {
                _Storage = value ?? new StorageSettings();
            }
        }

        /// <summary>
        /// Cluster settings. Never null.
        /// </summary>
        public ClusterSettings Cluster
        {
            get
            {
                return _Cluster;
            }
            set
            {
                _Cluster = value ?? new ClusterSettings();
            }
        }

        /// <summary>
        /// Object expiry and sweeper settings. Never null.
        /// </summary>
        public ExpirySettings Expiry
        {
            get
            {
                return _Expiry;
            }
            set
            {
                _Expiry = value ?? new ExpirySettings();
            }
        }

        /// <summary>
        /// Backup retention settings (D37). Never null.
        /// </summary>
        public BackupSettings Backups
        {
            get
            {
                return _Backups;
            }
            set
            {
                _Backups = value ?? new BackupSettings();
            }
        }

        /// <summary>
        /// Container snapshots and clones. Never null.
        /// </summary>
        public SnapshotSettings Snapshots
        {
            get
            {
                return _Snapshots;
            }
            set
            {
                _Snapshots = value ?? new SnapshotSettings();
            }
        }

        /// <summary>
        /// The unified storage model: inline content, piece lists, manifest records, and default POSIX attributes. Never
        /// null.
        /// </summary>
        public FilesSettings Files
        {
            get
            {
                return _Files;
            }
            set
            {
                _Files = value ?? new FilesSettings();
            }
        }

        /// <summary>
        /// The unified job framework: leases, polling, retries, retention, and schedules (archive/FILE_PROTOCOLS_PLAN.md F27). Never null.
        /// </summary>
        public JobsSettings Jobs
        {
            get
            {
                return _Jobs;
            }
            set
            {
                _Jobs = value ?? new JobsSettings();
            }
        }

        /// <summary>
        /// NFS on a node (FP7): listeners, versions, TLS, PROXY protocol, limits, and the grace period after a node holding
        /// NFS state fails. Never null.
        /// </summary>
        public NfsSettings Nfs
        {
            get
            {
                return _Nfs;
            }
            set
            {
                _Nfs = value ?? new NfsSettings();
            }
        }

        /// <summary>
        /// SMB on a controller (FP8): the listener, dialects, guest access, and accounts defined in settings. Never null.
        /// </summary>
        public SmbSettings Smb
        {
            get
            {
                return _Smb;
            }
            set
            {
                _Smb = value ?? new SmbSettings();
            }
        }

        /// <summary>
        /// Object change notification settings. Never null.
        /// </summary>
        public NotificationSettings Notifications
        {
            get
            {
                return _Notifications;
            }
            set
            {
                _Notifications = value ?? new NotificationSettings();
            }
        }

        /// <summary>
        /// REST listener settings. Never null.
        /// </summary>
        public RestSettings Rest
        {
            get
            {
                return _Rest;
            }
            set
            {
                _Rest = value ?? new RestSettings();
            }
        }

        /// <summary>
        /// The ports clients connect to, where they differ from the listeners' own (<see cref="PublicPortSettings"/>). Never null.
        /// </summary>
        public PublicPortSettings PublicPorts
        {
            get
            {
                return _PublicPorts;
            }
            set
            {
                _PublicPorts = value ?? new PublicPortSettings();
            }
        }

        /// <summary>
        /// S3 listener settings. Never null.
        /// </summary>
        public S3Settings S3
        {
            get
            {
                return _S3;
            }
            set
            {
                _S3 = value ?? new S3Settings();
            }
        }

        /// <summary>
        /// RESP listener settings. Never null.
        /// </summary>
        public RespSettings Resp
        {
            get
            {
                return _Resp;
            }
            set
            {
                _Resp = value ?? new RespSettings();
            }
        }

        /// <summary>
        /// WebSockets listener settings. Never null.
        /// </summary>
        public WebsocketSettings Websocket
        {
            get
            {
                return _Websocket;
            }
            set
            {
                _Websocket = value ?? new WebsocketSettings();
            }
        }

        /// <summary>
        /// MCP listener settings. Never null.
        /// </summary>
        public McpSettings Mcp
        {
            get
            {
                return _Mcp;
            }
            set
            {
                _Mcp = value ?? new McpSettings();
            }
        }

        /// <summary>
        /// Request history settings. Never null.
        /// </summary>
        public RequestHistorySettings RequestHistory
        {
            get
            {
                return _RequestHistory;
            }
            set
            {
                _RequestHistory = value ?? new RequestHistorySettings();
            }
        }

        /// <summary>
        /// Telemetry (OpenTelemetry metrics, traces, logs) settings. Never null.
        /// </summary>
        public TelemetrySettings Telemetry
        {
            get
            {
                return _Telemetry;
            }
            set
            {
                _Telemetry = value ?? new TelemetrySettings();
            }
        }

        /// <summary>
        /// Analytics settings (D41, M25.8): the request recorder, rollup tiers and retention, bounds, and capture
        /// options. Never null.
        /// </summary>
        public AnalyticsSettings Analytics
        {
            get
            {
                return _Analytics;
            }
            set
            {
                _Analytics = value ?? new AnalyticsSettings();
            }
        }

        #endregion

        #region Private-Members

        private AnalyticsSettings _Analytics = new AnalyticsSettings();
        private LoggingSettings _Logging = new LoggingSettings();
        private DatabaseSettings _Database = new DatabaseSettings();
        private StorageSettings _Storage = new StorageSettings();
        private ClusterSettings _Cluster = new ClusterSettings();
        private ExpirySettings _Expiry = new ExpirySettings();
        private BackupSettings _Backups = new BackupSettings();
        private SnapshotSettings _Snapshots = new SnapshotSettings();
        private FilesSettings _Files = new FilesSettings();
        private JobsSettings _Jobs = new JobsSettings();
        private NfsSettings _Nfs = new NfsSettings();
        private SmbSettings _Smb = new SmbSettings();
        private NotificationSettings _Notifications = new NotificationSettings();
        private RestSettings _Rest = new RestSettings();
        private PublicPortSettings _PublicPorts = new PublicPortSettings();
        private S3Settings _S3 = new S3Settings();
        private RespSettings _Resp = new RespSettings();
        private WebsocketSettings _Websocket = new WebsocketSettings();
        private McpSettings _Mcp = new McpSettings();
        private RequestHistorySettings _RequestHistory = new RequestHistorySettings();
        private TelemetrySettings _Telemetry = new TelemetrySettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate default settings.
        /// </summary>
        public PepperXSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The deployment mode these settings select: <see cref="ServerModeEnum.Memory"/> when both
        /// <c>Storage.Driver</c> and <c>Database.Type</c> are Memory, otherwise
        /// <see cref="ServerModeEnum.Durable"/>. A mixed pair is reported by <see cref="ValidateMode"/>.
        /// </summary>
        /// <returns>Server mode.</returns>
        public ServerModeEnum GetMode()
        {
            bool memoryStorage = _Storage.Driver == StorageDriverTypeEnum.Memory;
            bool memoryDatabase = _Database.Type == DatabaseTypeEnum.Memory;
            return memoryStorage && memoryDatabase ? ServerModeEnum.Memory : ServerModeEnum.Durable;
        }

        /// <summary>
        /// Select a mode by setting both <c>Storage.Driver</c> and <c>Database.Type</c>.
        /// </summary>
        /// <param name="mode">Mode to select.</param>
        public void SetMode(ServerModeEnum mode)
        {
            if (mode == ServerModeEnum.Memory)
            {
                _Storage.Driver = StorageDriverTypeEnum.Memory;
                _Database.Type = DatabaseTypeEnum.Memory;
            }
            else
            {
                _Storage.Driver = StorageDriverTypeEnum.Distributed;
                _Database.Type = DatabaseTypeEnum.Postgresql;
            }
        }

        /// <summary>
        /// Check that <c>Storage.Driver</c> and <c>Database.Type</c> form a valid pair: Memory with Memory
        /// (Memory mode) or Distributed with Postgresql (Durable mode). A mixed pair is refused so a durable node
        /// can never be switched to memory by editing one field.
        /// </summary>
        /// <param name="error">One-line reason naming the fix, when the result is false.</param>
        /// <returns>True when the pair is valid.</returns>
        public bool ValidateMode(out string? error)
        {
            bool memoryStorage = _Storage.Driver == StorageDriverTypeEnum.Memory;
            bool memoryDatabase = _Database.Type == DatabaseTypeEnum.Memory;
            if (_Storage.Driver == StorageDriverTypeEnum.Disk)
            {
                error = "Storage.Driver is Disk, which this version no longer runs. Stop every controller, run \"dotnet PepperX.Server.dll convert-storage\", then set Storage.Driver to Distributed.";
                return false;
            }
            if (memoryStorage == memoryDatabase)
            {
                error = null;
                return true;
            }

            error = "Storage.Driver is " + _Storage.Driver + " but Database.Type is " + _Database.Type
                + ": set both to Memory for Memory mode, or Storage.Driver to Distributed and Database.Type to Postgresql for Durable mode (or set PEPPERX_MODE to Memory or Durable).";
            return false;
        }

        /// <summary>
        /// Validate the mode and every block that has cross-field rules.
        /// </summary>
        /// <param name="error">One-line reason naming the field, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            if (!ValidateMode(out error)) return false;
            if (!_Storage.Memory.Validate(_Storage.MaxObjectBytes, out error)) return false;
            if (_Storage.Driver == StorageDriverTypeEnum.Distributed && !_Storage.Distributed.Validate(out error)) return false;
            if (!_Rest.Validate(out error)) return false;
            if (!_S3.Validate(out error)) return false;
            if (!_Websocket.Validate(out error)) return false;
            if (!_Resp.Validate(out error)) return false;
            if (!_Mcp.Validate(out error)) return false;
            if (!_Backups.Validate(out error)) return false;
            if (!_Snapshots.Validate(out error)) return false;
            if (!_Files.Validate(out error)) return false;
            if (!_Jobs.Validate(out error)) return false;
            if (!_Nfs.Validate(out error)) return false;
            if (!_Smb.Validate(out error)) return false;
            if (!ValidateFilePorts(out error)) return false;
            if (!_Analytics.Validate(out error)) return false;
            error = null;
            return true;
        }

        /// <summary>
        /// Check that no NFS or SMB port is one of another enabled listener's. A controller refuses to start with such ports.
        /// </summary>
        /// <param name="error">One-line reason naming both settings, when the result is false.</param>
        /// <returns>True when the ports are free of each other.</returns>
        public bool ValidateFilePorts(out string? error)
        {
            error = null;
            List<KeyValuePair<string, int>> others = new List<KeyValuePair<string, int>>();
            if (_Rest.Enabled) others.Add(new KeyValuePair<string, int>("Rest.Port", _Rest.Port));
            if (_S3.Enabled) others.Add(new KeyValuePair<string, int>("S3.Port", _S3.Port));
            if (_Resp.Enabled) others.Add(new KeyValuePair<string, int>("Resp.Port", _Resp.Port));
            if (_Websocket.Enabled) others.Add(new KeyValuePair<string, int>("Websocket.Port", _Websocket.Port));
            if (_Mcp.Enabled)
            {
                others.Add(new KeyValuePair<string, int>("Mcp.HttpPort", _Mcp.HttpPort));
                others.Add(new KeyValuePair<string, int>("Mcp.TcpPort", _Mcp.TcpPort));
            }
            List<KeyValuePair<string, int>> files = _Nfs.ListenerPorts();
            if (_Smb.Enabled) files.Add(new KeyValuePair<string, int>("Smb.Port", _Smb.Port));
            foreach (KeyValuePair<string, int> file in files)
            {
                foreach (KeyValuePair<string, int> other in others)
                {
                    if (file.Value != other.Value) continue;
                    error = file.Key + " " + file.Value + " is already used by " + other.Key + ". Choose another port for one of them.";
                    return false;
                }
                others.Add(file);
            }
            return true;
        }

        #endregion
    }
}
