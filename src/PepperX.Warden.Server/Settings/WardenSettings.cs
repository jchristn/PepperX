namespace PepperX.Warden.Server.Settings
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Database;

    /// <summary>
    /// Root of <c>warden.json</c>. Every section is never null.
    /// </summary>
    public class WardenSettings
    {
        /// <summary>
        /// Management API listener.
        /// </summary>
        public ManagementSettings Management { get { return _Management; } set { _Management = value ?? new ManagementSettings(); } }

        /// <summary>
        /// Client-facing data-plane listeners.
        /// </summary>
        public DataPlaneSettings DataPlane { get { return _DataPlane; } set { _DataPlane = value ?? new DataPlaneSettings(); } }

        /// <summary>
        /// PepperX nodes.
        /// </summary>
        public BackendSettings Backend { get { return _Backend; } set { _Backend = value ?? new BackendSettings(); } }

        /// <summary>
        /// Warden's database.
        /// </summary>
        public DatabaseSettings Database { get { return _Database; } set { _Database = value ?? new DatabaseSettings(); } }

        /// <summary>
        /// Authentication keys and limits.
        /// </summary>
        public AuthSettings Auth { get { return _Auth; } set { _Auth = value ?? new AuthSettings(); } }

        /// <summary>
        /// Security switches.
        /// </summary>
        public SecuritySettings Security { get { return _Security; } set { _Security = value ?? new SecuritySettings(); } }

        /// <summary>
        /// Container namespace.
        /// </summary>
        public NamespaceSettings Namespace { get { return _Namespace; } set { _Namespace = value ?? new NamespaceSettings(); } }

        /// <summary>
        /// Shared state between replicas.
        /// </summary>
        public SharedStateSettings SharedState { get { return _SharedState; } set { _SharedState = value ?? new SharedStateSettings(); } }

        /// <summary>
        /// Request history.
        /// </summary>
        public WardenRequestHistorySettings RequestHistory { get { return _RequestHistory; } set { _RequestHistory = value ?? new WardenRequestHistorySettings(); } }

        /// <summary>
        /// Audit retention.
        /// </summary>
        public AuditSettings Audit { get { return _Audit; } set { _Audit = value ?? new AuditSettings(); } }

        /// <summary>
        /// Logging.
        /// </summary>
        public WardenLoggingSettings Logging { get { return _Logging; } set { _Logging = value ?? new WardenLoggingSettings(); } }

        /// <summary>
        /// Telemetry export.
        /// </summary>
        public WardenTelemetrySettings Telemetry { get { return _Telemetry; } set { _Telemetry = value ?? new WardenTelemetrySettings(); } }

        /// <summary>
        /// Graceful shutdown.
        /// </summary>
        public ShutdownSettings Shutdown { get { return _Shutdown; } set { _Shutdown = value ?? new ShutdownSettings(); } }

        /// <summary>
        /// First-run bootstrap of the default account, tenant, and administrator. Never null.
        /// </summary>
        public BootstrapSettings Bootstrap { get { return _Bootstrap; } set { _Bootstrap = value ?? new BootstrapSettings(); } }

        /// <summary>
        /// Lua scripts and functions over RESP. Never null.
        /// </summary>
        public ScriptingSettings Scripting { get { return _Scripting; } set { _Scripting = value ?? new ScriptingSettings(); } }

        /// <summary>
        /// File protocols through Warden, system-wide: the NFS and SMB methods tenants may use, mode bits, and the POSIX id
        /// range (archive/FILE_PROTOCOLS_PLAN.md FP9, FP10). Live. Never null.
        /// </summary>
        public FilesSettings Files { get { return _Files; } set { _Files = value ?? new FilesSettings(); } }

        /// <summary>
        /// Settings paths set by environment variables (for example <c>Database.Type</c>), reported by the settings
        /// API. Not stored in the file. Never null.
        /// </summary>
        [JsonIgnore]
        public List<string> OverriddenFields { get; } = new List<string>();

        private ManagementSettings _Management = new ManagementSettings();
        private DataPlaneSettings _DataPlane = new DataPlaneSettings();
        private BackendSettings _Backend = new BackendSettings();
        private DatabaseSettings _Database = new DatabaseSettings();
        private AuthSettings _Auth = new AuthSettings();
        private SecuritySettings _Security = new SecuritySettings();
        private NamespaceSettings _Namespace = new NamespaceSettings();
        private SharedStateSettings _SharedState = new SharedStateSettings();
        private WardenRequestHistorySettings _RequestHistory = new WardenRequestHistorySettings();
        private AuditSettings _Audit = new AuditSettings();
        private WardenLoggingSettings _Logging = new WardenLoggingSettings();
        private WardenTelemetrySettings _Telemetry = new WardenTelemetrySettings();
        private ShutdownSettings _Shutdown = new ShutdownSettings();
        private BootstrapSettings _Bootstrap = new BootstrapSettings();
        private ScriptingSettings _Scripting = new ScriptingSettings();
        private FilesSettings _Files = new FilesSettings();
    }
}
