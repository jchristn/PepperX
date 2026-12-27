namespace PepperX.Core.Requests
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A partial update to a node's settings.
    /// <para>
    /// Every field is nullable: only the ones supplied are changed, so a caller can update one
    /// setting without restating the rest. The editable surface is deliberately narrow: the fields
    /// here are operational knobs that are safe to change from an unauthenticated console. Database
    /// connection details, protocol ports, and hostnames are intentionally excluded: getting one of
    /// those wrong from a web form would leave the node unable to start after the restart that applies
    /// it, with no way back in.
    /// </para>
    /// <para>
    /// Changes take effect after a restart. The server captures settings into its services at startup,
    /// so persisting them updates the file the next boot reads rather than the running process.
    /// </para>
    /// </summary>
    public class UpdateSettingsRequest
    {
        #region Public-Members

        /// <summary>
        /// Minimum log severity to emit: Debug, Info, Warn, Error, Alert, Critical, or Emergency.
        /// </summary>
        public string? LogMinimumSeverity { get; set; } = null;

        /// <summary>
        /// Whether to verify each extent's checksum on read.
        /// </summary>
        public bool? VerifyChecksumOnRead { get; set; } = null;

        /// <summary>
        /// How deletes coordinate with in-flight reads across nodes.
        /// </summary>
        public DeleteCoordinationModeEnum? DeleteCoordinationMode { get; set; } = null;

        /// <summary>
        /// Whether request history is captured.
        /// </summary>
        public bool? RequestHistoryEnabled { get; set; } = null;

        /// <summary>
        /// Days of request history to retain.
        /// </summary>
        public int? RequestHistoryRetentionDays { get; set; } = null;

        /// <summary>
        /// Maximum captured request-body size, in bytes.
        /// </summary>
        public int? RequestHistoryMaxRequestBodyBytes { get; set; } = null;

        /// <summary>
        /// Maximum captured response-body size, in bytes.
        /// </summary>
        public int? RequestHistoryMaxResponseBodyBytes { get; set; } = null;

        /// <summary>
        /// Deployment mode to select at the next start (sets <c>Storage.Driver</c> and <c>Database.Type</c>
        /// together, D1). Switching in either direction carries a data-loss warning in the response.
        /// </summary>
        public ServerModeEnum? Mode { get; set; } = null;

        /// <summary>
        /// Memory mode: the memory limit in bytes (<c>0</c> derives it from available memory). Applied live.
        /// </summary>
        public long? MemoryMaxMemoryBytes { get; set; } = null;

        /// <summary>
        /// Memory mode: the eviction policy by its Redis name (PascalCase accepted). Applied live.
        /// </summary>
        public string? MemoryEvictionPolicy { get; set; } = null;

        /// <summary>
        /// Memory mode: keys sampled per eviction. Applied live.
        /// </summary>
        public int? MemoryEvictionSampleSize { get; set; } = null;

        /// <summary>
        /// Memory mode: the active expiry interval in milliseconds. Applied live.
        /// </summary>
        public int? MemoryActiveExpiryIntervalMs { get; set; } = null;

        /// <summary>
        /// Memory mode: keys sampled per active expiry round. Applied live.
        /// </summary>
        public int? MemoryActiveExpirySampleSize { get; set; } = null;

        /// <summary>
        /// <c>Storage.Memory.MaxObjectBytes</c>: 1 KiB to <c>Storage.MaxObjectBytes</c>. Live in Memory mode.
        /// </summary>
        public long? MemoryMaxObjectBytes { get; set; } = null;

        /// <summary>
        /// <c>Storage.Memory.LockStripes</c>: 64 to 65,536 (rounded up to a power of two). Needs a restart.
        /// </summary>
        public int? MemoryLockStripes { get; set; } = null;

        /// <summary>
        /// <c>Storage.StructuredSnapshotDelaySeconds</c>: 0 to 3,600. Live in Durable mode.
        /// </summary>
        public int? StructuredSnapshotDelaySeconds { get; set; } = null;

        /// <summary>
        /// <c>Storage.MaxStructuredWriteBytes</c>: 1 KiB to 1 GiB. Live.
        /// </summary>
        public long? MaxStructuredWriteBytes { get; set; } = null;

        /// <summary>
        /// <c>Storage.MaxRenderMembers</c>: 1 to 10,000,000. Live.
        /// </summary>
        public int? MaxRenderMembers { get; set; } = null;

        /// <summary>
        /// <c>Storage.MaxJsonDocumentBytes</c>: 1 KiB to 1 GiB. Live.
        /// </summary>
        public long? MaxJsonDocumentBytes { get; set; } = null;

        /// <summary>
        /// <c>Storage.VectorExactScanThreshold</c>: 0 to 1,000,000. Live in Durable mode.
        /// </summary>
        public int? VectorExactScanThreshold { get; set; } = null;

        /// <summary>
        /// <c>Resp.NotifyKeyspaceEvents</c> in Redis flag syntax (empty turns notifications off). Live.
        /// </summary>
        public string? RespNotifyKeyspaceEvents { get; set; } = null;

        /// <summary>
        /// <c>Resp.MaxTransactionCommands</c>: 1 to 1,000,000. Live.
        /// </summary>
        public int? RespMaxTransactionCommands { get; set; } = null;

        /// <summary>
        /// <c>Resp.MaxSubscriptionsPerConnection</c>: 1 to 1,000,000. Needs a restart.
        /// </summary>
        public int? RespMaxSubscriptionsPerConnection { get; set; } = null;

        /// <summary>
        /// <c>Resp.PubSubOutputBufferBytes</c>: 1 MiB to 1 GiB. Needs a restart.
        /// </summary>
        public long? RespPubSubOutputBufferBytes { get; set; } = null;

        /// <summary>
        /// <c>Resp.StreamNodeMaxEntries</c>: 0 (no entry limit) to 1,000,000. Live.
        /// </summary>
        public int? RespStreamNodeMaxEntries { get; set; } = null;

        /// <summary>
        /// <c>Resp.StreamNodeMaxBytes</c>: 0 (no byte limit) or more. Live.
        /// </summary>
        public long? RespStreamNodeMaxBytes { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.Enabled</c>: whether scripts may run. Needs a restart.
        /// </summary>
        public bool? ScriptingEnabled { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.BusyReplyThresholdMs</c>: milliseconds before other callers stop waiting for a script; 0 for never. Range: 0 to 2,147,483,647. Live.
        /// </summary>
        public int? ScriptingBusyReplyThresholdMs { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxDurationMs</c>: longest time of one script, in milliseconds; 0 for no limit. Range: 0 to 86,400,000. Live.
        /// </summary>
        public int? ScriptingMaxDurationMs { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxMemoryBytes</c>: memory of one script. Range: 1 MiB to 16 GiB. Live.
        /// </summary>
        public long? ScriptingMaxMemoryBytes { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxTotalMemoryBytes</c>: memory of all scripts on the node; at least <see cref="ScriptingMaxMemoryBytes"/>. Range: 1 MiB to 1 TiB. Needs a restart.
        /// </summary>
        public long? ScriptingMaxTotalMemoryBytes { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxConcurrent</c>: scripts that may run at once; 0 for one for each processor. Range: 0 to 4,096. Live.
        /// </summary>
        public int? ScriptingMaxConcurrent { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxCommandsPerScript</c>: commands that one script may call. Range: 1 to 2,147,483,647. Live.
        /// </summary>
        public int? ScriptingMaxCommandsPerScript { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxScriptBytes</c>: largest script source. Range: 1 KiB to 64 MiB. Live.
        /// </summary>
        public int? ScriptingMaxScriptBytes { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxReplyDepth</c>: deepest nesting of a script's reply. Range: 1 to 512. Live.
        /// </summary>
        public int? ScriptingMaxReplyDepth { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxCachedScripts</c>: <c>EVAL</c> scripts to keep. Range: 1 to 100,000. Live.
        /// </summary>
        public int? ScriptingMaxCachedScripts { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.MaxCacheBytes</c>: bytes of scripts to keep, and again of function libraries; at least <see cref="ScriptingMaxScriptBytes"/>. Range: 1 MiB to 16 GiB. Live.
        /// </summary>
        public long? ScriptingMaxCacheBytes { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.AllowOnCommandInterface</c>: whether REST and WebSockets may send scripts. Live.
        /// </summary>
        public bool? ScriptingAllowOnCommandInterface { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.AllowOnMcp</c>: whether MCP may send scripts. Live.
        /// </summary>
        public bool? ScriptingAllowOnMcp { get; set; } = null;

        /// <summary>
        /// <c>Resp.Scripting.SharedPathEnabled</c>: whether scripts that use only their declared keys run side by side in Memory mode. Live.
        /// </summary>
        public bool? ScriptingSharedPathEnabled { get; set; } = null;

        /// <summary>
        /// <c>RequestHistory.MemoryMaxEntries</c>: 0 to 1,000,000 (0 disables capture). Live in Memory mode.
        /// </summary>
        public int? RequestHistoryMemoryMaxEntries { get; set; } = null;

        /// <summary>
        /// <c>Analytics.Enabled</c>. Live.
        /// </summary>
        public bool? AnalyticsEnabled { get; set; } = null;

        /// <summary>
        /// <c>Analytics.FlushIntervalSeconds</c>: 5 to 60. Live.
        /// </summary>
        public int? AnalyticsFlushIntervalSeconds { get; set; } = null;

        /// <summary>
        /// <c>Analytics.SampleIntervalSeconds</c>: 10 to 3,600. Live.
        /// </summary>
        public int? AnalyticsSampleIntervalSeconds { get; set; } = null;

        /// <summary>
        /// <c>Analytics.MinuteRetentionHours</c>: 1 to 168. Live (next prune).
        /// </summary>
        public int? AnalyticsMinuteRetentionHours { get; set; } = null;

        /// <summary>
        /// <c>Analytics.QuarterHourRetentionDays</c>: 1 to 90. Live (next prune).
        /// </summary>
        public int? AnalyticsQuarterHourRetentionDays { get; set; } = null;

        /// <summary>
        /// <c>Analytics.HourRetentionDays</c>: 1 to 400. Live (next prune).
        /// </summary>
        public int? AnalyticsHourRetentionDays { get; set; } = null;

        /// <summary>
        /// <c>Analytics.SixHourRetentionDays</c>: 1 to 3,650. Live (next prune).
        /// </summary>
        public int? AnalyticsSixHourRetentionDays { get; set; } = null;

        /// <summary>
        /// <c>Analytics.MemoryMaxBytes</c>: 1 MiB to 4 GiB; Memory mode only. Live.
        /// </summary>
        public long? AnalyticsMemoryMaxBytes { get; set; } = null;

        /// <summary>
        /// <c>Analytics.MaxSeries</c>: 100 to 100,000. Live for new series.
        /// </summary>
        public int? AnalyticsMaxSeries { get; set; } = null;

        /// <summary>
        /// <c>Analytics.MaxContainers</c>: 10 to 100,000. Live for new containers.
        /// </summary>
        public int? AnalyticsMaxContainers { get; set; } = null;

        /// <summary>
        /// <c>Analytics.RecorderStripes</c>: 0 (automatic) or 1 to 64, rounded up to a power of two. Needs a restart.
        /// </summary>
        public int? AnalyticsRecorderStripes { get; set; } = null;

        /// <summary>
        /// <c>Analytics.ExcludePaths</c>: path globs that are not recorded. Live.
        /// </summary>
        public List<string>? AnalyticsExcludePaths { get; set; } = null;

        /// <summary>
        /// <c>Analytics.SlowRequestThresholdMs</c>: 1 to 600,000. Live.
        /// </summary>
        public int? AnalyticsSlowRequestThresholdMs { get; set; } = null;

        /// <summary>
        /// <c>Analytics.SlowRequestMaxPerMinute</c>: 0 (off) to 10,000. Live.
        /// </summary>
        public int? AnalyticsSlowRequestMaxPerMinute { get; set; } = null;

        /// <summary>
        /// <c>Analytics.SlowRequestRetentionDays</c>: 1 to 90. Live.
        /// </summary>
        public int? AnalyticsSlowRequestRetentionDays { get; set; } = null;

        /// <summary>
        /// <c>Analytics.CaptureKeys</c>. Live.
        /// </summary>
        public bool? AnalyticsCaptureKeys { get; set; } = null;

        /// <summary>
        /// <c>Analytics.KeySampleRate</c>: 1 to 1,000,000. Live.
        /// </summary>
        public int? AnalyticsKeySampleRate { get; set; } = null;

        /// <summary>
        /// <c>Analytics.TopKeysPerContainer</c>: 8 to 1,024. Live.
        /// </summary>
        public int? AnalyticsTopKeysPerContainer { get; set; } = null;

        /// <summary>
        /// <c>Analytics.CaptureClients</c>. Live.
        /// </summary>
        public bool? AnalyticsCaptureClients { get; set; } = null;

        /// <summary>
        /// <c>S3.BaseDomains</c> (S17): the whole list, replacing the current one; an empty list turns
        /// virtual-hosted-style addressing off. Applies at the next start.
        /// </summary>
        public List<string>? S3BaseDomains { get; set; } = null;

        /// <summary>
        /// <c>S3.DefaultChecksumAlgorithm</c> (S10, D6): <c>Crc64Nvme</c> or <c>None</c>. Live.
        /// </summary>
        public string? S3DefaultChecksumAlgorithm { get; set; } = null;

        /// <summary>
        /// <c>S3.VerifyChunkSignatures</c> (S19). Live.
        /// </summary>
        public bool? S3VerifyChunkSignatures { get; set; } = null;

        /// <summary>
        /// <c>S3.AttestEncryptionAtRest</c> (S15, Q3). Live.
        /// </summary>
        public bool? S3AttestEncryptionAtRest { get; set; } = null;

        /// <summary>
        /// <c>Storage.MaxUserMetadataBytes</c> (S06.5), 0 to 8192. Live.
        /// </summary>
        public int? MaxUserMetadataBytes { get; set; } = null;

        /// <summary>
        /// <c>Snapshots.Enabled</c>: whether new snapshots, clones, and rollbacks are allowed. Existing snapshots stay readable. Live.
        /// </summary>
        public bool? SnapshotsEnabled { get; set; } = null;

        /// <summary>
        /// <c>Snapshots.MaxPerContainer</c>: 1 to 10000. Live.
        /// </summary>
        public int? SnapshotsMaxPerContainer { get; set; } = null;

        /// <summary>
        /// <c>Snapshots.MaxCaptureStallMs</c>: 10 to 10000. Live.
        /// </summary>
        public int? SnapshotsMaxCaptureStallMs { get; set; } = null;

        /// <summary>
        /// <c>Snapshots.CaptureAttempts</c>: 1 to 10. Live.
        /// </summary>
        public int? SnapshotsCaptureAttempts { get; set; } = null;

        /// <summary>
        /// <c>Snapshots.CloneCopyBatchSize</c>: 10 to 10000. Live.
        /// </summary>
        public int? SnapshotsCloneCopyBatchSize { get; set; } = null;

        /// <summary>
        /// <c>Snapshots.ExclusiveBytesIntervalSeconds</c>: 60 to 86400. Live.
        /// </summary>
        public int? SnapshotsExclusiveBytesIntervalSeconds { get; set; } = null;

        /// <summary>
        /// <c>Snapshots.StaleJobSeconds</c>: 60 to 86400. Live.
        /// </summary>
        public int? SnapshotsStaleJobSeconds { get; set; } = null;

        /// <summary>
        /// <c>Files.PieceBytes</c>: 1048576 to 67108864. Live (containers created afterwards).
        /// </summary>
        public int? FilesPieceBytes { get; set; } = null;

        /// <summary>
        /// <c>Files.InlineMaxBytes</c>: 0 to 65536. Live (content committed afterwards).
        /// </summary>
        public int? FilesInlineMaxBytes { get; set; } = null;

        /// <summary>
        /// <c>Files.ManifestCheckpointEvery</c>: 1 to 4096. Live.
        /// </summary>
        public int? FilesManifestCheckpointEvery { get; set; } = null;

        /// <summary>
        /// <c>Files.DefaultFileMode</c>: permission bits 0 to 4095 (octal 07777). Live (objects written afterwards).
        /// </summary>
        public int? FilesDefaultFileMode { get; set; } = null;

        /// <summary>
        /// <c>Files.DefaultDirectoryMode</c>: permission bits 0 to 4095 (octal 07777). Live (directories created afterwards).
        /// </summary>
        public int? FilesDefaultDirectoryMode { get; set; } = null;

        /// <summary>
        /// <c>Files.DefaultUid</c>: 0 to 4294967294. Live (objects written afterwards).
        /// </summary>
        public long? FilesDefaultUid { get; set; } = null;

        /// <summary>
        /// <c>Files.DefaultGid</c>: 0 to 4294967294. Live (objects written afterwards).
        /// </summary>
        public long? FilesDefaultGid { get; set; } = null;

        /// <summary>
        /// <c>Files.FeatureCheckIntervalSeconds</c>: 1 to 3600. Live.
        /// </summary>
        public int? FilesFeatureCheckIntervalSeconds { get; set; } = null;

        /// <summary>
        /// <c>Files.EntryCacheEntries</c>: 0 to 10,000,000. Live.
        /// </summary>
        public int? FilesEntryCacheEntries { get; set; } = null;

        /// <summary>
        /// <c>Files.WriteBackMaxBytes</c>: 16777216 to 17179869184. Live.
        /// </summary>
        public long? FilesWriteBackMaxBytes { get; set; } = null;

        /// <summary>
        /// <c>Files.WriteBackMaxAgeMs</c>: 100 to 60000. Live.
        /// </summary>
        public int? FilesWriteBackMaxAgeMs { get; set; } = null;

        /// <summary>
        /// <c>Files.CompactionMaxBytesPerSecond</c>: 0 (off) to 4294967296. Live.
        /// </summary>
        public long? FilesCompactionMaxBytesPerSecond { get; set; } = null;

        /// <summary>
        /// <c>Files.LockLeaseSeconds</c>: 15 to 600. Live (renewals afterwards).
        /// </summary>
        public int? FilesLockLeaseSeconds { get; set; } = null;

        /// <summary>
        /// <c>Files.RecallTimeoutSeconds</c>: 1 to 90. Live.
        /// </summary>
        public int? FilesRecallTimeoutSeconds { get; set; } = null;

        /// <summary>
        /// <c>Files.RenameBatchKeys</c>: 10 to 100000. Live (the next batch).
        /// </summary>
        public int? FilesRenameBatchKeys { get; set; } = null;

        /// <summary>
        /// <c>Files.RenameWorkers</c>: 0 to 16. Restart.
        /// </summary>
        public int? FilesRenameWorkers { get; set; } = null;

        /// <summary>
        /// <c>Files.DeferredDeleteIntervalSeconds</c>: 1 to 3600. Live (next reaper pass).
        /// </summary>
        public int? FilesDeferredDeleteIntervalSeconds { get; set; } = null;

        /// <summary>
        /// <c>Files.DeferredDeleteBatchSize</c>: 1 to 10000. Live.
        /// </summary>
        public int? FilesDeferredDeleteBatchSize { get; set; } = null;

        /// <summary>
        /// <c>Files.MaxSymlinkDepth</c>: 1 to 255. Live.
        /// </summary>
        public int? FilesMaxSymlinkDepth { get; set; } = null;

        /// <summary>
        /// <c>Files.MaxLinkCount</c>: 2 to 4294967294. Live.
        /// </summary>
        public long? FilesMaxLinkCount { get; set; } = null;

        /// <summary>
        /// <c>Files.DeferredDeleteWorkers</c>: 0 to 16. Restart.
        /// </summary>
        public int? FilesDeferredDeleteWorkers { get; set; } = null;

        /// <summary>
        /// <c>Jobs.LeaseSeconds</c>: 5 to 600. Live.
        /// </summary>
        public int? JobsLeaseSeconds { get; set; } = null;

        /// <summary>
        /// <c>Jobs.PollMs</c>: 100 to 60000. Live.
        /// </summary>
        public int? JobsPollMs { get; set; } = null;

        /// <summary>
        /// <c>Jobs.MaxAttempts</c>: 1 to 100. Live.
        /// </summary>
        public int? JobsMaxAttempts { get; set; } = null;

        /// <summary>
        /// <c>Jobs.BackoffBaseSeconds</c>: 1 to 3600. Live.
        /// </summary>
        public int? JobsBackoffBaseSeconds { get; set; } = null;

        /// <summary>
        /// <c>Jobs.BackoffMaxSeconds</c>: 1 to 86400. Live.
        /// </summary>
        public int? JobsBackoffMaxSeconds { get; set; } = null;

        /// <summary>
        /// <c>Jobs.RetentionHours</c>: 1 to 8760. Live.
        /// </summary>
        public int? JobsRetentionHours { get; set; } = null;

        /// <summary>
        /// <c>Jobs.SchedulerIntervalMs</c>: 250 to 60000. Live.
        /// </summary>
        public int? JobsSchedulerIntervalMs { get; set; } = null;

        /// <summary>
        /// <c>Jobs.SummaryIntervalSeconds</c>: 1 to 3600. Live.
        /// </summary>
        public int? JobsSummaryIntervalSeconds { get; set; } = null;

        /// <summary>
        /// <c>Nfs.GracePeriodSeconds</c>: 15 to 600. Live (grace periods begun afterwards).
        /// </summary>
        public int? NfsGracePeriodSeconds { get; set; } = null;

        /// <summary>
        /// <c>Nfs.SnapshotDirectory</c>. Live.
        /// </summary>
        public bool? NfsSnapshotDirectory { get; set; } = null;

        /// <summary>
        /// <c>Files.EnforceModeBits</c>: check POSIX mode bits for file protocol requests. Live.
        /// </summary>
        public bool? FilesEnforceModeBits { get; set; } = null;

        /// <summary>
        /// <c>Nfs.Enabled</c>: start the NFS listeners. Restart.
        /// </summary>
        public bool? NfsEnabled { get; set; } = null;

        /// <summary>
        /// <c>Nfs.Hostname</c>: the address the NFS listeners bind. <c>*</c> (or an empty string) for every IPv4 address, an IP
        /// address, or a host name. Restart.
        /// </summary>
        public string? NfsHostname { get; set; } = null;

        /// <summary>
        /// <c>Nfs.Port</c>: 1 to 65535. Restart.
        /// </summary>
        public int? NfsPort { get; set; } = null;

        /// <summary>
        /// <c>Nfs.MountPort</c>: 1 to 65535. Restart.
        /// </summary>
        public int? NfsMountPort { get; set; } = null;

        /// <summary>
        /// <c>Nfs.LockManagerPort</c>: 1 to 65535. Restart.
        /// </summary>
        public int? NfsLockManagerPort { get; set; } = null;

        /// <summary>
        /// <c>Nfs.RpcBindPort</c>: 0 (off) to 65535. Restart.
        /// </summary>
        public int? NfsRpcBindPort { get; set; } = null;

        /// <summary>
        /// <c>Nfs.NsmPort</c>: 0 (a free port) to 65535. Restart.
        /// </summary>
        public int? NfsNsmPort { get; set; } = null;

        /// <summary>
        /// <c>Nfs.EnableNsmUdp</c>: hear over UDP that an NFSv3 client restarted. Such a message can be forged, and releases the
        /// client's locks. Restart.
        /// </summary>
        public bool? NfsEnableNsmUdp { get; set; } = null;

        /// <summary>
        /// <c>Nfs.ServerHostnames</c>: host names and addresses that clients mount by. Live.
        /// </summary>
        public List<string>? NfsServerHostnames { get; set; } = null;

        /// <summary>
        /// <c>Nfs.EnableV3</c>. Restart.
        /// </summary>
        public bool? NfsEnableV3 { get; set; } = null;

        /// <summary>
        /// <c>Nfs.EnableV40</c>. Restart.
        /// </summary>
        public bool? NfsEnableV40 { get; set; } = null;

        /// <summary>
        /// <c>Nfs.EnableV41</c>. Restart.
        /// </summary>
        public bool? NfsEnableV41 { get; set; } = null;

        /// <summary>
        /// <c>Nfs.EnableV42</c>. Restart.
        /// </summary>
        public bool? NfsEnableV42 { get; set; } = null;

        /// <summary>
        /// <c>Nfs.Tls.PemCertificateFile</c>: a readable PEM file, or an empty string for none. Restart.
        /// </summary>
        public string? NfsTlsPemCertificateFile { get; set; } = null;

        /// <summary>
        /// <c>Nfs.Tls.PemPrivateKeyFile</c>: a readable PEM file, or an empty string for none. Restart.
        /// </summary>
        public string? NfsTlsPemPrivateKeyFile { get; set; } = null;

        /// <summary>
        /// <c>Nfs.Tls.Required</c>: needs a certificate. Restart.
        /// </summary>
        public bool? NfsTlsRequired { get; set; } = null;

        /// <summary>
        /// <c>Nfs.ProxyProtocol.Enabled</c>. Restart.
        /// </summary>
        public bool? NfsProxyProtocolEnabled { get; set; } = null;

        /// <summary>
        /// <c>Nfs.ProxyProtocol.TrustedProxies</c>: addresses or CIDR ranges allowed to send a PROXY header. Restart.
        /// </summary>
        public List<string>? NfsTrustedProxies { get; set; } = null;

        /// <summary>
        /// <c>Nfs.ProxyProtocol.HeaderTimeoutMs</c>: time a PROXY header may take to arrive, 100 to 60000 ms. Restart.
        /// </summary>
        public int? NfsProxyProtocolHeaderTimeoutMs { get; set; } = null;

        /// <summary>
        /// <c>Nfs.MaxConnections</c>: 1 to 65536. Restart.
        /// </summary>
        public int? NfsMaxConnections { get; set; } = null;

        /// <summary>
        /// <c>Nfs.MaxIoBytes</c>: 65536 to 4194304. Restart.
        /// </summary>
        public int? NfsMaxIoBytes { get; set; } = null;

        /// <summary>
        /// <c>Smb.Enabled</c>. Restart.
        /// </summary>
        public bool? SmbEnabled { get; set; } = null;

        /// <summary>
        /// <c>Smb.Port</c>: 1 to 65535. Restart.
        /// </summary>
        public int? SmbPort { get; set; } = null;

        /// <summary>
        /// <c>Smb.MinDialect</c>: 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1, at most <c>Smb.MaxDialect</c>. Restart.
        /// </summary>
        public string? SmbMinDialect { get; set; } = null;

        /// <summary>
        /// <c>Smb.MaxDialect</c>: 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1, at least <c>Smb.MinDialect</c>. Restart.
        /// </summary>
        public string? SmbMaxDialect { get; set; } = null;

        /// <summary>
        /// <c>Smb.ServerName</c>: 1 to 15 letters, digits, and '-'; an empty string clears it (the host name). Restart.
        /// </summary>
        public string? SmbServerName { get; set; } = null;

        /// <summary>
        /// <c>Smb.AllowGuest</c>. Live (new connections).
        /// </summary>
        public bool? SmbAllowGuest { get; set; } = null;

        /// <summary>
        /// <c>Smb.PreviousVersions</c>. Live.
        /// </summary>
        public bool? SmbPreviousVersions { get; set; } = null;

        /// <summary>
        /// <c>Smb.GuestUid</c>: 0 to 4294967294. Live.
        /// </summary>
        public long? SmbGuestUid { get; set; } = null;

        /// <summary>
        /// <c>Smb.GuestGid</c>: 0 to 4294967294. Live.
        /// </summary>
        public long? SmbGuestGid { get; set; } = null;

        /// <summary>
        /// <c>Smb.MinAccountPasswordLength</c>: 8 to 128. Live.
        /// </summary>
        public int? SmbMinAccountPasswordLength { get; set; } = null;

        /// <summary>
        /// <c>Smb.MaxConnections</c>: 1 to 1000000. Restart.
        /// </summary>
        public int? SmbMaxConnections { get; set; } = null;

        /// <summary>
        /// <c>Smb.MaxCredits</c>: 1 to 65535. Live, for new connections.
        /// </summary>
        public int? SmbMaxCredits { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.Seeds</c>: host names of the separate storage nodes. Live between two lists that are not empty; otherwise at the next start.
        /// </summary>
        public List<string>? DistributedSeeds { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.WriteTimeoutMs</c>: milliseconds that writing a shard may take without progress. 1000 to 600000. Live.
        /// </summary>
        public int? DistributedWriteTimeoutMs { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.HedgeAfterMs</c>: milliseconds before a slow read of a shard is tried on another storage node as well; 0 for never. 0 to 10000. Live.
        /// </summary>
        public int? DistributedHedgeAfterMs { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.StorageNodeHealthIntervalSeconds</c>: seconds between two checks of every storage node. 1 to 60. Live.
        /// </summary>
        public int? DistributedStorageNodeHealthIntervalSeconds { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.StorageNodeSuspectAfterSeconds</c>: seconds without an answer until a storage node is Suspect. 5 to 600. Live.
        /// </summary>
        public int? DistributedStorageNodeSuspectAfterSeconds { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.StorageNodeDownAfterSeconds</c>: seconds without an answer until a storage node is Down; more than StorageNodeSuspectAfterSeconds. 10 to 3600. Live.
        /// </summary>
        public int? DistributedStorageNodeDownAfterSeconds { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.RepairDelaySeconds</c>: seconds a storage node must be Down before its data is rebuilt elsewhere. 0 to 86400. Live.
        /// </summary>
        public int? DistributedRepairDelaySeconds { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.RepairConcurrency</c>: extents that this controller repairs or moves at once. 1 to 256. Live.
        /// </summary>
        public int? DistributedRepairConcurrency { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.RepairBytesPerSecond</c>: bytes per second that this controller reads for repair and moves. 1048576 to 10737418240. Live.
        /// </summary>
        public long? DistributedRepairBytesPerSecond { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.OrphanGraceSeconds</c>: seconds a file without a record must be known before it is reported. 3600 to 2592000. Live.
        /// </summary>
        public int? DistributedOrphanGraceSeconds { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.RebalanceTolerancePercent</c>: percentage points that the fill of a volume may differ from the mean after a rebalance. 1 to 50. Live.
        /// </summary>
        public int? DistributedRebalanceTolerancePercent { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.VolumeErrorLimit</c>: errors of a volume in an hour before it is drained. 1 to 10000. Live.
        /// </summary>
        public int? DistributedVolumeErrorLimit { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.RunBackgroundJobs</c>: whether this controller deletes, repairs, drains, and rebalances. Live.
        /// </summary>
        public bool? DistributedRunBackgroundJobs { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.InProcessStorageNode.Scrub.IntervalHours</c>: hours between two checks of all stored bytes of the in-process storage node. 1 to 8760. Live.
        /// </summary>
        public int? DistributedScrubIntervalHours { get; set; } = null;

        /// <summary>
        /// <c>Storage.Distributed.InProcessStorageNode.Scrub.BytesPerSecond</c>: bytes per second that the in-process storage node reads for that check. 1048576 to 10737418240. Live.
        /// </summary>
        public long? DistributedScrubBytesPerSecond { get; set; } = null;

        /// <summary>
        /// Whether the request changes any analytics setting.
        /// </summary>
        /// <returns>True when an Analytics field is supplied.</returns>
        public bool TouchesAnalyticsSettings()
        {
            return AnalyticsEnabled.HasValue
                || AnalyticsFlushIntervalSeconds.HasValue
                || AnalyticsSampleIntervalSeconds.HasValue
                || AnalyticsMinuteRetentionHours.HasValue
                || AnalyticsQuarterHourRetentionDays.HasValue
                || AnalyticsHourRetentionDays.HasValue
                || AnalyticsSixHourRetentionDays.HasValue
                || AnalyticsMemoryMaxBytes.HasValue
                || AnalyticsMaxSeries.HasValue
                || AnalyticsMaxContainers.HasValue
                || AnalyticsRecorderStripes.HasValue
                || AnalyticsExcludePaths != null
                || AnalyticsSlowRequestThresholdMs.HasValue
                || AnalyticsSlowRequestMaxPerMinute.HasValue
                || AnalyticsSlowRequestRetentionDays.HasValue
                || AnalyticsCaptureKeys.HasValue
                || AnalyticsKeySampleRate.HasValue
                || AnalyticsTopKeysPerContainer.HasValue
                || AnalyticsCaptureClients.HasValue;
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty update request.
        /// </summary>
        public UpdateSettingsRequest()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply the supplied fields onto a settings instance.
        /// </summary>
        /// <param name="settings">Settings to mutate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public void ApplyTo(Settings.PepperXSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            if (!String.IsNullOrWhiteSpace(LogMinimumSeverity)) settings.Logging.MinimumSeverity = LogMinimumSeverity;
            if (VerifyChecksumOnRead.HasValue) settings.Storage.VerifyChecksumOnRead = VerifyChecksumOnRead.Value;
            if (DeleteCoordinationMode.HasValue) settings.Cluster.DeleteCoordinationMode = DeleteCoordinationMode.Value;

            if (RequestHistoryEnabled.HasValue) settings.RequestHistory.Enabled = RequestHistoryEnabled.Value;
            if (RequestHistoryRetentionDays.HasValue) settings.RequestHistory.RetentionDays = RequestHistoryRetentionDays.Value;
            if (RequestHistoryMaxRequestBodyBytes.HasValue) settings.RequestHistory.MaxRequestBodyBytes = RequestHistoryMaxRequestBodyBytes.Value;
            if (RequestHistoryMaxResponseBodyBytes.HasValue) settings.RequestHistory.MaxResponseBodyBytes = RequestHistoryMaxResponseBodyBytes.Value;

            if (Mode.HasValue) settings.SetMode(Mode.Value);
            if (MemoryMaxMemoryBytes.HasValue) settings.Storage.Memory.MaxMemoryBytes = MemoryMaxMemoryBytes.Value;
            if (MemoryEvictionPolicy != null) settings.Storage.Memory.EvictionPolicy = MemoryEvictionPolicy;
            if (MemoryEvictionSampleSize.HasValue) settings.Storage.Memory.EvictionSampleSize = MemoryEvictionSampleSize.Value;
            if (MemoryActiveExpiryIntervalMs.HasValue) settings.Storage.Memory.ActiveExpiryIntervalMs = MemoryActiveExpiryIntervalMs.Value;
            if (MemoryActiveExpirySampleSize.HasValue) settings.Storage.Memory.ActiveExpirySampleSize = MemoryActiveExpirySampleSize.Value;
            if (MemoryMaxObjectBytes.HasValue) settings.Storage.Memory.MaxObjectBytes = MemoryMaxObjectBytes.Value;
            if (MemoryLockStripes.HasValue) settings.Storage.Memory.LockStripes = MemoryLockStripes.Value;

            if (StructuredSnapshotDelaySeconds.HasValue) settings.Storage.StructuredSnapshotDelaySeconds = StructuredSnapshotDelaySeconds.Value;
            if (MaxStructuredWriteBytes.HasValue) settings.Storage.MaxStructuredWriteBytes = MaxStructuredWriteBytes.Value;
            if (MaxRenderMembers.HasValue) settings.Storage.MaxRenderMembers = MaxRenderMembers.Value;
            if (MaxJsonDocumentBytes.HasValue) settings.Storage.MaxJsonDocumentBytes = MaxJsonDocumentBytes.Value;
            if (VectorExactScanThreshold.HasValue) settings.Storage.VectorExactScanThreshold = VectorExactScanThreshold.Value;

            if (RespNotifyKeyspaceEvents != null) settings.Resp.NotifyKeyspaceEvents = RespNotifyKeyspaceEvents;
            if (RespMaxTransactionCommands.HasValue) settings.Resp.MaxTransactionCommands = RespMaxTransactionCommands.Value;
            if (RespMaxSubscriptionsPerConnection.HasValue) settings.Resp.MaxSubscriptionsPerConnection = RespMaxSubscriptionsPerConnection.Value;
            if (RespPubSubOutputBufferBytes.HasValue) settings.Resp.PubSubOutputBufferBytes = RespPubSubOutputBufferBytes.Value;
            if (RespStreamNodeMaxEntries.HasValue) settings.Resp.StreamNodeMaxEntries = RespStreamNodeMaxEntries.Value;
            if (RespStreamNodeMaxBytes.HasValue) settings.Resp.StreamNodeMaxBytes = RespStreamNodeMaxBytes.Value;
            if (ScriptingEnabled.HasValue) settings.Resp.Scripting.Enabled = ScriptingEnabled.Value;
            if (ScriptingBusyReplyThresholdMs.HasValue) settings.Resp.Scripting.BusyReplyThresholdMs = ScriptingBusyReplyThresholdMs.Value;
            if (ScriptingMaxDurationMs.HasValue) settings.Resp.Scripting.MaxDurationMs = ScriptingMaxDurationMs.Value;
            if (ScriptingMaxMemoryBytes.HasValue) settings.Resp.Scripting.MaxMemoryBytes = ScriptingMaxMemoryBytes.Value;
            if (ScriptingMaxTotalMemoryBytes.HasValue) settings.Resp.Scripting.MaxTotalMemoryBytes = ScriptingMaxTotalMemoryBytes.Value;
            if (ScriptingMaxConcurrent.HasValue) settings.Resp.Scripting.MaxConcurrent = ScriptingMaxConcurrent.Value;
            if (ScriptingMaxCommandsPerScript.HasValue) settings.Resp.Scripting.MaxCommandsPerScript = ScriptingMaxCommandsPerScript.Value;
            if (ScriptingMaxScriptBytes.HasValue) settings.Resp.Scripting.MaxScriptBytes = ScriptingMaxScriptBytes.Value;
            if (ScriptingMaxReplyDepth.HasValue) settings.Resp.Scripting.MaxReplyDepth = ScriptingMaxReplyDepth.Value;
            if (ScriptingMaxCachedScripts.HasValue) settings.Resp.Scripting.MaxCachedScripts = ScriptingMaxCachedScripts.Value;
            if (ScriptingMaxCacheBytes.HasValue) settings.Resp.Scripting.MaxCacheBytes = ScriptingMaxCacheBytes.Value;
            if (ScriptingAllowOnCommandInterface.HasValue) settings.Resp.Scripting.AllowOnCommandInterface = ScriptingAllowOnCommandInterface.Value;
            if (ScriptingAllowOnMcp.HasValue) settings.Resp.Scripting.AllowOnMcp = ScriptingAllowOnMcp.Value;
            if (ScriptingSharedPathEnabled.HasValue) settings.Resp.Scripting.SharedPathEnabled = ScriptingSharedPathEnabled.Value;
            if (RequestHistoryMemoryMaxEntries.HasValue) settings.RequestHistory.MemoryMaxEntries = RequestHistoryMemoryMaxEntries.Value;
            if (AnalyticsEnabled.HasValue) settings.Analytics.Enabled = AnalyticsEnabled.Value;
            if (AnalyticsFlushIntervalSeconds.HasValue) settings.Analytics.FlushIntervalSeconds = AnalyticsFlushIntervalSeconds.Value;
            if (AnalyticsSampleIntervalSeconds.HasValue) settings.Analytics.SampleIntervalSeconds = AnalyticsSampleIntervalSeconds.Value;
            if (AnalyticsMinuteRetentionHours.HasValue) settings.Analytics.MinuteRetentionHours = AnalyticsMinuteRetentionHours.Value;
            if (AnalyticsQuarterHourRetentionDays.HasValue) settings.Analytics.QuarterHourRetentionDays = AnalyticsQuarterHourRetentionDays.Value;
            if (AnalyticsHourRetentionDays.HasValue) settings.Analytics.HourRetentionDays = AnalyticsHourRetentionDays.Value;
            if (AnalyticsSixHourRetentionDays.HasValue) settings.Analytics.SixHourRetentionDays = AnalyticsSixHourRetentionDays.Value;
            if (AnalyticsMemoryMaxBytes.HasValue) settings.Analytics.MemoryMaxBytes = AnalyticsMemoryMaxBytes.Value;
            if (AnalyticsMaxSeries.HasValue) settings.Analytics.MaxSeries = AnalyticsMaxSeries.Value;
            if (AnalyticsMaxContainers.HasValue) settings.Analytics.MaxContainers = AnalyticsMaxContainers.Value;
            if (AnalyticsRecorderStripes.HasValue) settings.Analytics.RecorderStripes = AnalyticsRecorderStripes.Value;
            if (AnalyticsExcludePaths != null) settings.Analytics.ExcludePaths = new System.Collections.Generic.List<string>(AnalyticsExcludePaths);
            if (AnalyticsSlowRequestThresholdMs.HasValue) settings.Analytics.SlowRequestThresholdMs = AnalyticsSlowRequestThresholdMs.Value;
            if (AnalyticsSlowRequestMaxPerMinute.HasValue) settings.Analytics.SlowRequestMaxPerMinute = AnalyticsSlowRequestMaxPerMinute.Value;
            if (AnalyticsSlowRequestRetentionDays.HasValue) settings.Analytics.SlowRequestRetentionDays = AnalyticsSlowRequestRetentionDays.Value;
            if (AnalyticsCaptureKeys.HasValue) settings.Analytics.CaptureKeys = AnalyticsCaptureKeys.Value;
            if (AnalyticsKeySampleRate.HasValue) settings.Analytics.KeySampleRate = AnalyticsKeySampleRate.Value;
            if (AnalyticsTopKeysPerContainer.HasValue) settings.Analytics.TopKeysPerContainer = AnalyticsTopKeysPerContainer.Value;
            if (AnalyticsCaptureClients.HasValue) settings.Analytics.CaptureClients = AnalyticsCaptureClients.Value;

            if (S3BaseDomains != null) settings.S3.BaseDomains = S3.S3VirtualHost.NormalizeAll(S3BaseDomains);
            if (S3DefaultChecksumAlgorithm != null) settings.S3.DefaultChecksumAlgorithm = ParseDefaultChecksumAlgorithm(S3DefaultChecksumAlgorithm);
            if (S3VerifyChunkSignatures.HasValue) settings.S3.VerifyChunkSignatures = S3VerifyChunkSignatures.Value;
            if (S3AttestEncryptionAtRest.HasValue) settings.S3.AttestEncryptionAtRest = S3AttestEncryptionAtRest.Value;
            if (MaxUserMetadataBytes.HasValue) settings.Storage.MaxUserMetadataBytes = MaxUserMetadataBytes.Value;
            if (SnapshotsEnabled.HasValue) settings.Snapshots.Enabled = SnapshotsEnabled.Value;
            if (SnapshotsMaxPerContainer.HasValue) settings.Snapshots.MaxPerContainer = SnapshotsMaxPerContainer.Value;
            if (SnapshotsMaxCaptureStallMs.HasValue) settings.Snapshots.MaxCaptureStallMs = SnapshotsMaxCaptureStallMs.Value;
            if (SnapshotsCaptureAttempts.HasValue) settings.Snapshots.CaptureAttempts = SnapshotsCaptureAttempts.Value;
            if (SnapshotsCloneCopyBatchSize.HasValue) settings.Snapshots.CloneCopyBatchSize = SnapshotsCloneCopyBatchSize.Value;
            if (SnapshotsExclusiveBytesIntervalSeconds.HasValue) settings.Snapshots.ExclusiveBytesIntervalSeconds = SnapshotsExclusiveBytesIntervalSeconds.Value;
            if (SnapshotsStaleJobSeconds.HasValue) settings.Snapshots.StaleJobSeconds = SnapshotsStaleJobSeconds.Value;
            if (FilesPieceBytes.HasValue) settings.Files.PieceBytes = FilesPieceBytes.Value;
            if (FilesInlineMaxBytes.HasValue) settings.Files.InlineMaxBytes = FilesInlineMaxBytes.Value;
            if (FilesManifestCheckpointEvery.HasValue) settings.Files.ManifestCheckpointEvery = FilesManifestCheckpointEvery.Value;
            if (FilesDefaultFileMode.HasValue) settings.Files.DefaultFileMode = FilesDefaultFileMode.Value;
            if (FilesDefaultDirectoryMode.HasValue) settings.Files.DefaultDirectoryMode = FilesDefaultDirectoryMode.Value;
            if (FilesDefaultUid.HasValue) settings.Files.DefaultUid = FilesDefaultUid.Value;
            if (FilesDefaultGid.HasValue) settings.Files.DefaultGid = FilesDefaultGid.Value;
            if (FilesFeatureCheckIntervalSeconds.HasValue) settings.Files.FeatureCheckIntervalSeconds = FilesFeatureCheckIntervalSeconds.Value;
            if (FilesEntryCacheEntries.HasValue) settings.Files.EntryCacheEntries = FilesEntryCacheEntries.Value;
            if (FilesWriteBackMaxBytes.HasValue) settings.Files.WriteBackMaxBytes = FilesWriteBackMaxBytes.Value;
            if (FilesWriteBackMaxAgeMs.HasValue) settings.Files.WriteBackMaxAgeMs = FilesWriteBackMaxAgeMs.Value;
            if (FilesCompactionMaxBytesPerSecond.HasValue) settings.Files.CompactionMaxBytesPerSecond = FilesCompactionMaxBytesPerSecond.Value;
            if (FilesLockLeaseSeconds.HasValue) settings.Files.LockLeaseSeconds = FilesLockLeaseSeconds.Value;
            if (FilesRecallTimeoutSeconds.HasValue) settings.Files.RecallTimeoutSeconds = FilesRecallTimeoutSeconds.Value;
            if (FilesRenameBatchKeys.HasValue) settings.Files.RenameBatchKeys = FilesRenameBatchKeys.Value;
            if (FilesRenameWorkers.HasValue) settings.Files.RenameWorkers = FilesRenameWorkers.Value;
            if (FilesDeferredDeleteIntervalSeconds.HasValue) settings.Files.DeferredDeleteIntervalSeconds = FilesDeferredDeleteIntervalSeconds.Value;
            if (FilesDeferredDeleteBatchSize.HasValue) settings.Files.DeferredDeleteBatchSize = FilesDeferredDeleteBatchSize.Value;
            if (FilesMaxSymlinkDepth.HasValue) settings.Files.MaxSymlinkDepth = FilesMaxSymlinkDepth.Value;
            if (FilesMaxLinkCount.HasValue) settings.Files.MaxLinkCount = FilesMaxLinkCount.Value;
            if (FilesDeferredDeleteWorkers.HasValue) settings.Files.DeferredDeleteWorkers = FilesDeferredDeleteWorkers.Value;
            if (JobsLeaseSeconds.HasValue) settings.Jobs.LeaseSeconds = JobsLeaseSeconds.Value;
            if (JobsPollMs.HasValue) settings.Jobs.PollMs = JobsPollMs.Value;
            if (JobsMaxAttempts.HasValue) settings.Jobs.MaxAttempts = JobsMaxAttempts.Value;
            if (JobsBackoffBaseSeconds.HasValue) settings.Jobs.BackoffBaseSeconds = JobsBackoffBaseSeconds.Value;
            if (JobsBackoffMaxSeconds.HasValue) settings.Jobs.BackoffMaxSeconds = JobsBackoffMaxSeconds.Value;
            if (JobsRetentionHours.HasValue) settings.Jobs.RetentionHours = JobsRetentionHours.Value;
            if (JobsSchedulerIntervalMs.HasValue) settings.Jobs.SchedulerIntervalMs = JobsSchedulerIntervalMs.Value;
            if (JobsSummaryIntervalSeconds.HasValue) settings.Jobs.SummaryIntervalSeconds = JobsSummaryIntervalSeconds.Value;
            if (NfsSnapshotDirectory.HasValue) settings.Nfs.SnapshotDirectory = NfsSnapshotDirectory.Value;
            if (NfsGracePeriodSeconds.HasValue) settings.Nfs.GracePeriodSeconds = NfsGracePeriodSeconds.Value;
            if (FilesEnforceModeBits.HasValue) settings.Files.EnforceModeBits = FilesEnforceModeBits.Value;
            if (NfsEnabled.HasValue) settings.Nfs.Enabled = NfsEnabled.Value;
            if (NfsHostname != null) settings.Nfs.Hostname = NfsHostname;
            if (NfsPort.HasValue) settings.Nfs.Port = NfsPort.Value;
            if (NfsMountPort.HasValue) settings.Nfs.MountPort = NfsMountPort.Value;
            if (NfsLockManagerPort.HasValue) settings.Nfs.LockManagerPort = NfsLockManagerPort.Value;
            if (NfsRpcBindPort.HasValue) settings.Nfs.RpcBindPort = NfsRpcBindPort.Value;
            if (NfsNsmPort.HasValue) settings.Nfs.NsmPort = NfsNsmPort.Value;
            if (NfsEnableNsmUdp.HasValue) settings.Nfs.EnableNsmUdp = NfsEnableNsmUdp.Value;
            if (NfsServerHostnames != null) settings.Nfs.ServerHostnames = new List<string>(NfsServerHostnames);
            if (NfsEnableV3.HasValue) settings.Nfs.EnableV3 = NfsEnableV3.Value;
            if (NfsEnableV40.HasValue) settings.Nfs.EnableV40 = NfsEnableV40.Value;
            if (NfsEnableV41.HasValue) settings.Nfs.EnableV41 = NfsEnableV41.Value;
            if (NfsEnableV42.HasValue) settings.Nfs.EnableV42 = NfsEnableV42.Value;
            if (NfsTlsPemCertificateFile != null) settings.Nfs.Tls.PemCertificateFile = NfsTlsPemCertificateFile.Length == 0 ? null : NfsTlsPemCertificateFile;
            if (NfsTlsPemPrivateKeyFile != null) settings.Nfs.Tls.PemPrivateKeyFile = NfsTlsPemPrivateKeyFile.Length == 0 ? null : NfsTlsPemPrivateKeyFile;
            if (NfsTlsRequired.HasValue) settings.Nfs.Tls.Required = NfsTlsRequired.Value;
            if (NfsProxyProtocolEnabled.HasValue) settings.Nfs.ProxyProtocol.Enabled = NfsProxyProtocolEnabled.Value;
            if (NfsTrustedProxies != null) settings.Nfs.ProxyProtocol.TrustedProxies = new List<string>(NfsTrustedProxies);
            if (NfsProxyProtocolHeaderTimeoutMs.HasValue) settings.Nfs.ProxyProtocol.HeaderTimeoutMs = NfsProxyProtocolHeaderTimeoutMs.Value;
            if (NfsMaxConnections.HasValue) settings.Nfs.MaxConnections = NfsMaxConnections.Value;
            if (NfsMaxIoBytes.HasValue) settings.Nfs.MaxIoBytes = NfsMaxIoBytes.Value;
            if (SmbEnabled.HasValue) settings.Smb.Enabled = SmbEnabled.Value;
            if (SmbPort.HasValue) settings.Smb.Port = SmbPort.Value;
            if (SmbMinDialect != null) settings.Smb.MinDialect = SmbMinDialect.Trim();
            if (SmbMaxDialect != null) settings.Smb.MaxDialect = SmbMaxDialect.Trim();
            if (SmbServerName != null) settings.Smb.ServerName = SmbServerName.Trim().Length == 0 ? null : SmbServerName.Trim();
            if (SmbPreviousVersions.HasValue) settings.Smb.PreviousVersions = SmbPreviousVersions.Value;
            if (SmbAllowGuest.HasValue) settings.Smb.AllowGuest = SmbAllowGuest.Value;
            if (SmbGuestUid.HasValue) settings.Smb.GuestUid = SmbGuestUid.Value;
            if (SmbGuestGid.HasValue) settings.Smb.GuestGid = SmbGuestGid.Value;
            if (SmbMinAccountPasswordLength.HasValue) settings.Smb.MinAccountPasswordLength = SmbMinAccountPasswordLength.Value;
            if (SmbMaxConnections.HasValue) settings.Smb.MaxConnections = SmbMaxConnections.Value;
            if (SmbMaxCredits.HasValue) settings.Smb.MaxCredits = SmbMaxCredits.Value;

            Settings.DistributedStorageSettings distributed = settings.Storage.Distributed;
            if (DistributedSeeds != null) distributed.Seeds = DistributedSeeds.ConvertAll(seed => seed.Trim());
            if (DistributedWriteTimeoutMs.HasValue) distributed.WriteTimeoutMs = DistributedWriteTimeoutMs.Value;
            if (DistributedHedgeAfterMs.HasValue) distributed.HedgeAfterMs = DistributedHedgeAfterMs.Value;
            if (DistributedStorageNodeHealthIntervalSeconds.HasValue) distributed.StorageNodeHealthIntervalSeconds = DistributedStorageNodeHealthIntervalSeconds.Value;
            if (DistributedStorageNodeSuspectAfterSeconds.HasValue) distributed.StorageNodeSuspectAfterSeconds = DistributedStorageNodeSuspectAfterSeconds.Value;
            if (DistributedStorageNodeDownAfterSeconds.HasValue) distributed.StorageNodeDownAfterSeconds = DistributedStorageNodeDownAfterSeconds.Value;
            if (DistributedRepairDelaySeconds.HasValue) distributed.RepairDelaySeconds = DistributedRepairDelaySeconds.Value;
            if (DistributedRepairConcurrency.HasValue) distributed.RepairConcurrency = DistributedRepairConcurrency.Value;
            if (DistributedRepairBytesPerSecond.HasValue) distributed.RepairBytesPerSecond = DistributedRepairBytesPerSecond.Value;
            if (DistributedOrphanGraceSeconds.HasValue) distributed.OrphanGraceSeconds = DistributedOrphanGraceSeconds.Value;
            if (DistributedRebalanceTolerancePercent.HasValue) distributed.RebalanceTolerancePercent = DistributedRebalanceTolerancePercent.Value;
            if (DistributedVolumeErrorLimit.HasValue) distributed.VolumeErrorLimit = DistributedVolumeErrorLimit.Value;
            if (DistributedRunBackgroundJobs.HasValue) distributed.RunBackgroundJobs = DistributedRunBackgroundJobs.Value;
            if (DistributedScrubIntervalHours.HasValue) distributed.InProcessStorageNode.Scrub.IntervalHours = DistributedScrubIntervalHours.Value;
            if (DistributedScrubBytesPerSecond.HasValue) distributed.InProcessStorageNode.Scrub.BytesPerSecond = DistributedScrubBytesPerSecond.Value;
        }

        /// <summary>
        /// Parse an <see cref="S3DefaultChecksumAlgorithm"/> value: <c>Crc64Nvme</c> (or the S3 name <c>CRC64NVME</c>)
        /// or <c>None</c>, without regard to case.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="algorithm">The algorithm when the result is true.</param>
        /// <returns>True when the value is one of the two.</returns>
        public static bool TryParseDefaultChecksumAlgorithm(string? value, out S3.S3ChecksumAlgorithmEnum algorithm)
        {
            algorithm = S3.S3ChecksumAlgorithmEnum.None;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim();
            if (String.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase)) return true;
            if (String.Equals(trimmed, "Crc64Nvme", StringComparison.OrdinalIgnoreCase))
            {
                algorithm = S3.S3ChecksumAlgorithmEnum.Crc64Nvme;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Whether the request changes any Memory-mode setting that applies live.
        /// </summary>
        /// <returns>True when a Memory setting is supplied.</returns>
        public bool TouchesMemorySettings()
        {
            return MemoryMaxMemoryBytes.HasValue
                || MemoryEvictionPolicy != null
                || MemoryEvictionSampleSize.HasValue
                || MemoryActiveExpiryIntervalMs.HasValue
                || MemoryActiveExpirySampleSize.HasValue
                || MemoryMaxObjectBytes.HasValue;
        }

        #endregion

        #region Private-Methods

        private static S3.S3ChecksumAlgorithmEnum ParseDefaultChecksumAlgorithm(string value)
        {
            S3.S3ChecksumAlgorithmEnum algorithm;
            if (!TryParseDefaultChecksumAlgorithm(value, out algorithm))
                throw new ArgumentOutOfRangeException(nameof(S3DefaultChecksumAlgorithm), "S3DefaultChecksumAlgorithm must be Crc64Nvme or None.");
            return algorithm;
        }

        #endregion
    }
}
