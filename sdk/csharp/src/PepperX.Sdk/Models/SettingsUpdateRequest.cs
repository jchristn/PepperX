namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A partial settings update for <c>PUT /v1.0/admin/settings</c>. Only the properties that are set are sent; the server
    /// saves the result to its settings file. Out-of-range values are refused with 400 naming the field.
    /// </summary>
    public class SettingsUpdateRequest
    {
        #region Public-Members

        /// <summary>Minimum log severity.</summary>
        public string? LogMinimumSeverity { get; set; } = null;

        /// <summary>Verify extent checksums on read.</summary>
        public bool? VerifyChecksumOnRead { get; set; } = null;

        /// <summary><c>Cluster</c> or <c>Local</c>.</summary>
        public string? DeleteCoordinationMode { get; set; } = null;

        /// <summary>Record request history.</summary>
        public bool? RequestHistoryEnabled { get; set; } = null;

        /// <summary>Days request history is kept.</summary>
        public int? RequestHistoryRetentionDays { get; set; } = null;

        /// <summary>Most request-body bytes captured per entry.</summary>
        public int? RequestHistoryMaxRequestBodyBytes { get; set; } = null;

        /// <summary>Most response-body bytes captured per entry.</summary>
        public int? RequestHistoryMaxResponseBodyBytes { get; set; } = null;

        /// <summary>Request history ring size in Memory mode, 0 to 1000000.</summary>
        public int? RequestHistoryMemoryMaxEntries { get; set; } = null;

        /// <summary>Mode for the next start. A switch carries a data-loss warning in the response.</summary>
        public ServerModeEnum? Mode { get; set; } = null;

        /// <summary>Memory limit in bytes: 0 (75% of available memory) or 16 MiB to 1 TiB.</summary>
        public long? MemoryMaxMemoryBytes { get; set; } = null;

        /// <summary>Eviction policy, for example <c>allkeys-lru</c>.</summary>
        public string? MemoryEvictionPolicy { get; set; } = null;

        /// <summary>Keys sampled per eviction decision, 1 to 64.</summary>
        public int? MemoryEvictionSampleSize { get; set; } = null;

        /// <summary>Milliseconds between active expiry passes, 10 to 10000.</summary>
        public int? MemoryActiveExpiryIntervalMs { get; set; } = null;

        /// <summary>Keys sampled per active expiry pass, 1 to 1000.</summary>
        public int? MemoryActiveExpirySampleSize { get; set; } = null;

        /// <summary>Largest single value in Memory mode, 1 KiB to 1 TiB.</summary>
        public long? MemoryMaxObjectBytes { get; set; } = null;

        /// <summary>Lock stripes, 64 to 65536 (next start).</summary>
        public int? MemoryLockStripes { get; set; } = null;

        /// <summary>Durable snapshot delay, 0 to 3600 seconds.</summary>
        public int? StructuredSnapshotDelaySeconds { get; set; } = null;

        /// <summary>Largest envelope write, 1 KiB to 1 GiB.</summary>
        public long? MaxStructuredWriteBytes { get; set; } = null;

        /// <summary>Most members rendered in one envelope read, 1 to 10000000.</summary>
        public int? MaxRenderMembers { get; set; } = null;

        /// <summary>Largest JSON document, 1 KiB to 1 GiB.</summary>
        public long? MaxJsonDocumentBytes { get; set; } = null;

        /// <summary>Exact vector search threshold, 0 to 1000000.</summary>
        public int? VectorExactScanThreshold { get; set; } = null;

        /// <summary>Keyspace notification flags, as in Redis <c>notify-keyspace-events</c>.</summary>
        public string? RespNotifyKeyspaceEvents { get; set; } = null;

        /// <summary>Most commands queued in one transaction, 1 to 1000000.</summary>
        public int? RespMaxTransactionCommands { get; set; } = null;

        /// <summary>Most pub/sub subscriptions per connection (next start).</summary>
        public int? RespMaxSubscriptionsPerConnection { get; set; } = null;

        /// <summary>Pub/sub output buffer per connection, 1 MiB to 1 GiB (next start).</summary>
        public long? RespPubSubOutputBufferBytes { get; set; } = null;

        /// <summary>Entries per stream node, 0 (no limit) to 1000000.</summary>
        public int? RespStreamNodeMaxEntries { get; set; } = null;

        /// <summary>Whether the node runs scripts and functions at all (next start).</summary>
        public bool? ScriptingEnabled { get; set; } = null;

        /// <summary>Milliseconds after which other clients get <c>BUSY</c> while a script runs, as Redis <c>busy-reply-threshold</c>; 0 never.</summary>
        public int? ScriptingBusyReplyThresholdMs { get; set; } = null;

        /// <summary>Longest run of one script in milliseconds; 0 means no limit.</summary>
        public int? ScriptingMaxDurationMs { get; set; } = null;

        /// <summary>Memory one script may use in bytes.</summary>
        public long? ScriptingMaxMemoryBytes { get; set; } = null;

        /// <summary>Memory all running scripts may use together in bytes (next start).</summary>
        public long? ScriptingMaxTotalMemoryBytes { get; set; } = null;

        /// <summary>Scripts that run at the same time; 0 means the processor count.</summary>
        public int? ScriptingMaxConcurrent { get; set; } = null;

        /// <summary>Commands one script may call.</summary>
        public int? ScriptingMaxCommandsPerScript { get; set; } = null;

        /// <summary>Largest script source in bytes.</summary>
        public int? ScriptingMaxScriptBytes { get; set; } = null;

        /// <summary>Deepest nesting of a script's reply.</summary>
        public int? ScriptingMaxReplyDepth { get; set; } = null;

        /// <summary>Scripts kept per container group for <c>EVALSHA</c>.</summary>
        public int? ScriptingMaxCachedScripts { get; set; } = null;

        /// <summary>Memory for compiled scripts and libraries in bytes.</summary>
        public long? ScriptingMaxCacheBytes { get; set; } = null;

        /// <summary>Whether scripts run over REST and WebSockets.</summary>
        public bool? ScriptingAllowOnCommandInterface { get; set; } = null;

        /// <summary>Whether scripts run over MCP.</summary>
        public bool? ScriptingAllowOnMcp { get; set; } = null;

        /// <summary>Whether scripts that use only their declared keys run side by side in Memory mode.</summary>
        public bool? ScriptingSharedPathEnabled { get; set; } = null;

        /// <summary>Host names of the separate storage nodes (<c>Storage.Distributed.Seeds</c>). Live between two lists that are not empty.</summary>
        public List<string>? DistributedSeeds { get; set; } = null;

        /// <summary>Milliseconds that writing a shard may take without progress, 1000 to 600000.</summary>
        public int? DistributedWriteTimeoutMs { get; set; } = null;

        /// <summary>Milliseconds before a slow read of a shard is tried on another storage node as well; 0 for never, 0 to 10000.</summary>
        public int? DistributedHedgeAfterMs { get; set; } = null;

        /// <summary>Seconds between two checks of every storage node, 1 to 60.</summary>
        public int? DistributedStorageNodeHealthIntervalSeconds { get; set; } = null;

        /// <summary>Seconds without an answer until a storage node is Suspect, 5 to 600.</summary>
        public int? DistributedStorageNodeSuspectAfterSeconds { get; set; } = null;

        /// <summary>Seconds without an answer until a storage node is Down; more than StorageNodeSuspectAfterSeconds, 10 to 3600.</summary>
        public int? DistributedStorageNodeDownAfterSeconds { get; set; } = null;

        /// <summary>Seconds a storage node must be Down before its data is rebuilt elsewhere, 0 to 86400.</summary>
        public int? DistributedRepairDelaySeconds { get; set; } = null;

        /// <summary>Extents that this controller repairs or moves at once, 1 to 256.</summary>
        public int? DistributedRepairConcurrency { get; set; } = null;

        /// <summary>Bytes per second that this controller reads for repair and moves, 1048576 to 10737418240.</summary>
        public long? DistributedRepairBytesPerSecond { get; set; } = null;

        /// <summary>Seconds a file without a record must be known before it is reported, 3600 to 2592000.</summary>
        public int? DistributedOrphanGraceSeconds { get; set; } = null;

        /// <summary>Percentage points that the fill of a volume may differ from the mean after a rebalance, 1 to 50.</summary>
        public int? DistributedRebalanceTolerancePercent { get; set; } = null;

        /// <summary>Errors of a volume in an hour before it is drained, 1 to 10000.</summary>
        public int? DistributedVolumeErrorLimit { get; set; } = null;

        /// <summary>Whether this controller deletes, repairs, drains, and rebalances.</summary>
        public bool? DistributedRunBackgroundJobs { get; set; } = null;

        /// <summary>Hours between two checks of all stored bytes of the in-process storage node, 1 to 8760.</summary>
        public int? DistributedScrubIntervalHours { get; set; } = null;

        /// <summary>Bytes per second that the in-process storage node reads for that check, 1048576 to 10737418240.</summary>
        public long? DistributedScrubBytesPerSecond { get; set; } = null;

        /// <summary>Record requests for analytics (<c>Analytics.Enabled</c>).</summary>
        public bool? AnalyticsEnabled { get; set; } = null;

        /// <summary>Seconds between recorder flushes, 5 to 60.</summary>
        public int? AnalyticsFlushIntervalSeconds { get; set; } = null;

        /// <summary>Seconds between gauge samples, 10 to 3600.</summary>
        public int? AnalyticsSampleIntervalSeconds { get; set; } = null;

        /// <summary>Hours 1-minute buckets are kept, 1 to 168 (next prune).</summary>
        public int? AnalyticsMinuteRetentionHours { get; set; } = null;

        /// <summary>Days 15-minute buckets are kept, 1 to 90 (next prune).</summary>
        public int? AnalyticsQuarterHourRetentionDays { get; set; } = null;

        /// <summary>Days 60-minute buckets are kept, 1 to 400 (next prune).</summary>
        public int? AnalyticsHourRetentionDays { get; set; } = null;

        /// <summary>Days 360-minute buckets are kept, 1 to 3650 (next prune).</summary>
        public int? AnalyticsSixHourRetentionDays { get; set; } = null;

        /// <summary>Most bytes analytics may hold in Memory mode, 1 MiB to 4 GiB.</summary>
        public long? AnalyticsMemoryMaxBytes { get; set; } = null;

        /// <summary>Most series, 100 to 100000 (new series only).</summary>
        public int? AnalyticsMaxSeries { get; set; } = null;

        /// <summary>Most containers tracked, 10 to 100000 (new containers only).</summary>
        public int? AnalyticsMaxContainers { get; set; } = null;

        /// <summary>Recorder stripes, 0 (auto) or 1 to 64 (next start).</summary>
        public int? AnalyticsRecorderStripes { get; set; } = null;

        /// <summary>REST path globs that are not recorded; replaces the list.</summary>
        public List<string>? AnalyticsExcludePaths { get; set; } = null;

        /// <summary>Slow-request threshold in milliseconds, 1 to 600000.</summary>
        public int? AnalyticsSlowRequestThresholdMs { get; set; } = null;

        /// <summary>Most slow requests kept per minute, 0 (off) to 10000.</summary>
        public int? AnalyticsSlowRequestMaxPerMinute { get; set; } = null;

        /// <summary>Days slow requests are kept, 1 to 90.</summary>
        public int? AnalyticsSlowRequestRetentionDays { get; set; } = null;

        /// <summary>Capture keys for top keys and slow requests.</summary>
        public bool? AnalyticsCaptureKeys { get; set; } = null;

        /// <summary>Sample one request in this many for top keys, 1 to 1000000.</summary>
        public int? AnalyticsKeySampleRate { get; set; } = null;

        /// <summary>Keys tracked per container, 8 to 1024.</summary>
        public int? AnalyticsTopKeysPerContainer { get; set; } = null;

        /// <summary>Capture client names.</summary>
        public bool? AnalyticsCaptureClients { get; set; } = null;

        /// <summary><c>Smb.Enabled</c>: run the SMB listener. At the next start.</summary>
        public bool? SmbEnabled { get; set; } = null;

        /// <summary><c>Smb.Port</c>, 1 to 65535. At the next start.</summary>
        public int? SmbPort { get; set; } = null;

        /// <summary><c>Smb.MinDialect</c>: 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1, at most <c>Smb.MaxDialect</c>. At the next start.</summary>
        public string? SmbMinDialect { get; set; } = null;

        /// <summary><c>Smb.MaxDialect</c>: 2.0.2, 2.1, 3.0, 3.0.2, or 3.1.1, at least <c>Smb.MinDialect</c>. At the next start.</summary>
        public string? SmbMaxDialect { get; set; } = null;

        /// <summary><c>Smb.ServerName</c>: 1 to 15 letters, digits, and '-'; an empty string clears it (the host name). At the next start.</summary>
        public string? SmbServerName { get; set; } = null;

        /// <summary><c>Smb.AllowGuest</c>: accept guest sessions. Live, for new connections.</summary>
        public bool? SmbAllowGuest { get; set; } = null;

        /// <summary><c>Smb.PreviousVersions</c>: offer snapshots as previous versions. Live.</summary>
        public bool? SmbPreviousVersions { get; set; } = null;

        /// <summary><c>Smb.GuestUid</c>, 0 to 4294967294. Live.</summary>
        public long? SmbGuestUid { get; set; } = null;

        /// <summary><c>Smb.GuestGid</c>, 0 to 4294967294. Live.</summary>
        public long? SmbGuestGid { get; set; } = null;

        /// <summary><c>Smb.MinAccountPasswordLength</c>, 8 to 128. Live.</summary>
        public int? SmbMinAccountPasswordLength { get; set; } = null;

        /// <summary><c>Smb.MaxConnections</c>, 1 to 1000000. At the next start.</summary>
        public int? SmbMaxConnections { get; set; } = null;

        /// <summary><c>Smb.MaxCredits</c>, 1 to 65535. Live, for new connections.</summary>
        public int? SmbMaxCredits { get; set; } = null;

        /// <summary><c>Files.EnforceModeBits</c>: check POSIX mode bits for file protocol requests. Live.</summary>
        public bool? FilesEnforceModeBits { get; set; } = null;

        /// <summary><c>Files.MaxLinkCount</c>: most names a file can have, 2 to 4294967294. Live.</summary>
        public long? FilesMaxLinkCount { get; set; } = null;

        /// <summary><c>Files.MaxSymlinkDepth</c>: links one path may pass through, 1 to 255. Live.</summary>
        public int? FilesMaxSymlinkDepth { get; set; } = null;

        /// <summary><c>Files.PieceBytes</c>, 1048576 to 67108864. Live, for new containers.</summary>
        public int? FilesPieceBytes { get; set; } = null;

        /// <summary><c>Files.InlineMaxBytes</c>, 0 (never) to 65536. Live, for content written afterwards.</summary>
        public int? FilesInlineMaxBytes { get; set; } = null;

        /// <summary><c>Files.ManifestCheckpointEvery</c>, 1 to 4096. Live.</summary>
        public int? FilesManifestCheckpointEvery { get; set; } = null;

        /// <summary><c>Files.DefaultFileMode</c>, a decimal number, 0 to 4095 (octal 07777); octal 0644 is 420. Live, for files written afterwards.</summary>
        public int? FilesDefaultFileMode { get; set; } = null;

        /// <summary><c>Files.DefaultDirectoryMode</c>, a decimal number, 0 to 4095 (octal 07777); octal 0755 is 493. Live, for folders created afterwards.</summary>
        public int? FilesDefaultDirectoryMode { get; set; } = null;

        /// <summary><c>Files.DefaultUid</c>, 0 to 4294967294. Live, for objects written afterwards.</summary>
        public long? FilesDefaultUid { get; set; } = null;

        /// <summary><c>Files.DefaultGid</c>, 0 to 4294967294. Live, for objects written afterwards.</summary>
        public long? FilesDefaultGid { get; set; } = null;

        /// <summary><c>Files.FeatureCheckIntervalSeconds</c>, 1 to 3600. Live.</summary>
        public int? FilesFeatureCheckIntervalSeconds { get; set; } = null;

        /// <summary><c>Files.EntryCacheEntries</c>, 0 (off) to 10000000. Live.</summary>
        public int? FilesEntryCacheEntries { get; set; } = null;

        /// <summary><c>Files.WriteBackMaxBytes</c>, 16777216 to 17179869184. Live.</summary>
        public long? FilesWriteBackMaxBytes { get; set; } = null;

        /// <summary><c>Files.WriteBackMaxAgeMs</c>, 100 to 60000. Live.</summary>
        public int? FilesWriteBackMaxAgeMs { get; set; } = null;

        /// <summary><c>Files.CompactionMaxBytesPerSecond</c>, 0 (off) to 4294967296. Live.</summary>
        public long? FilesCompactionMaxBytesPerSecond { get; set; } = null;

        /// <summary><c>Files.LockLeaseSeconds</c>, 15 to 600. Live.</summary>
        public int? FilesLockLeaseSeconds { get; set; } = null;

        /// <summary><c>Files.RenameBatchKeys</c>, 10 to 100000. Live.</summary>
        public int? FilesRenameBatchKeys { get; set; } = null;

        /// <summary><c>Files.RenameWorkers</c>, 0 to 16. At the next start.</summary>
        public int? FilesRenameWorkers { get; set; } = null;

        /// <summary><c>Files.DeferredDeleteIntervalSeconds</c>, 1 to 3600. Live.</summary>
        public int? FilesDeferredDeleteIntervalSeconds { get; set; } = null;

        /// <summary><c>Files.DeferredDeleteBatchSize</c>, 1 to 10000. Live.</summary>
        public int? FilesDeferredDeleteBatchSize { get; set; } = null;

        /// <summary><c>Files.DeferredDeleteWorkers</c>, 0 to 16. At the next start.</summary>
        public int? FilesDeferredDeleteWorkers { get; set; } = null;

        /// <summary><c>Nfs.Enabled</c>: run the NFS listeners. At the next start.</summary>
        public bool? NfsEnabled { get; set; } = null;

        /// <summary><c>Nfs.Hostname</c>: <c>*</c> (or an empty string) for every IPv4 address, an IP address, or a host name. At the next start.</summary>
        public string? NfsHostname { get; set; } = null;

        /// <summary><c>Nfs.Port</c>, 1 to 65535. At the next start.</summary>
        public int? NfsPort { get; set; } = null;

        /// <summary><c>Nfs.MountPort</c>, 1 to 65535. At the next start.</summary>
        public int? NfsMountPort { get; set; } = null;

        /// <summary><c>Nfs.LockManagerPort</c>, 1 to 65535. At the next start.</summary>
        public int? NfsLockManagerPort { get; set; } = null;

        /// <summary><c>Nfs.RpcBindPort</c>, 0 (off) to 65535. At the next start.</summary>
        public int? NfsRpcBindPort { get; set; } = null;

        /// <summary><c>Nfs.NsmPort</c>, 0 (a free port) to 65535. At the next start.</summary>
        public int? NfsNsmPort { get; set; } = null;

        /// <summary><c>Nfs.EnableNsmUdp</c>: hear over UDP that an NFSv3 client restarted. Such a message can be forged, and releases the client's locks. At the next start.</summary>
        public bool? NfsEnableNsmUdp { get; set; } = null;

        /// <summary><c>Nfs.ServerHostnames</c>: names and addresses clients mount by. Live.</summary>
        public List<string>? NfsServerHostnames { get; set; } = null;

        /// <summary><c>Nfs.EnableV3</c>. At the next start.</summary>
        public bool? NfsEnableV3 { get; set; } = null;

        /// <summary><c>Nfs.EnableV40</c>. At the next start.</summary>
        public bool? NfsEnableV40 { get; set; } = null;

        /// <summary><c>Nfs.EnableV41</c>. At the next start.</summary>
        public bool? NfsEnableV41 { get; set; } = null;

        /// <summary><c>Nfs.EnableV42</c>. At the next start.</summary>
        public bool? NfsEnableV42 { get; set; } = null;

        /// <summary><c>Nfs.Tls.PemCertificateFile</c>: a PEM file the controller can read; an empty string clears it. At the next start.</summary>
        public string? NfsTlsPemCertificateFile { get; set; } = null;

        /// <summary><c>Nfs.Tls.PemPrivateKeyFile</c>: a PEM file the controller can read; an empty string clears it. At the next start.</summary>
        public string? NfsTlsPemPrivateKeyFile { get; set; } = null;

        /// <summary><c>Nfs.Tls.Required</c>; needs a certificate. At the next start.</summary>
        public bool? NfsTlsRequired { get; set; } = null;

        /// <summary><c>Nfs.GracePeriodSeconds</c>, 15 to 600. Live, for grace periods begun afterwards.</summary>
        public int? NfsGracePeriodSeconds { get; set; } = null;

        /// <summary><c>Nfs.SnapshotDirectory</c>: a hidden <c>.snapshot</c> in every folder. Live.</summary>
        public bool? NfsSnapshotDirectory { get; set; } = null;

        /// <summary><c>Nfs.ProxyProtocol.Enabled</c>; needs trusted proxies. At the next start.</summary>
        public bool? NfsProxyProtocolEnabled { get; set; } = null;

        /// <summary><c>Nfs.ProxyProtocol.TrustedProxies</c>: addresses or CIDR ranges. At the next start.</summary>
        public List<string>? NfsTrustedProxies { get; set; } = null;

        /// <summary><c>Nfs.ProxyProtocol.HeaderTimeoutMs</c>, 100 to 60000. At the next start.</summary>
        public int? NfsProxyProtocolHeaderTimeoutMs { get; set; } = null;

        /// <summary><c>Nfs.MaxConnections</c>, 1 to 65536. At the next start.</summary>
        public int? NfsMaxConnections { get; set; } = null;

        /// <summary><c>Nfs.MaxIoBytes</c>, 65536 to 4194304. At the next start.</summary>
        public int? NfsMaxIoBytes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty update that changes nothing.
        /// </summary>
        public SettingsUpdateRequest()
        {
        }

        #endregion
    }
}
