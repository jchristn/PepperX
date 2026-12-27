namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.Helpers;
    using PepperX.StorageNode.Core.Settings;

    /// <summary>
    /// Loads, persists, and environment-overrides <see cref="PepperXSettings"/>. Loading order is: JSON file
    /// (created with defaults if missing), then environment variable overrides.
    /// </summary>
    public static class SettingsManager
    {
        #region Private-Members

        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private static readonly string _DefaultSettingsFile = "pepperx.json";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Load settings from a file (creating a default file if it does not exist), then apply environment
        /// overrides.
        /// </summary>
        /// <param name="path">
        /// Settings file path. When null, the <c>PEPPERX_SETTINGS_FILE</c> environment variable is used, then
        /// "pepperx.json".
        /// </param>
        /// <returns>Loaded and overridden settings.</returns>
        public static PepperXSettings Load(string? path = null)
        {
            return Load(path, new List<string>());
        }

        /// <summary>
        /// Load the settings, and say what is in the file but has no effect.
        /// </summary>
        /// <param name="path">Settings file path, or null as in <see cref="Load(string?)"/>.</param>
        /// <param name="problems">Gets one sentence for each name that is not a setting, and each number that is out of range.</param>
        /// <returns>Settings.</returns>
        /// <exception cref="ArgumentException">The file cannot be read, or an environment variable is not valid.</exception>
        public static PepperXSettings Load(string? path, List<string> problems)
        {
            ArgumentNullException.ThrowIfNull(problems);
            string resolved = ResolvePath(path);

            PepperXSettings settings;
            if (File.Exists(resolved))
            {
                string json = File.ReadAllText(resolved);
                try
                {
                    settings = _Serializer.DeserializeJson<PepperXSettings>(json) ?? new PepperXSettings();
                    problems.AddRange(SettingsFileCheck.Find(json, settings));
                }
                catch (JsonException e)
                {
                    string place = (e.Path == null || e.Path == "$" ? String.Empty : " at " + e.Path) + (e.LineNumber.HasValue ? ", line " + (e.LineNumber + 1) : String.Empty);
                    throw new ArgumentException("the settings file '" + resolved + "' cannot be read" + place + ": " + FirstSentenceOf(e.Message), e);
                }
            }
            else
            {
                settings = new PepperXSettings();
                Save(settings, resolved);
            }

            ApplyEnvironmentOverrides(settings);
            return settings;
        }

        /// <summary>
        /// Persist settings to a file.
        /// </summary>
        /// <param name="settings">Settings to persist.</param>
        /// <param name="path">Destination file path.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null or <paramref name="path"/> is empty.</exception>
        public static void Save(PepperXSettings settings, string path)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));

            // Written durably: a crash mid-save leaves the old settings or the new ones, never a truncated file.
            string json = _Serializer.SerializeJson(settings, true) ?? "{}";
            DurableFile.WriteAllText(path, json);
        }

        /// <summary>
        /// Apply environment variable overrides to a settings instance in place.
        /// </summary>
        /// <param name="settings">Settings to override.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="ArgumentException"><c>PEPPERX_MODE</c> or <c>PEPPERX_MEMORY_EVICTION_POLICY</c> is not a known value,
        /// <c>PEPPERX_MEMORY_MAX_BYTES</c> or <c>PEPPERX_MAX_JSON_DOCUMENT_BYTES</c> is not a whole number,
        /// <c>PEPPERX_S3_ALLOW_ANONYMOUS</c> or <c>PEPPERX_S3_BEHIND_WARDEN</c> is not true or false, or
        /// <c>PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD</c> is not valid.</exception>
        public static void ApplyEnvironmentOverrides(PepperXSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            string? mode = Environment.GetEnvironmentVariable("PEPPERX_MODE");
            if (!String.IsNullOrWhiteSpace(mode))
            {
                ServerModeEnum parsedMode;
                if (!Enum.TryParse(mode.Trim(), ignoreCase: true, out parsedMode) || !Enum.IsDefined(typeof(ServerModeEnum), parsedMode))
                {
                    throw new ArgumentException("PEPPERX_MODE '" + mode + "' is not valid: use Memory or Durable.");
                }
                settings.SetMode(parsedMode);
            }

            string? memoryMax = Environment.GetEnvironmentVariable("PEPPERX_MEMORY_MAX_BYTES");
            if (!String.IsNullOrEmpty(memoryMax))
            {
                long parsedMax;
                if (!Int64.TryParse(memoryMax, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedMax))
                {
                    throw new ArgumentException("PEPPERX_MEMORY_MAX_BYTES '" + memoryMax + "' is not a whole number of bytes.");
                }
                settings.Storage.Memory.MaxMemoryBytes = parsedMax;
            }

            string? jsonMax = Environment.GetEnvironmentVariable("PEPPERX_MAX_JSON_DOCUMENT_BYTES");
            if (!String.IsNullOrEmpty(jsonMax))
            {
                long parsedJsonMax;
                if (!Int64.TryParse(jsonMax, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedJsonMax))
                {
                    throw new ArgumentException("PEPPERX_MAX_JSON_DOCUMENT_BYTES '" + jsonMax + "' is not a whole number of bytes.");
                }
                settings.Storage.MaxJsonDocumentBytes = parsedJsonMax;
            }

            string? evictionPolicy = Environment.GetEnvironmentVariable("PEPPERX_MEMORY_EVICTION_POLICY");
            if (!String.IsNullOrWhiteSpace(evictionPolicy))
            {
                EvictionPolicyEnum parsedPolicy;
                if (!PepperX.Core.Helpers.EvictionPolicyNames.TryParse(evictionPolicy, out parsedPolicy))
                {
                    throw new ArgumentException("PEPPERX_MEMORY_EVICTION_POLICY '" + evictionPolicy + "' is not a known policy.");
                }
                settings.Storage.Memory.EvictionPolicy = evictionPolicy;
            }

            string? vectorThreshold = Environment.GetEnvironmentVariable("PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD");
            if (!String.IsNullOrWhiteSpace(vectorThreshold))
            {
                int parsedThreshold;
                if (!Int32.TryParse(vectorThreshold.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedThreshold)
                    || parsedThreshold < 0 || parsedThreshold > 1000000)
                {
                    throw new ArgumentException("PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD '" + vectorThreshold + "' is not valid: use a whole number from 0 to 1000000.");
                }
                settings.Storage.VectorExactScanThreshold = parsedThreshold;
            }

            string? analyticsEnabled = Environment.GetEnvironmentVariable("PEPPERX_ANALYTICS_ENABLED");
            if (!String.IsNullOrWhiteSpace(analyticsEnabled))
            {
                string value = analyticsEnabled.Trim();
                if (value == "1" || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) settings.Analytics.Enabled = true;
                else if (value == "0" || String.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) settings.Analytics.Enabled = false;
                else throw new ArgumentException("PEPPERX_ANALYTICS_ENABLED '" + analyticsEnabled + "' is not valid: use true or false.");
            }

            string? dbHost = Environment.GetEnvironmentVariable("PEPPERX_DB_HOSTNAME");
            if (!String.IsNullOrEmpty(dbHost)) settings.Database.Hostname = dbHost;

            settings.Database.Port = OverridePort("PEPPERX_DB_PORT", settings.Database.Port);

            string? dbName = Environment.GetEnvironmentVariable("PEPPERX_DB_DATABASE");
            if (!String.IsNullOrEmpty(dbName)) settings.Database.DatabaseName = dbName;

            string? dbUser = Environment.GetEnvironmentVariable("PEPPERX_DB_USERNAME");
            if (!String.IsNullOrEmpty(dbUser)) settings.Database.Username = dbUser;

            string? dbPass = Environment.GetEnvironmentVariable("PEPPERX_DB_PASSWORD");
            if (dbPass != null) settings.Database.Password = dbPass;

            string? storageRoot = Environment.GetEnvironmentVariable("PEPPERX_STORAGE_ROOT");
            if (!String.IsNullOrEmpty(storageRoot)) settings.Storage.Disk.RootDirectory = storageRoot;

            ApplyDistributedOverrides(settings.Storage.Distributed);

            string? nodeId = Environment.GetEnvironmentVariable("PEPPERX_NODE_ID");
            if (!String.IsNullOrEmpty(nodeId)) settings.Cluster.NodeId = nodeId;

            settings.Rest.Port = OverridePort("PEPPERX_REST_PORT", settings.Rest.Port);
            settings.S3.Port = OverridePort("PEPPERX_S3_PORT", settings.S3.Port);
            settings.Resp.Port = OverridePort("PEPPERX_RESP_PORT", settings.Resp.Port);
            settings.Websocket.Port = OverridePort("PEPPERX_WS_PORT", settings.Websocket.Port);
            string? mcpHostname = Environment.GetEnvironmentVariable("PEPPERX_MCP_HOSTNAME");
            if (!String.IsNullOrWhiteSpace(mcpHostname)) settings.Mcp.Hostname = mcpHostname.Trim();
            settings.Mcp.HttpPort = OverridePort("PEPPERX_MCP_HTTP_PORT", settings.Mcp.HttpPort);
            settings.Mcp.TcpPort = OverridePort("PEPPERX_MCP_TCP_PORT", settings.Mcp.TcpPort);
            settings.PublicPorts.Rest = (int)OverrideStrict("PEPPERX_PUBLIC_REST_PORT", settings.PublicPorts.Rest, 0, 65535);
            settings.PublicPorts.S3 = (int)OverrideStrict("PEPPERX_PUBLIC_S3_PORT", settings.PublicPorts.S3, 0, 65535);
            settings.PublicPorts.Resp = (int)OverrideStrict("PEPPERX_PUBLIC_RESP_PORT", settings.PublicPorts.Resp, 0, 65535);
            settings.PublicPorts.Websocket = (int)OverrideStrict("PEPPERX_PUBLIC_WS_PORT", settings.PublicPorts.Websocket, 0, 65535);
            settings.PublicPorts.McpHttp = (int)OverrideStrict("PEPPERX_PUBLIC_MCP_HTTP_PORT", settings.PublicPorts.McpHttp, 0, 65535);
            settings.PublicPorts.Nfs = (int)OverrideStrict("PEPPERX_PUBLIC_NFS_PORT", settings.PublicPorts.Nfs, 0, 65535);
            settings.PublicPorts.NfsMount = (int)OverrideStrict("PEPPERX_PUBLIC_NFS_MOUNT_PORT", settings.PublicPorts.NfsMount, 0, 65535);
            settings.PublicPorts.Smb = (int)OverrideStrict("PEPPERX_PUBLIC_SMB_PORT", settings.PublicPorts.Smb, 0, 65535);

            string? telemetryEnabled = Environment.GetEnvironmentVariable("PEPPERX_TELEMETRY_ENABLED");
            if (!String.IsNullOrEmpty(telemetryEnabled)) settings.Telemetry.Enabled = IsTruthy(telemetryEnabled);

            string? otlpEndpoint = Environment.GetEnvironmentVariable("PEPPERX_TELEMETRY_OTLP_ENDPOINT");
            if (!String.IsNullOrEmpty(otlpEndpoint)) settings.Telemetry.OtlpEndpoint = otlpEndpoint;

            string? otlpProtocol = Environment.GetEnvironmentVariable("PEPPERX_TELEMETRY_OTLP_PROTOCOL");
            if (!String.IsNullOrEmpty(otlpProtocol)) settings.Telemetry.OtlpProtocol = otlpProtocol;

            string? sweeperEnabled = Environment.GetEnvironmentVariable("PEPPERX_EXPIRY_SWEEPER_ENABLED");
            if (!String.IsNullOrEmpty(sweeperEnabled)) settings.Expiry.SweeperEnabled = IsTruthy(sweeperEnabled);
            settings.Expiry.SweepIntervalSeconds = OverrideInt("PEPPERX_EXPIRY_SWEEP_INTERVAL_SECONDS", settings.Expiry.SweepIntervalSeconds);
            settings.Expiry.SweepBatchSize = OverrideInt("PEPPERX_EXPIRY_SWEEP_BATCH_SIZE", settings.Expiry.SweepBatchSize);

            settings.Backups.RetentionDays = OverrideInt("PEPPERX_BACKUP_RETENTION_DAYS", settings.Backups.RetentionDays);
            settings.Backups.MaxBackups = OverrideInt("PEPPERX_BACKUP_MAX_BACKUPS", settings.Backups.MaxBackups);
            settings.Snapshots.Enabled = OverrideBool("PEPPERX_SNAPSHOTS_ENABLED", settings.Snapshots.Enabled);
            settings.Snapshots.MaxPerContainer = OverrideInt("PEPPERX_SNAPSHOTS_MAX_PER_CONTAINER", settings.Snapshots.MaxPerContainer);
            settings.Snapshots.MaxCaptureStallMs = OverrideInt("PEPPERX_SNAPSHOTS_MAX_CAPTURE_STALL_MS", settings.Snapshots.MaxCaptureStallMs);
            settings.Snapshots.CaptureAttempts = OverrideInt("PEPPERX_SNAPSHOTS_CAPTURE_ATTEMPTS", settings.Snapshots.CaptureAttempts);
            settings.Snapshots.CloneCopyBatchSize = OverrideInt("PEPPERX_SNAPSHOTS_CLONE_COPY_BATCH_SIZE", settings.Snapshots.CloneCopyBatchSize);
            settings.Snapshots.ExclusiveBytesIntervalSeconds = OverrideInt("PEPPERX_SNAPSHOTS_EXCLUSIVE_BYTES_INTERVAL_SECONDS", settings.Snapshots.ExclusiveBytesIntervalSeconds);
            settings.Snapshots.StaleJobSeconds = OverrideInt("PEPPERX_SNAPSHOTS_STALE_JOB_SECONDS", settings.Snapshots.StaleJobSeconds);
            settings.Files.PieceBytes = OverrideInt("PEPPERX_FILES_PIECE_BYTES", settings.Files.PieceBytes);
            settings.Files.InlineMaxBytes = OverrideInt("PEPPERX_FILES_INLINE_MAX_BYTES", settings.Files.InlineMaxBytes);
            settings.Files.ManifestCheckpointEvery = OverrideInt("PEPPERX_FILES_MANIFEST_CHECKPOINT_EVERY", settings.Files.ManifestCheckpointEvery);
            settings.Files.DefaultFileMode = OverrideInt("PEPPERX_FILES_DEFAULT_FILE_MODE", settings.Files.DefaultFileMode);
            settings.Files.DefaultDirectoryMode = OverrideInt("PEPPERX_FILES_DEFAULT_DIRECTORY_MODE", settings.Files.DefaultDirectoryMode);
            settings.Files.DefaultUid = OverrideLong("PEPPERX_FILES_DEFAULT_UID", settings.Files.DefaultUid);
            settings.Files.DefaultGid = OverrideLong("PEPPERX_FILES_DEFAULT_GID", settings.Files.DefaultGid);
            settings.Files.FeatureCheckIntervalSeconds = OverrideInt("PEPPERX_FILES_FEATURE_CHECK_INTERVAL_SECONDS", settings.Files.FeatureCheckIntervalSeconds);
            settings.Files.EntryCacheEntries = OverrideInt("PEPPERX_FILES_ENTRY_CACHE_ENTRIES", settings.Files.EntryCacheEntries);
            settings.Files.WriteBackMaxBytes = OverrideLong("PEPPERX_FILES_WRITE_BACK_MAX_BYTES", settings.Files.WriteBackMaxBytes);
            settings.Files.WriteBackMaxAgeMs = OverrideInt("PEPPERX_FILES_WRITE_BACK_MAX_AGE_MS", settings.Files.WriteBackMaxAgeMs);
            settings.Files.CompactionMaxBytesPerSecond = OverrideLong("PEPPERX_FILES_COMPACTION_MAX_BYTES_PER_SECOND", settings.Files.CompactionMaxBytesPerSecond);
            settings.Files.LockLeaseSeconds = OverrideInt("PEPPERX_FILES_LOCK_LEASE_SECONDS", settings.Files.LockLeaseSeconds);
            settings.Files.RecallTimeoutSeconds = OverrideInt("PEPPERX_FILES_RECALL_TIMEOUT_SECONDS", settings.Files.RecallTimeoutSeconds);
            settings.Files.RenameBatchKeys = OverrideInt("PEPPERX_FILES_RENAME_BATCH_KEYS", settings.Files.RenameBatchKeys);
            settings.Files.RenameWorkers = OverrideInt("PEPPERX_FILES_RENAME_WORKERS", settings.Files.RenameWorkers);
            settings.Files.DeferredDeleteIntervalSeconds = OverrideInt("PEPPERX_FILES_DEFERRED_DELETE_INTERVAL_SECONDS", settings.Files.DeferredDeleteIntervalSeconds);
            settings.Files.DeferredDeleteBatchSize = OverrideInt("PEPPERX_FILES_DEFERRED_DELETE_BATCH_SIZE", settings.Files.DeferredDeleteBatchSize);
            settings.Files.MaxSymlinkDepth = OverrideInt("PEPPERX_FILES_MAX_SYMLINK_DEPTH", settings.Files.MaxSymlinkDepth);
            settings.Files.MaxLinkCount = OverrideLong("PEPPERX_FILES_MAX_LINK_COUNT", settings.Files.MaxLinkCount);
            settings.Files.DeferredDeleteWorkers = OverrideInt("PEPPERX_FILES_DEFERRED_DELETE_WORKERS", settings.Files.DeferredDeleteWorkers);
            settings.Jobs.LeaseSeconds = OverrideInt("PEPPERX_JOBS_LEASE_SECONDS", settings.Jobs.LeaseSeconds);
            settings.Jobs.PollMs = OverrideInt("PEPPERX_JOBS_POLL_MS", settings.Jobs.PollMs);
            settings.Jobs.MaxAttempts = OverrideInt("PEPPERX_JOBS_MAX_ATTEMPTS", settings.Jobs.MaxAttempts);
            settings.Jobs.BackoffBaseSeconds = OverrideInt("PEPPERX_JOBS_BACKOFF_BASE_SECONDS", settings.Jobs.BackoffBaseSeconds);
            settings.Jobs.BackoffMaxSeconds = OverrideInt("PEPPERX_JOBS_BACKOFF_MAX_SECONDS", settings.Jobs.BackoffMaxSeconds);
            settings.Jobs.RetentionHours = OverrideInt("PEPPERX_JOBS_RETENTION_HOURS", settings.Jobs.RetentionHours);
            settings.Jobs.SchedulerIntervalMs = OverrideInt("PEPPERX_JOBS_SCHEDULER_INTERVAL_MS", settings.Jobs.SchedulerIntervalMs);
            settings.Jobs.SummaryIntervalSeconds = OverrideInt("PEPPERX_JOBS_SUMMARY_INTERVAL_SECONDS", settings.Jobs.SummaryIntervalSeconds);
            settings.Files.EnforceModeBits = OverrideBool("PEPPERX_FILES_ENFORCE_MODE_BITS", settings.Files.EnforceModeBits);
            settings.Nfs.SnapshotDirectory = OverrideBool("PEPPERX_NFS_SNAPSHOT_DIRECTORY", settings.Nfs.SnapshotDirectory);
            settings.Nfs.GracePeriodSeconds = OverrideInt("PEPPERX_NFS_GRACE_PERIOD_SECONDS", settings.Nfs.GracePeriodSeconds);
            settings.Nfs.Enabled = OverrideBool("PEPPERX_NFS_ENABLED", settings.Nfs.Enabled);
            string? nfsHostname = Environment.GetEnvironmentVariable("PEPPERX_NFS_HOSTNAME");
            if (!String.IsNullOrWhiteSpace(nfsHostname)) settings.Nfs.Hostname = nfsHostname;
            settings.Nfs.Port = OverridePort("PEPPERX_NFS_PORT", settings.Nfs.Port);
            settings.Nfs.MountPort = OverridePort("PEPPERX_NFS_MOUNT_PORT", settings.Nfs.MountPort);
            settings.Nfs.LockManagerPort = OverridePort("PEPPERX_NFS_LOCK_MANAGER_PORT", settings.Nfs.LockManagerPort);
            settings.Nfs.RpcBindPort = OverrideInt("PEPPERX_NFS_RPCBIND_PORT", settings.Nfs.RpcBindPort);
            settings.Nfs.NsmPort = OverrideInt("PEPPERX_NFS_NSM_PORT", settings.Nfs.NsmPort);
            settings.Nfs.EnableNsmUdp = OverrideBool("PEPPERX_NFS_NSM_UDP", settings.Nfs.EnableNsmUdp);
            settings.Nfs.ServerHostnames = OverrideList("PEPPERX_NFS_SERVER_HOSTNAMES", settings.Nfs.ServerHostnames);
            settings.Nfs.EnableV3 = OverrideBool("PEPPERX_NFS_ENABLE_V3", settings.Nfs.EnableV3);
            settings.Nfs.EnableV40 = OverrideBool("PEPPERX_NFS_ENABLE_V40", settings.Nfs.EnableV40);
            settings.Nfs.EnableV41 = OverrideBool("PEPPERX_NFS_ENABLE_V41", settings.Nfs.EnableV41);
            settings.Nfs.EnableV42 = OverrideBool("PEPPERX_NFS_ENABLE_V42", settings.Nfs.EnableV42);
            settings.Nfs.MaxConnections = OverrideInt("PEPPERX_NFS_MAX_CONNECTIONS", settings.Nfs.MaxConnections);
            settings.Nfs.MaxIoBytes = OverrideInt("PEPPERX_NFS_MAX_IO_BYTES", settings.Nfs.MaxIoBytes);
            string? nfsSecret = Environment.GetEnvironmentVariable("PEPPERX_NFS_FILE_HANDLE_SECRET");
            if (!String.IsNullOrWhiteSpace(nfsSecret)) settings.Nfs.FileHandleSecret = nfsSecret.Trim();
            string? nfsCertificate = Environment.GetEnvironmentVariable("PEPPERX_NFS_TLS_PEM_CERTIFICATE_FILE");
            if (!String.IsNullOrWhiteSpace(nfsCertificate)) settings.Nfs.Tls.PemCertificateFile = nfsCertificate;
            string? nfsKey = Environment.GetEnvironmentVariable("PEPPERX_NFS_TLS_PEM_PRIVATE_KEY_FILE");
            if (!String.IsNullOrWhiteSpace(nfsKey)) settings.Nfs.Tls.PemPrivateKeyFile = nfsKey;
            settings.Nfs.Tls.Required = OverrideBool("PEPPERX_NFS_TLS_REQUIRED", settings.Nfs.Tls.Required);
            OverrideProxyProtocol("PEPPERX_NFS_PROXY_PROTOCOL", "PEPPERX_NFS_TRUSTED_PROXIES", settings.Nfs.ProxyProtocol);
            ApplySmbOverrides(settings.Smb);
            settings.Storage.PendingExtentTimeoutSeconds = OverrideInt("PEPPERX_PENDING_EXTENT_TIMEOUT_SECONDS", settings.Storage.PendingExtentTimeoutSeconds);
            settings.Storage.VersionRetentionSweepIntervalSeconds = OverrideInt("PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS", settings.Storage.VersionRetentionSweepIntervalSeconds);
            settings.Storage.MaxUserMetadataBytes = OverrideInt("PEPPERX_MAX_USER_METADATA_BYTES", settings.Storage.MaxUserMetadataBytes);

            string? verifyChunkSignatures = Environment.GetEnvironmentVariable("PEPPERX_S3_VERIFY_CHUNK_SIGNATURES");
            if (!String.IsNullOrEmpty(verifyChunkSignatures)) settings.S3.VerifyChunkSignatures = IsTruthy(verifyChunkSignatures);

            settings.S3.AllowAnonymous = OverrideBool("PEPPERX_S3_ALLOW_ANONYMOUS", settings.S3.AllowAnonymous);
            settings.S3.BehindWarden = OverrideBool("PEPPERX_S3_BEHIND_WARDEN", settings.S3.BehindWarden);

            string? s3AccessKey = Environment.GetEnvironmentVariable("PEPPERX_S3_STATIC_ACCESS_KEY");
            if (!String.IsNullOrEmpty(s3AccessKey)) settings.S3.StaticAccessKey = s3AccessKey;

            string? s3SecretKey = Environment.GetEnvironmentVariable("PEPPERX_S3_STATIC_SECRET_KEY");
            if (!String.IsNullOrEmpty(s3SecretKey)) settings.S3.StaticSecretKey = s3SecretKey;

            string? attestEncryption = Environment.GetEnvironmentVariable("PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST");
            if (!String.IsNullOrEmpty(attestEncryption)) settings.S3.AttestEncryptionAtRest = IsTruthy(attestEncryption);

            string? defaultChecksum = Environment.GetEnvironmentVariable("PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM");
            if (!String.IsNullOrWhiteSpace(defaultChecksum))
            {
                PepperX.Core.S3.S3ChecksumAlgorithmEnum parsedChecksum;
                if (String.Equals(defaultChecksum.Trim(), "None", StringComparison.OrdinalIgnoreCase)) parsedChecksum = PepperX.Core.S3.S3ChecksumAlgorithmEnum.None;
                else if (!PepperX.Core.S3.S3ChecksumAlgorithm.TryParse(defaultChecksum, out parsedChecksum) || parsedChecksum != PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc64Nvme)
                    throw new ArgumentException("PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM '" + defaultChecksum + "' is not valid: use CRC64NVME or None.");
                settings.S3.DefaultChecksumAlgorithm = parsedChecksum;
            }

            string? notificationsEnabled = Environment.GetEnvironmentVariable("PEPPERX_NOTIFICATIONS_ENABLED");
            if (!String.IsNullOrEmpty(notificationsEnabled)) settings.Notifications.Enabled = IsTruthy(notificationsEnabled);

            OverrideProxyProtocol("PEPPERX_RESP_PROXY_PROTOCOL", "PEPPERX_RESP_TRUSTED_PROXIES", settings.Resp.ProxyProtocol);
            OverrideProxyProtocol("PEPPERX_MCP_TCP_PROXY_PROTOCOL", "PEPPERX_MCP_TCP_TRUSTED_PROXIES", settings.Mcp.ProxyProtocol);

            ScriptingSettings scripting = settings.Resp.Scripting;
            scripting.Enabled = OverrideBool("PEPPERX_RESP_SCRIPTING_ENABLED", scripting.Enabled);
            scripting.SharedPathEnabled = OverrideBool("PEPPERX_RESP_SCRIPTING_SHARED_PATH_ENABLED", scripting.SharedPathEnabled);
            scripting.BusyReplyThresholdMs = OverrideInt("PEPPERX_RESP_SCRIPTING_BUSY_REPLY_THRESHOLD_MS", scripting.BusyReplyThresholdMs);
            scripting.MaxDurationMs = OverrideInt("PEPPERX_RESP_SCRIPTING_MAX_DURATION_MS", scripting.MaxDurationMs);
            scripting.MaxConcurrent = OverrideInt("PEPPERX_RESP_SCRIPTING_MAX_CONCURRENT", scripting.MaxConcurrent);
            scripting.MaxCommandsPerScript = OverrideInt("PEPPERX_RESP_SCRIPTING_MAX_COMMANDS", scripting.MaxCommandsPerScript);
            scripting.MaxMemoryBytes = OverrideLong("PEPPERX_RESP_SCRIPTING_MAX_MEMORY_BYTES", scripting.MaxMemoryBytes);
            scripting.MaxTotalMemoryBytes = OverrideLong("PEPPERX_RESP_SCRIPTING_MAX_TOTAL_MEMORY_BYTES", scripting.MaxTotalMemoryBytes);
            scripting.MaxScriptBytes = OverrideInt("PEPPERX_RESP_SCRIPTING_MAX_SCRIPT_BYTES", scripting.MaxScriptBytes);
            scripting.MaxReplyDepth = OverrideInt("PEPPERX_RESP_SCRIPTING_MAX_REPLY_DEPTH", scripting.MaxReplyDepth);
            scripting.MaxCachedScripts = OverrideInt("PEPPERX_RESP_SCRIPTING_MAX_CACHED_SCRIPTS", scripting.MaxCachedScripts);
            scripting.MaxCacheBytes = OverrideLong("PEPPERX_RESP_SCRIPTING_MAX_CACHE_BYTES", scripting.MaxCacheBytes);
            string? functionDirectory = Environment.GetEnvironmentVariable("PEPPERX_RESP_SCRIPTING_FUNCTION_DIRECTORY");
            if (!String.IsNullOrEmpty(functionDirectory)) scripting.FunctionDirectory = functionDirectory;
            scripting.AllowOnCommandInterface = OverrideBool("PEPPERX_RESP_SCRIPTING_ALLOW_ON_COMMAND_INTERFACE", scripting.AllowOnCommandInterface);
            scripting.AllowOnMcp = OverrideBool("PEPPERX_RESP_SCRIPTING_ALLOW_ON_MCP", scripting.AllowOnMcp);

            settings.Rest.TrustedProxies = OverrideList("PEPPERX_REST_TRUSTED_PROXIES", settings.Rest.TrustedProxies);
            settings.S3.TrustedProxies = OverrideList("PEPPERX_S3_TRUSTED_PROXIES", settings.S3.TrustedProxies);
            settings.S3.BaseDomains = OverrideList("PEPPERX_S3_BASE_DOMAINS", settings.S3.BaseDomains);
            settings.S3.CorsOrigins = OverrideList("PEPPERX_S3_CORS_ORIGINS", settings.S3.CorsOrigins);
            settings.Websocket.TrustedProxies = OverrideList("PEPPERX_WS_TRUSTED_PROXIES", settings.Websocket.TrustedProxies);
            settings.Mcp.HttpTrustedProxies = OverrideList("PEPPERX_MCP_HTTP_TRUSTED_PROXIES", settings.Mcp.HttpTrustedProxies);
        }

        #endregion

        /// <summary>
        /// Resolve the settings file path the same way <see cref="Load(string?)"/> does.
        /// <para>
        /// Exposed so the admin surface can persist edits to exactly the file the next startup will
        /// read, rather than guessing at the path.
        /// </para>
        /// </summary>
        /// <param name="path">Explicit path, or null to use the environment variable then the default.</param>
        /// <returns>Resolved path.</returns>
        public static string ResolveSettingsPath(string? path = null)
        {
            return ResolvePath(path);
        }

        #region Private-Methods

        private static string FirstSentenceOf(string message)
        {
            // The parser appends the path and line, which are given already.
            int end = message.IndexOf(" Path: ", StringComparison.Ordinal);
            return end < 0 ? message : message.Substring(0, end);
        }

        private static void ApplyDistributedOverrides(DistributedStorageSettings distributed)
        {
            distributed.Seeds = OverrideList("PEPPERX_STORAGE_SEEDS", distributed.Seeds);
            string? clusterKey = Environment.GetEnvironmentVariable("PEPPERX_STORAGE_CLUSTER_KEY");
            if (!String.IsNullOrEmpty(clusterKey)) distributed.ClusterKey = clusterKey;
            string? caFile = Environment.GetEnvironmentVariable("PEPPERX_STORAGE_CA_CERTIFICATE_FILE");
            if (!String.IsNullOrEmpty(caFile)) distributed.CaCertificateFile = caFile;
            distributed.WriteTimeoutMs = (int)OverrideStrict("PEPPERX_STORAGE_WRITE_TIMEOUT_MS", distributed.WriteTimeoutMs, 1000, 600000);
            distributed.HedgeAfterMs = (int)OverrideStrict("PEPPERX_STORAGE_HEDGE_AFTER_MS", distributed.HedgeAfterMs, 0, 10000);
            distributed.StorageNodeHealthIntervalSeconds = (int)OverrideStrict("PEPPERX_STORAGE_HEALTH_INTERVAL_SECONDS", distributed.StorageNodeHealthIntervalSeconds, 1, 60);
            distributed.StorageNodeSuspectAfterSeconds = (int)OverrideStrict("PEPPERX_STORAGE_SUSPECT_AFTER_SECONDS", distributed.StorageNodeSuspectAfterSeconds, 5, 600);
            distributed.StorageNodeDownAfterSeconds = (int)OverrideStrict("PEPPERX_STORAGE_DOWN_AFTER_SECONDS", distributed.StorageNodeDownAfterSeconds, 10, 3600);
            distributed.RepairDelaySeconds = (int)OverrideStrict("PEPPERX_STORAGE_REPAIR_DELAY_SECONDS", distributed.RepairDelaySeconds, 0, 86400);
            distributed.RepairConcurrency = (int)OverrideStrict("PEPPERX_STORAGE_REPAIR_CONCURRENCY", distributed.RepairConcurrency, 1, 256);
            distributed.RepairBytesPerSecond = OverrideStrict("PEPPERX_STORAGE_REPAIR_BYTES_PER_SECOND", distributed.RepairBytesPerSecond, 1048576, 10737418240);
            distributed.OrphanGraceSeconds = (int)OverrideStrict("PEPPERX_STORAGE_ORPHAN_GRACE_SECONDS", distributed.OrphanGraceSeconds, 3600, 2592000);
            distributed.RebalanceTolerancePercent = (int)OverrideStrict("PEPPERX_STORAGE_REBALANCE_TOLERANCE_PERCENT", distributed.RebalanceTolerancePercent, 1, 50);
            distributed.VolumeErrorLimit = (int)OverrideStrict("PEPPERX_STORAGE_VOLUME_ERROR_LIMIT", distributed.VolumeErrorLimit, 1, 10000);
            distributed.RunBackgroundJobs = OverrideBool("PEPPERX_STORAGE_RUN_BACKGROUND_JOBS", distributed.RunBackgroundJobs);

            InProcessStorageNodeSettings inProcess = distributed.InProcessStorageNode;
            distributed.InProcessStorageNode.SmallWriteJournal = OverrideBool("PEPPERX_STORAGE_SMALL_WRITE_JOURNAL", distributed.InProcessStorageNode.SmallWriteJournal);
            string? storageNodeId = Environment.GetEnvironmentVariable("PEPPERX_STORAGE_IN_PROCESS_STORAGE_NODE_ID");
            if (!String.IsNullOrEmpty(storageNodeId)) inProcess.StorageNodeId = storageNodeId;
            List<string> paths = OverridePaths("PEPPERX_STORAGE_VOLUMES");
            if (paths.Count > 0) inProcess.Volumes = paths.ConvertAll(path => inProcess.Volumes.Find(volume => volume.Path == path) ?? new StorageVolumeSettings { Path = path });
            foreach (string path in OverridePaths("PEPPERX_STORAGE_INITIALIZE_VOLUMES"))
            {
                StorageVolumeSettings? volume = inProcess.Volumes.Find(candidate => candidate.Path == path);
                if (volume == null) throw new ArgumentException("PEPPERX_STORAGE_INITIALIZE_VOLUMES '" + path + "' is not valid: use paths that are in Storage.Distributed.InProcessStorageNode.Volumes.");
                volume.Initialize = true;
            }
        }

        private static void ApplySmbOverrides(SmbSettings smb)
        {
            smb.Enabled = OverrideBool("PEPPERX_SMB_ENABLED", smb.Enabled);
            string? hostname = Environment.GetEnvironmentVariable("PEPPERX_SMB_HOSTNAME");
            if (!String.IsNullOrWhiteSpace(hostname)) smb.Hostname = hostname;
            smb.Port = (int)OverrideStrict("PEPPERX_SMB_PORT", smb.Port, 1, 65535);
            string? minDialect = Environment.GetEnvironmentVariable("PEPPERX_SMB_MIN_DIALECT");
            if (!String.IsNullOrWhiteSpace(minDialect)) smb.MinDialect = minDialect.Trim();
            string? maxDialect = Environment.GetEnvironmentVariable("PEPPERX_SMB_MAX_DIALECT");
            if (!String.IsNullOrWhiteSpace(maxDialect)) smb.MaxDialect = maxDialect.Trim();
            string? serverName = Environment.GetEnvironmentVariable("PEPPERX_SMB_SERVER_NAME");
            if (!String.IsNullOrWhiteSpace(serverName)) smb.ServerName = serverName.Trim();
            smb.PreviousVersions = OverrideBool("PEPPERX_SMB_PREVIOUS_VERSIONS", smb.PreviousVersions);
            smb.AllowGuest = OverrideBool("PEPPERX_SMB_ALLOW_GUEST", smb.AllowGuest);
            smb.GuestUid = OverrideStrict("PEPPERX_SMB_GUEST_UID", smb.GuestUid, 0, FilesSettings.MaxPosixId);
            smb.GuestGid = OverrideStrict("PEPPERX_SMB_GUEST_GID", smb.GuestGid, 0, FilesSettings.MaxPosixId);
            smb.MaxConnections = (int)OverrideStrict("PEPPERX_SMB_MAX_CONNECTIONS", smb.MaxConnections, 1, SmbSettings.MaxConnectionsCeiling);
            smb.MaxCredits = (int)OverrideStrict("PEPPERX_SMB_MAX_CREDITS", smb.MaxCredits, 1, SmbSettings.MaxCreditsCeiling);
            string? accountKey = Environment.GetEnvironmentVariable("PEPPERX_SMB_ACCOUNT_KEY");
            if (!String.IsNullOrWhiteSpace(accountKey)) smb.AccountKey = accountKey.Trim();

            // PEPPERX_SMB_ACCOUNTS: name:uid:gid[:group;group], comma-separated; it replaces Smb.Accounts when set.
            string? accounts = Environment.GetEnvironmentVariable("PEPPERX_SMB_ACCOUNTS");
            if (String.IsNullOrWhiteSpace(accounts)) return;
            List<SmbAccountSetting> parsed = new List<SmbAccountSetting>();
            foreach (string entry in accounts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] parts = entry.Split(':');
                long uid = 0;
                long gid = 0;
                if (parts.Length < 3 || parts.Length > 4 || !SmbSettings.IsValidAccountName(parts[0])
                    || !Int64.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out uid) || uid > FilesSettings.MaxPosixId
                    || !Int64.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out gid) || gid > FilesSettings.MaxPosixId)
                {
                    throw new ArgumentException("PEPPERX_SMB_ACCOUNTS entry '" + entry + "' is not valid: write name:uid:gid or name:uid:gid:group;group, for example alice:1000:1000,bob:1001:1001.");
                }
                SmbAccountSetting account = new SmbAccountSetting { Name = parts[0], Uid = uid, Gid = gid };
                if (parts.Length == 4)
                {
                    foreach (string group in parts[3].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!Int64.TryParse(group, NumberStyles.None, CultureInfo.InvariantCulture, out long g) || g > FilesSettings.MaxPosixId)
                            throw new ArgumentException("PEPPERX_SMB_ACCOUNTS entry '" + entry + "' has group '" + group + "', which is not a group ID from 0 to " + FilesSettings.MaxPosixId + ".");
                        account.Groups.Add(g);
                    }
                }
                parsed.Add(account);
            }
            smb.Accounts = parsed;
        }

        private static List<string> OverridePaths(string variable)
        {
            string value = Environment.GetEnvironmentVariable(variable) ?? String.Empty;
            return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }

        private static long OverrideStrict(string variable, long current, long minimum, long maximum)
        {
            string? value = Environment.GetEnvironmentVariable(variable)?.Trim();
            if (String.IsNullOrEmpty(value)) return current;
            if (Int64.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long parsed) && parsed >= minimum && parsed <= maximum) return parsed;
            throw new ArgumentException(variable + " '" + value + "' is not valid: use a whole number from " + minimum + " to " + maximum + ".");
        }

        private static string ResolvePath(string? path)
        {
            if (!String.IsNullOrWhiteSpace(path)) return path;

            string? fromEnv = Environment.GetEnvironmentVariable("PEPPERX_SETTINGS_FILE");
            if (!String.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

            return _DefaultSettingsFile;
        }

        private static int OverridePort(string variable, int current)
        {
            return OverrideInt(variable, current);
        }

        private static int OverrideInt(string variable, int current)
        {
            string? value = Environment.GetEnvironmentVariable(variable);
            if (String.IsNullOrEmpty(value)) return current;
            if (Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)) return parsed;
            return current;
        }

        private static long OverrideLong(string variable, long current)
        {
            string? value = Environment.GetEnvironmentVariable(variable);
            return Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : current;
        }

        private static void OverrideProxyProtocol(string enabledVariable, string trustedVariable, ProxyProtocolSettings target)
        {
            string? enabled = Environment.GetEnvironmentVariable(enabledVariable);
            if (!String.IsNullOrEmpty(enabled)) target.Enabled = IsTruthy(enabled.Trim());

            target.TrustedProxies = OverrideList(trustedVariable, target.TrustedProxies);
        }

        private static List<string> OverrideList(string variable, List<string> current)
        {
            string? value = Environment.GetEnvironmentVariable(variable);
            if (String.IsNullOrWhiteSpace(value)) return current;
            return value
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
        }

        /// <summary>
        /// A true-or-false override that refuses anything else, for settings where a typo must not pick a side.
        /// </summary>
        private static bool OverrideBool(string variable, bool current)
        {
            string? value = Environment.GetEnvironmentVariable(variable)?.Trim();
            if (String.IsNullOrEmpty(value)) return current;
            if (IsTruthy(value)) return true;
            if (value == "0"
                || String.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                || String.Equals(value, "no", StringComparison.OrdinalIgnoreCase)
                || String.Equals(value, "off", StringComparison.OrdinalIgnoreCase)) return false;
            throw new ArgumentException(variable + " '" + value + "' is not valid: use true or false.");
        }

        private static bool IsTruthy(string value)
        {
            return value == "1"
                || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                || String.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
                || String.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
        }

        #endregion
    }
}
