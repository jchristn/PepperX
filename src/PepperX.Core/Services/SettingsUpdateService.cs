namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Applies <c>PUT /v1.0/admin/settings</c> and <c>PUT /v1.0/admin/memory</c> (M13-04, section 4): validates
    /// every field against its documented range (an out-of-range value is a 400 naming the field), applies the
    /// change to the running settings, makes the live settings take effect at once (eviction policy, memory limit,
    /// sampling, active expiry, keyspace notification flags, snapshot delay, and the structured-value caps), saves
    /// the settings file, and reports which changes applied live and which need a restart, with a data-loss
    /// warning on a mode switch (D14).
    /// </summary>
    public sealed class SettingsUpdateService
    {
        #region Public-Members

        /// <summary>
        /// Whether to save the settings file after an update. Default true.
        /// </summary>
        public bool Persist { get; set; } = true;

        /// <summary>
        /// The snapshot writer whose delay changes live (Durable mode), or null.
        /// </summary>
        public StructuredSnapshotWriter? Snapshots { get; set; } = null;

        /// <summary>
        /// The data-type engine whose caps change live, or null.
        /// </summary>
        public IDataTypeEngine? Engine { get; set; } = null;

        /// <summary>
        /// Called after an update that changes any <c>Analytics</c> setting, with the live analytics settings, so
        /// the recorder, flusher, sampler, and store apply them at once (M25.8). Null when analytics is not wired.
        /// </summary>
        public Action<AnalyticsSettings>? AnalyticsApplied { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly string _Header = "[SettingsUpdateService] ";
        private readonly PepperXSettings _Settings;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly MemoryStore? _MemoryStore;
        private readonly ServerModeEnum _RunningMode;
        private readonly object _Sync = new object();

        private static readonly long _KiB = 1024L;
        private static readonly long _MiB = 1024L * 1024L;
        private static readonly long _GiB = 1024L * 1024L * 1024L;
        private static readonly long _TiB = 1024L * 1024L * 1024L * 1024L;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">The running node's settings (changed in place).</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <param name="memoryStore">The Memory store in Memory mode, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public SettingsUpdateService(PepperXSettings settings, string nodeId, LoggingModule? logging, MemoryStore? memoryStore)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            _Logging = logging;
            _MemoryStore = memoryStore;
            _RunningMode = memoryStore != null ? ServerModeEnum.Memory : settings.GetMode();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The current settings view.
        /// </summary>
        /// <returns>Settings response.</returns>
        public ServerSettingsResponse Read()
        {
            return ServerSettingsResponse.FromSettings(_Settings, _NodeId);
        }

        /// <summary>
        /// Validate, apply, make live, save, and report an update.
        /// </summary>
        /// <param name="update">The update.</param>
        /// <returns>The settings after the update, with <c>AppliedLive</c>, <c>RestartRequired</c>, and warnings.</returns>
        /// <exception cref="PepperXException">A field is out of range or unknown (400).</exception>
        public ServerSettingsResponse Apply(UpdateSettingsRequest update)
        {
            if (update == null) update = new UpdateSettingsRequest();
            lock (_Sync)
            {
                Validate(update);
                ServerModeEnum before = _Settings.GetMode();
                string beforePolicy = _Settings.Storage.Memory.EvictionPolicy;
                long beforeLimit = _MemoryStore != null ? _MemoryStore.MaxMemoryBytes : _Settings.Storage.Memory.MaxMemoryBytes;

                List<string> live = new List<string>();
                List<string> restart = new List<string>();
                Classify(update, live, restart);

                update.ApplyTo(_Settings);
                ApplyLive(update);

                if (Persist)
                {
                    string path = SettingsManager.ResolveSettingsPath();
                    SettingsManager.Save(_Settings, path);
                    _Logging?.Info(_Header + "settings updated and saved to " + path + " (" + live.Count + " applied live, " + restart.Count + " at the next start)");
                }

                ServerSettingsResponse response = ServerSettingsResponse.FromSettings(_Settings, _NodeId);
                response.AppliedLive = live;
                response.RestartRequired = restart;
                // RestartRequired names what waits for the next start; Warnings stays for data-loss notices only, so a
                // client can show it as an alert without filtering.

                // The warning describes what the next start does to the running node's data, so it is judged
                // against the running mode: setting the file back to the running mode loses nothing.
                ServerModeEnum after = _Settings.GetMode();
                if (after != before && after != _RunningMode)
                {
                    if (_RunningMode == ServerModeEnum.Memory)
                    {
                        response.Warnings.Add("Switching from Memory to Durable mode at the next restart discards every key this node holds in memory: Memory mode persists nothing (D14).");
                    }
                    else
                    {
                        response.Warnings.Add("Switching from Durable to Memory mode at the next restart starts the node empty: the data in PostgreSQL and the extent files is not loaded, and nothing written in Memory mode persists (D14).");
                    }
                }

                if (_MemoryStore != null)
                {
                    // M15-05: a policy or limit change is always logged (it is rare and operator-driven).
                    string afterPolicy = _Settings.Storage.Memory.EvictionPolicy;
                    long afterLimit = _MemoryStore.MaxMemoryBytes;
                    if (!String.Equals(beforePolicy, afterPolicy, StringComparison.Ordinal) || beforeLimit != afterLimit)
                    {
                        _Logging?.Info(_Header + "memory limit " + beforeLimit + " -> " + afterLimit + " bytes, eviction policy " + beforePolicy + " -> " + afterPolicy + " (applied live; used " + _MemoryStore.Accountant.UsedBytes + " bytes)");
                    }
                }

                return response;
            }
        }

        #endregion

        #region Private-Methods

        private void Validate(UpdateSettingsRequest u)
        {
            EvictionPolicyEnum policy;
            if (u.MemoryEvictionPolicy != null && !EvictionPolicyNames.TryParse(u.MemoryEvictionPolicy, out policy))
                Fail("MemoryEvictionPolicy", "unknown eviction policy '" + u.MemoryEvictionPolicy + "'; use noeviction, allkeys-lru, allkeys-lfu, allkeys-random, volatile-lru, volatile-lfu, volatile-random, or volatile-ttl");

            if (u.MemoryMaxMemoryBytes.HasValue && u.MemoryMaxMemoryBytes.Value != 0)
                Range("MemoryMaxMemoryBytes", u.MemoryMaxMemoryBytes.Value, 16 * _MiB, _TiB, "0 (75% of available memory) or ");
            if (u.MemoryEvictionSampleSize.HasValue) Range("MemoryEvictionSampleSize", u.MemoryEvictionSampleSize.Value, 1, 64);
            if (u.MemoryActiveExpiryIntervalMs.HasValue) Range("MemoryActiveExpiryIntervalMs", u.MemoryActiveExpiryIntervalMs.Value, 10, 10000);
            if (u.MemoryActiveExpirySampleSize.HasValue) Range("MemoryActiveExpirySampleSize", u.MemoryActiveExpirySampleSize.Value, 1, 1000);
            if (u.MemoryMaxObjectBytes.HasValue) Range("MemoryMaxObjectBytes", u.MemoryMaxObjectBytes.Value, _KiB, _TiB);
            if (u.MemoryLockStripes.HasValue) Range("MemoryLockStripes", u.MemoryLockStripes.Value, 64, 65536);
            if (u.StructuredSnapshotDelaySeconds.HasValue) Range("StructuredSnapshotDelaySeconds", u.StructuredSnapshotDelaySeconds.Value, 0, 3600);
            if (u.MaxStructuredWriteBytes.HasValue) Range("MaxStructuredWriteBytes", u.MaxStructuredWriteBytes.Value, _KiB, _GiB);
            if (u.MaxRenderMembers.HasValue) Range("MaxRenderMembers", u.MaxRenderMembers.Value, 1, 10000000);
            if (u.MaxJsonDocumentBytes.HasValue) Range("MaxJsonDocumentBytes", u.MaxJsonDocumentBytes.Value, _KiB, _GiB);
            if (u.VectorExactScanThreshold.HasValue) Range("VectorExactScanThreshold", u.VectorExactScanThreshold.Value, 0, 1000000);
            if (u.RespMaxTransactionCommands.HasValue) Range("RespMaxTransactionCommands", u.RespMaxTransactionCommands.Value, 1, 1000000);
            if (u.RespMaxSubscriptionsPerConnection.HasValue) Range("RespMaxSubscriptionsPerConnection", u.RespMaxSubscriptionsPerConnection.Value, 1, 1000000);
            if (u.RespPubSubOutputBufferBytes.HasValue) Range("RespPubSubOutputBufferBytes", u.RespPubSubOutputBufferBytes.Value, _MiB, _GiB);
            if (u.RespStreamNodeMaxEntries.HasValue) Range("RespStreamNodeMaxEntries", u.RespStreamNodeMaxEntries.Value, 0, 1000000);
            if (u.RespStreamNodeMaxBytes.HasValue) Range("RespStreamNodeMaxBytes", u.RespStreamNodeMaxBytes.Value, 0, Int64.MaxValue);
            if (u.ScriptingBusyReplyThresholdMs.HasValue) Range("ScriptingBusyReplyThresholdMs", u.ScriptingBusyReplyThresholdMs.Value, 0, 2147483647);
            if (u.ScriptingMaxDurationMs.HasValue) Range("ScriptingMaxDurationMs", u.ScriptingMaxDurationMs.Value, 0, 86400000);
            if (u.ScriptingMaxMemoryBytes.HasValue) Range("ScriptingMaxMemoryBytes", u.ScriptingMaxMemoryBytes.Value, _MiB, 16 * _GiB);
            if (u.ScriptingMaxTotalMemoryBytes.HasValue) Range("ScriptingMaxTotalMemoryBytes", u.ScriptingMaxTotalMemoryBytes.Value, _MiB, _TiB);
            if (u.ScriptingMaxConcurrent.HasValue) Range("ScriptingMaxConcurrent", u.ScriptingMaxConcurrent.Value, 0, 4096);
            if (u.ScriptingMaxCommandsPerScript.HasValue) Range("ScriptingMaxCommandsPerScript", u.ScriptingMaxCommandsPerScript.Value, 1, 2147483647);
            if (u.ScriptingMaxScriptBytes.HasValue) Range("ScriptingMaxScriptBytes", u.ScriptingMaxScriptBytes.Value, _KiB, 64 * _MiB);
            if (u.ScriptingMaxReplyDepth.HasValue) Range("ScriptingMaxReplyDepth", u.ScriptingMaxReplyDepth.Value, 1, 512);
            if (u.ScriptingMaxCachedScripts.HasValue) Range("ScriptingMaxCachedScripts", u.ScriptingMaxCachedScripts.Value, 1, 100000);
            if (u.ScriptingMaxCacheBytes.HasValue) Range("ScriptingMaxCacheBytes", u.ScriptingMaxCacheBytes.Value, _MiB, 16 * _GiB);
            long scriptMemory = u.ScriptingMaxMemoryBytes ?? _Settings.Resp.Scripting.MaxMemoryBytes;
            long allMemory = u.ScriptingMaxTotalMemoryBytes ?? _Settings.Resp.Scripting.MaxTotalMemoryBytes;
            if (allMemory < scriptMemory) Fail(u.ScriptingMaxTotalMemoryBytes.HasValue ? "ScriptingMaxTotalMemoryBytes" : "ScriptingMaxMemoryBytes", "all scripts together (" + allMemory + " bytes) must get at least as much memory as one script (" + scriptMemory + " bytes)");
            long scriptBytes = u.ScriptingMaxScriptBytes ?? _Settings.Resp.Scripting.MaxScriptBytes;
            long cacheBytes = u.ScriptingMaxCacheBytes ?? _Settings.Resp.Scripting.MaxCacheBytes;
            if (cacheBytes < scriptBytes) Fail(u.ScriptingMaxCacheBytes.HasValue ? "ScriptingMaxCacheBytes" : "ScriptingMaxScriptBytes", "the script cache (" + cacheBytes + " bytes) must hold at least one script of the largest size (" + scriptBytes + " bytes)");
            if (u.RequestHistoryMemoryMaxEntries.HasValue) Range("RequestHistoryMemoryMaxEntries", u.RequestHistoryMemoryMaxEntries.Value, 0, 1000000);
            if (u.AnalyticsFlushIntervalSeconds.HasValue) Range("AnalyticsFlushIntervalSeconds", u.AnalyticsFlushIntervalSeconds.Value, 5, 60);
            if (u.AnalyticsSampleIntervalSeconds.HasValue) Range("AnalyticsSampleIntervalSeconds", u.AnalyticsSampleIntervalSeconds.Value, 10, 3600);
            if (u.AnalyticsMinuteRetentionHours.HasValue) Range("AnalyticsMinuteRetentionHours", u.AnalyticsMinuteRetentionHours.Value, 1, 168);
            if (u.AnalyticsQuarterHourRetentionDays.HasValue) Range("AnalyticsQuarterHourRetentionDays", u.AnalyticsQuarterHourRetentionDays.Value, 1, 90);
            if (u.AnalyticsHourRetentionDays.HasValue) Range("AnalyticsHourRetentionDays", u.AnalyticsHourRetentionDays.Value, 1, 400);
            if (u.AnalyticsSixHourRetentionDays.HasValue) Range("AnalyticsSixHourRetentionDays", u.AnalyticsSixHourRetentionDays.Value, 1, 3650);
            if (u.AnalyticsMemoryMaxBytes.HasValue) Range("AnalyticsMemoryMaxBytes", u.AnalyticsMemoryMaxBytes.Value, _MiB, 4 * _GiB);
            if (u.AnalyticsMaxSeries.HasValue) Range("AnalyticsMaxSeries", u.AnalyticsMaxSeries.Value, 100, 100000);
            if (u.AnalyticsMaxContainers.HasValue) Range("AnalyticsMaxContainers", u.AnalyticsMaxContainers.Value, 10, 100000);
            if (u.AnalyticsRecorderStripes.HasValue) Range("AnalyticsRecorderStripes", u.AnalyticsRecorderStripes.Value, 0, 64);
            if (u.AnalyticsSlowRequestThresholdMs.HasValue) Range("AnalyticsSlowRequestThresholdMs", u.AnalyticsSlowRequestThresholdMs.Value, 1, 600000);
            if (u.AnalyticsSlowRequestMaxPerMinute.HasValue) Range("AnalyticsSlowRequestMaxPerMinute", u.AnalyticsSlowRequestMaxPerMinute.Value, 0, 10000);
            if (u.AnalyticsSlowRequestRetentionDays.HasValue) Range("AnalyticsSlowRequestRetentionDays", u.AnalyticsSlowRequestRetentionDays.Value, 1, 90);
            if (u.AnalyticsKeySampleRate.HasValue) Range("AnalyticsKeySampleRate", u.AnalyticsKeySampleRate.Value, 1, 1000000);
            if (u.AnalyticsTopKeysPerContainer.HasValue) Range("AnalyticsTopKeysPerContainer", u.AnalyticsTopKeysPerContainer.Value, 8, 1024);
            if (u.AnalyticsExcludePaths != null)
            {
                for (int i = 0; i < u.AnalyticsExcludePaths.Count; i++)
                {
                    if (String.IsNullOrWhiteSpace(u.AnalyticsExcludePaths[i])) Fail("AnalyticsExcludePaths", "entry " + i + " is empty");
                }
            }

            if (u.MaxUserMetadataBytes.HasValue) Range("MaxUserMetadataBytes", u.MaxUserMetadataBytes.Value, 0, 8192);
            PepperX.Core.S3.S3ChecksumAlgorithmEnum algorithm;
            if (u.S3DefaultChecksumAlgorithm != null && !UpdateSettingsRequest.TryParseDefaultChecksumAlgorithm(u.S3DefaultChecksumAlgorithm, out algorithm))
                Fail("S3DefaultChecksumAlgorithm", "'" + u.S3DefaultChecksumAlgorithm + "' is not valid; use Crc64Nvme or None");
            string? domainError;
            if (u.S3BaseDomains != null && !PepperX.Core.S3.S3VirtualHost.Validate("S3BaseDomains", u.S3BaseDomains, out domainError))
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, domainError ?? "S3BaseDomains: an entry is not a domain name.");

            KeyspaceEventClassEnum flags;
            if (u.RespNotifyKeyspaceEvents != null && !KeyspaceEventFlags.TryParse(u.RespNotifyKeyspaceEvents, out flags))
                Fail("RespNotifyKeyspaceEvents", KeyspaceEventFlags.InvalidCharacterMessage);
        }

        private static void Range(string field, long value, long min, long max, string prefix = "")
        {
            if (value < min || value > max)
                Fail(field, value + " is out of range; use " + prefix + min + " to " + max);
        }

        private static void Fail(string field, string message)
        {
            throw new PepperXException(ApiErrorEnum.BadRequest, 400, field + ": " + message + ".");
        }

        private void Classify(UpdateSettingsRequest u, List<string> live, List<string> restart)
        {
            bool memory = _RunningMode == ServerModeEnum.Memory;
            bool durable = !memory;

            Add(u.LogMinimumSeverity != null, "Logging.MinimumSeverity", false, live, restart);
            Add(u.VerifyChecksumOnRead.HasValue, "Storage.VerifyChecksumOnRead", false, live, restart);
            Add(u.DeleteCoordinationMode.HasValue, "Cluster.DeleteCoordinationMode", false, live, restart);
            Add(u.RequestHistoryEnabled.HasValue, "RequestHistory.Enabled", true, live, restart);
            Add(u.RequestHistoryRetentionDays.HasValue, "RequestHistory.RetentionDays", false, live, restart);
            Add(u.RequestHistoryMaxRequestBodyBytes.HasValue, "RequestHistory.MaxRequestBodyBytes", false, live, restart);
            Add(u.RequestHistoryMaxResponseBodyBytes.HasValue, "RequestHistory.MaxResponseBodyBytes", false, live, restart);
            Add(u.RequestHistoryMemoryMaxEntries.HasValue, "RequestHistory.MemoryMaxEntries", memory, live, restart);
            Add(u.Mode.HasValue && u.Mode.Value != _RunningMode, "Mode", false, live, restart);

            Add(u.MemoryMaxMemoryBytes.HasValue, "Storage.Memory.MaxMemoryBytes", memory, live, restart);
            Add(u.MemoryEvictionPolicy != null, "Storage.Memory.EvictionPolicy", memory, live, restart);
            Add(u.MemoryEvictionSampleSize.HasValue, "Storage.Memory.EvictionSampleSize", memory, live, restart);
            Add(u.MemoryActiveExpiryIntervalMs.HasValue, "Storage.Memory.ActiveExpiryIntervalMs", memory, live, restart);
            Add(u.MemoryActiveExpirySampleSize.HasValue, "Storage.Memory.ActiveExpirySampleSize", memory, live, restart);
            Add(u.MemoryMaxObjectBytes.HasValue, "Storage.Memory.MaxObjectBytes", memory, live, restart);
            Add(u.MemoryLockStripes.HasValue, "Storage.Memory.LockStripes", false, live, restart);

            Add(u.StructuredSnapshotDelaySeconds.HasValue, "Storage.StructuredSnapshotDelaySeconds", durable && Snapshots != null, live, restart);
            Add(u.MaxStructuredWriteBytes.HasValue, "Storage.MaxStructuredWriteBytes", true, live, restart);
            Add(u.MaxRenderMembers.HasValue, "Storage.MaxRenderMembers", true, live, restart);
            Add(u.MaxJsonDocumentBytes.HasValue, "Storage.MaxJsonDocumentBytes", Engine != null, live, restart);
            Add(u.VectorExactScanThreshold.HasValue, "Storage.VectorExactScanThreshold", Engine is PostgresqlDataTypeEngine, live, restart);

            Add(u.RespNotifyKeyspaceEvents != null, "Resp.NotifyKeyspaceEvents", true, live, restart);
            Add(u.RespMaxTransactionCommands.HasValue, "Resp.MaxTransactionCommands", true, live, restart);
            Add(u.RespMaxSubscriptionsPerConnection.HasValue, "Resp.MaxSubscriptionsPerConnection", false, live, restart);
            Add(u.RespPubSubOutputBufferBytes.HasValue, "Resp.PubSubOutputBufferBytes", false, live, restart);
            Add(u.RespStreamNodeMaxEntries.HasValue, "Resp.StreamNodeMaxEntries", true, live, restart);
            Add(u.RespStreamNodeMaxBytes.HasValue, "Resp.StreamNodeMaxBytes", true, live, restart);

            Add(u.ScriptingEnabled.HasValue, "Resp.Scripting.Enabled", false, live, restart);
            Add(u.ScriptingBusyReplyThresholdMs.HasValue, "Resp.Scripting.BusyReplyThresholdMs", true, live, restart);
            Add(u.ScriptingMaxDurationMs.HasValue, "Resp.Scripting.MaxDurationMs", true, live, restart);
            Add(u.ScriptingMaxMemoryBytes.HasValue, "Resp.Scripting.MaxMemoryBytes", true, live, restart);
            Add(u.ScriptingMaxTotalMemoryBytes.HasValue, "Resp.Scripting.MaxTotalMemoryBytes", false, live, restart);
            Add(u.ScriptingMaxConcurrent.HasValue, "Resp.Scripting.MaxConcurrent", true, live, restart);
            Add(u.ScriptingMaxCommandsPerScript.HasValue, "Resp.Scripting.MaxCommandsPerScript", true, live, restart);
            Add(u.ScriptingMaxScriptBytes.HasValue, "Resp.Scripting.MaxScriptBytes", true, live, restart);
            Add(u.ScriptingMaxReplyDepth.HasValue, "Resp.Scripting.MaxReplyDepth", true, live, restart);
            Add(u.ScriptingMaxCachedScripts.HasValue, "Resp.Scripting.MaxCachedScripts", true, live, restart);
            Add(u.ScriptingMaxCacheBytes.HasValue, "Resp.Scripting.MaxCacheBytes", true, live, restart);
            Add(u.ScriptingAllowOnCommandInterface.HasValue, "Resp.Scripting.AllowOnCommandInterface", true, live, restart);
            Add(u.ScriptingAllowOnMcp.HasValue, "Resp.Scripting.AllowOnMcp", true, live, restart);
            Add(u.ScriptingSharedPathEnabled.HasValue, "Resp.Scripting.SharedPathEnabled", true, live, restart);

            Add(u.AnalyticsEnabled.HasValue, "Analytics.Enabled", true, live, restart);
            Add(u.AnalyticsFlushIntervalSeconds.HasValue, "Analytics.FlushIntervalSeconds", true, live, restart);
            Add(u.AnalyticsSampleIntervalSeconds.HasValue, "Analytics.SampleIntervalSeconds", true, live, restart);
            Add(u.AnalyticsMinuteRetentionHours.HasValue, "Analytics.MinuteRetentionHours", true, live, restart);
            Add(u.AnalyticsQuarterHourRetentionDays.HasValue, "Analytics.QuarterHourRetentionDays", true, live, restart);
            Add(u.AnalyticsHourRetentionDays.HasValue, "Analytics.HourRetentionDays", true, live, restart);
            Add(u.AnalyticsSixHourRetentionDays.HasValue, "Analytics.SixHourRetentionDays", true, live, restart);
            Add(u.AnalyticsMemoryMaxBytes.HasValue, "Analytics.MemoryMaxBytes", true, live, restart);
            Add(u.AnalyticsMaxSeries.HasValue, "Analytics.MaxSeries", true, live, restart);
            Add(u.AnalyticsMaxContainers.HasValue, "Analytics.MaxContainers", true, live, restart);
            Add(u.AnalyticsRecorderStripes.HasValue, "Analytics.RecorderStripes", false, live, restart);
            Add(u.AnalyticsExcludePaths != null, "Analytics.ExcludePaths", true, live, restart);
            Add(u.AnalyticsSlowRequestThresholdMs.HasValue, "Analytics.SlowRequestThresholdMs", true, live, restart);
            Add(u.AnalyticsSlowRequestMaxPerMinute.HasValue, "Analytics.SlowRequestMaxPerMinute", true, live, restart);
            Add(u.AnalyticsSlowRequestRetentionDays.HasValue, "Analytics.SlowRequestRetentionDays", true, live, restart);
            Add(u.AnalyticsCaptureKeys.HasValue, "Analytics.CaptureKeys", true, live, restart);
            Add(u.AnalyticsKeySampleRate.HasValue, "Analytics.KeySampleRate", true, live, restart);
            Add(u.AnalyticsTopKeysPerContainer.HasValue, "Analytics.TopKeysPerContainer", true, live, restart);
            Add(u.AnalyticsCaptureClients.HasValue, "Analytics.CaptureClients", true, live, restart);

            // S23.4: the S3 handler and the write path read these from the shared settings on every request; base
            // domains are read once, when the S3 listener is wired.
            Add(u.S3BaseDomains != null, "S3.BaseDomains", false, live, restart);
            Add(u.S3DefaultChecksumAlgorithm != null, "S3.DefaultChecksumAlgorithm", true, live, restart);
            Add(u.S3VerifyChunkSignatures.HasValue, "S3.VerifyChunkSignatures", true, live, restart);
            Add(u.S3AttestEncryptionAtRest.HasValue, "S3.AttestEncryptionAtRest", true, live, restart);
            Add(u.MaxUserMetadataBytes.HasValue, "Storage.MaxUserMetadataBytes", true, live, restart);
        }

        private static void Add(bool present, string name, bool isLive, List<string> live, List<string> restart)
        {
            if (!present) return;
            if (isLive) live.Add(name);
            else restart.Add(name);
        }

        private void ApplyLive(UpdateSettingsRequest u)
        {
            if (_MemoryStore != null)
            {
                // Memory limit, policy, sampling, object cap, and active expiry apply live (M4-04); lowering the
                // limit evicts in the background or, under noeviction, refuses growth.
                if (u.TouchesMemorySettings()) _MemoryStore.ApplySettings(_Settings.Storage.Memory);
                if (u.RequestHistoryMemoryMaxEntries.HasValue) _MemoryStore.RequestHistoryCapacity = _Settings.RequestHistory.MemoryMaxEntries;
                if (u.ScriptingBusyReplyThresholdMs.HasValue) _MemoryStore.BusyReplyThresholdMs = _Settings.Resp.Scripting.BusyReplyThresholdMs;
            }

            if (u.StructuredSnapshotDelaySeconds.HasValue && Snapshots != null) Snapshots.SetDelay(_Settings.Storage.StructuredSnapshotDelaySeconds);

            if (u.MaxJsonDocumentBytes.HasValue)
            {
                if (Engine is MemoryDataTypeEngine memoryEngine) memoryEngine.MaxJsonDocumentBytes = _Settings.Storage.MaxJsonDocumentBytes;
                else if (Engine is PostgresqlDataTypeEngine durableEngine) durableEngine.MaxJsonDocumentBytes = _Settings.Storage.MaxJsonDocumentBytes;
            }

            if (u.VectorExactScanThreshold.HasValue && Engine is PostgresqlDataTypeEngine vectors)
            {
                vectors.VectorExactScanThreshold = _Settings.Storage.VectorExactScanThreshold;
            }

            if (u.TouchesAnalyticsSettings()) AnalyticsApplied?.Invoke(_Settings.Analytics);
        }

        #endregion
    }
}
