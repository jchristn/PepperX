namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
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
        private readonly bool _RunningWithSeeds;
        private readonly HashSet<string> _RunningProtocols;
        private readonly object _Sync = new object();
        private readonly Dictionary<string, string> _AtStart = new Dictionary<string, string>(StringComparer.Ordinal);
        private ClusterSettingsRecord _Cluster = new ClusterSettingsRecord();
        private string? _ClusterError = null;

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };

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
            _RunningWithSeeds = settings.Storage.Distributed.Seeds.Count > 0;
            _RunningProtocols = ServerSettingsResponse.FromSettings(settings, nodeId).Protocols.Where(p => p.Enabled).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The current settings view.
        /// </summary>
        /// <returns>Settings response.</returns>
        public ServerSettingsResponse Read()
        {
            ServerSettingsResponse response = ServerSettingsResponse.FromSettings(_Settings, _NodeId);
            foreach (ProtocolEndpoint protocol in response.Protocols) protocol.Running = _RunningProtocols.Contains(protocol.Name);
            lock (_Sync) response.SetForCluster = _Cluster.Settings.Keys.Order(StringComparer.Ordinal).ToList();
            return response;
        }

        /// <summary>
        /// Whether a setting has one value for the whole cluster, so that a single controller cannot change it.
        /// </summary>
        /// <param name="name">Name in <see cref="UpdateSettingsRequest"/>.</param>
        /// <returns>True when it has.</returns>
        public bool IsSetForCluster(string name)
        {
            lock (_Sync) return _Cluster.Settings.ContainsKey(name);
        }

        /// <summary>
        /// Check an update for the whole cluster against the settings of this controller and those that the cluster has.
        /// </summary>
        /// <param name="update">The update.</param>
        /// <param name="cluster">Settings that the cluster has.</param>
        /// <returns>The values by name.</returns>
        /// <exception cref="PepperXException">A field is out of range, or cannot be set for the cluster (400).</exception>
        public Dictionary<string, JsonElement> CheckForCluster(UpdateSettingsRequest update, ClusterSettingsRecord cluster)
        {
            ArgumentNullException.ThrowIfNull(update);
            ArgumentNullException.ThrowIfNull(cluster);
            Dictionary<string, JsonElement> values = ValuesOf(update);
            // What GET answers can be sent back, so the mode that the controller has is no change.
            if (values.Remove(nameof(UpdateSettingsRequest.Mode)) && update.Mode != _Settings.GetMode()) Fail("Mode", "cannot be set for the whole cluster. Change it on one controller, without scope=cluster");
            Dictionary<string, JsonElement> all = new Dictionary<string, JsonElement>(cluster.Settings, StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonElement> value in values) all[value.Key] = value.Value;
            lock (_Sync) Validate(UpdateOf(all));
            return values;
        }

        /// <summary>
        /// Use the settings of the cluster. Those that differ from what this controller has take effect as after an update, and are saved, so that a
        /// setting keeps its value when it is released.
        /// </summary>
        /// <param name="cluster">Settings of the cluster.</param>
        /// <returns>What came of it. Invalid ones are no exception, because they came from another controller.</returns>
        public ControllerSettingsStatus ApplyCluster(ClusterSettingsRecord cluster)
        {
            ArgumentNullException.ThrowIfNull(cluster);
            lock (_Sync)
            {
                _Cluster = cluster;
                ControllerSettingsStatus status = new ControllerSettingsStatus { Revision = cluster.Revision };
                try
                {
                    UpdateSettingsRequest update = UpdateOf(cluster.Settings);
                    Validate(update);
                    List<string> live = new List<string>();
                    List<string> restart = new List<string>();
                    Classify(update, live, restart, true);
                    Dictionary<string, string> before = live.Concat(restart).ToDictionary(path => path, path => ValueAt(_Settings, path), StringComparer.Ordinal);
                    update.ApplyTo(_Settings);
                    List<string> changed = before.Where(value => ValueAt(_Settings, value.Key) != value.Value).Select(value => value.Key).ToList();
                    if (changed.Count > 0)
                    {
                        ApplyLive(update);
                        foreach (string path in restart.Where(changed.Contains)) _AtStart.TryAdd(path, before[path]);
                        _Logging?.Info(_Header + "settings of the cluster, revision " + cluster.Revision + ", changed " + String.Join(", ", changed));
                        if (Persist) SaveForCluster();
                    }
                    List<string> unknown = cluster.Settings.Keys.Where(name => typeof(UpdateSettingsRequest).GetProperty(name) == null).ToList();
                    if (unknown.Count > 0) status.Error = "This version does not know " + String.Join(", ", unknown) + ". Upgrade it.";
                }
                catch (Exception ex) when (ex is PepperXException || ex is ArgumentException || ex is JsonException)
                {
                    status.Error = ex.Message;
                }
                if (status.Error != null && status.Error != _ClusterError) _Logging?.Warn(_Header + "settings of the cluster, revision " + cluster.Revision + ", are not all used: " + status.Error);
                _ClusterError = status.Error;
                status.RestartRequired = _AtStart.Where(value => ValueAt(_Settings, value.Key) != value.Value).Select(value => value.Key).Order(StringComparer.Ordinal).ToList();
                return status;
            }
        }

        /// <summary>
        /// Refuse a settings file that gives a setting of the cluster another value than it has.
        /// </summary>
        /// <param name="file">The new settings file.</param>
        /// <exception cref="PepperXException">It does (409).</exception>
        public void CheckFile(PepperXSettings file)
        {
            ArgumentNullException.ThrowIfNull(file);
            lock (_Sync) RefuseConflicts(file, _Cluster.Settings.Keys);
        }

        /// <summary>
        /// Which settings of an update take effect at once on this controller, and which at the next start.
        /// </summary>
        /// <param name="update">The update.</param>
        /// <param name="response">Gets the two lists.</param>
        public void Describe(UpdateSettingsRequest update, ServerSettingsResponse response)
        {
            ArgumentNullException.ThrowIfNull(update);
            ArgumentNullException.ThrowIfNull(response);
            List<string> live = new List<string>();
            List<string> restart = new List<string>();
            Classify(update, live, restart, true);
            response.AppliedLive = live;
            response.RestartRequired = restart;
        }

        /// <summary>
        /// Validate, apply, make live, save, and report an update.
        /// </summary>
        /// <param name="update">The update.</param>
        /// <returns>The settings after the update, with <c>AppliedLive</c>, <c>RestartRequired</c>, and warnings.</returns>
        /// <exception cref="PepperXException">A field is out of range or unknown (400), or has another value for the whole cluster (409).</exception>
        public ServerSettingsResponse Apply(UpdateSettingsRequest update)
        {
            if (update == null) update = new UpdateSettingsRequest();
            lock (_Sync)
            {
                Validate(update);
                if (_Cluster.Settings.Count > 0)
                {
                    PepperXSettings changed = Copy(_Settings);
                    update.ApplyTo(changed);
                    RefuseConflicts(changed, ValuesOf(update).Keys);
                }
                ServerModeEnum before = _Settings.GetMode();
                string beforePolicy = _Settings.Storage.Memory.EvictionPolicy;
                long beforeLimit = _MemoryStore != null ? _MemoryStore.MaxMemoryBytes : _Settings.Storage.Memory.MaxMemoryBytes;

                List<string> live = new List<string>();
                List<string> restart = new List<string>();
                Classify(update, live, restart, false);

                foreach (string path in restart) _AtStart.TryAdd(path, ValueAt(_Settings, path));
                update.ApplyTo(_Settings);
                ApplyLive(update);

                if (Persist)
                {
                    string path = SettingsManager.ResolveSettingsPath();
                    SettingsManager.Save(_Settings, path);
                    _Logging?.Info(_Header + "settings updated and saved to " + path + " (" + live.Count + " applied live, " + restart.Count + " at the next start)");
                }

                ServerSettingsResponse response = Read();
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

        private static Dictionary<string, JsonElement> ValuesOf(UpdateSettingsRequest update)
        {
            return JsonSerializer.SerializeToElement(update, _Json).EnumerateObject().ToDictionary(member => member.Name, member => member.Value, StringComparer.Ordinal);
        }

        private static UpdateSettingsRequest UpdateOf(Dictionary<string, JsonElement> values)
        {
            return JsonSerializer.SerializeToElement(values).Deserialize<UpdateSettingsRequest>(_Json) ?? new UpdateSettingsRequest();
        }

        private static PepperXSettings Copy(PepperXSettings settings)
        {
            return JsonSerializer.SerializeToElement(settings, _Json).Deserialize<PepperXSettings>(_Json)!;
        }

        private static string ValueAt(PepperXSettings settings, string path)
        {
            object? value = settings;
            foreach (string name in path.Split('.')) value = value?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(value);
            return JsonSerializer.Serialize(value, _Json);
        }

        private void RefuseConflicts(PepperXSettings changed, IEnumerable<string> names)
        {
            List<string> conflicts = new List<string>();
            foreach (string name in names.Where(_Cluster.Settings.ContainsKey).Order(StringComparer.Ordinal))
            {
                UpdateSettingsRequest one = UpdateOf(new Dictionary<string, JsonElement> { [name] = _Cluster.Settings[name] });
                PepperXSettings wanted = Copy(changed);
                one.ApplyTo(wanted);
                List<string> paths = new List<string>();
                Classify(one, paths, paths, true);
                // A value that this controller has already is no change, even when the cluster has another that it could not use.
                if (paths.Exists(path => ValueAt(changed, path) != ValueAt(wanted, path) && ValueAt(changed, path) != ValueAt(_Settings, path))) conflicts.Add(name);
            }
            if (conflicts.Count == 0) return;
            bool isOne = conflicts.Count == 1;
            throw new PepperXException(ApiErrorEnum.Conflict, 409, String.Join(", ", conflicts) + (isOne ? " is" : " are") + " set for the whole cluster. Change " + (isOne ? "it" : "them")
                + " for every controller with PUT /v1.0/admin/settings?scope=cluster, or first release " + (isOne ? "it with DELETE /v1.0/admin/settings/cluster/" + conflicts[0] : "each with DELETE /v1.0/admin/settings/cluster/{name}") + ".");
        }

        private void SaveForCluster()
        {
            string path = SettingsManager.ResolveSettingsPath();
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    SettingsManager.Save(_Settings, path);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    // Controllers that share the file save it at the same moment, and one at a time can.
                    Thread.Sleep(50 * attempt);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // The database has them, so the next start gets them anyway.
                    _Logging?.Warn(_Header + "the settings of the cluster are used but not saved to " + path + ": " + ex.Message);
                    return;
                }
            }
        }

        private void Validate(UpdateSettingsRequest u)
        {
            Severity severity;
            if (!String.IsNullOrWhiteSpace(u.LogMinimumSeverity) && (!Enum.TryParse(u.LogMinimumSeverity, true, out severity) || !Enum.IsDefined(severity)))
                Fail("LogMinimumSeverity", "'" + u.LogMinimumSeverity + "' is not valid; use " + String.Join(", ", Enum.GetNames<Severity>()));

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
            if (u.SnapshotsMaxPerContainer.HasValue) Range("SnapshotsMaxPerContainer", u.SnapshotsMaxPerContainer.Value, 1, 10000);
            if (u.SnapshotsMaxCaptureStallMs.HasValue) Range("SnapshotsMaxCaptureStallMs", u.SnapshotsMaxCaptureStallMs.Value, 10, 10000);
            if (u.SnapshotsCaptureAttempts.HasValue) Range("SnapshotsCaptureAttempts", u.SnapshotsCaptureAttempts.Value, 1, 10);
            if (u.SnapshotsCloneCopyBatchSize.HasValue) Range("SnapshotsCloneCopyBatchSize", u.SnapshotsCloneCopyBatchSize.Value, 10, 10000);
            if (u.SnapshotsExclusiveBytesIntervalSeconds.HasValue) Range("SnapshotsExclusiveBytesIntervalSeconds", u.SnapshotsExclusiveBytesIntervalSeconds.Value, 60, 86400);
            if (u.SnapshotsStaleJobSeconds.HasValue) Range("SnapshotsStaleJobSeconds", u.SnapshotsStaleJobSeconds.Value, 60, 86400);
            if (u.FilesPieceBytes.HasValue) Range("FilesPieceBytes", u.FilesPieceBytes.Value, Settings.FilesSettings.MinPieceBytes, Settings.FilesSettings.MaxPieceBytes);
            if (u.FilesInlineMaxBytes.HasValue) Range("FilesInlineMaxBytes", u.FilesInlineMaxBytes.Value, 0, Settings.FilesSettings.MaxInlineBytes);
            if (u.FilesManifestCheckpointEvery.HasValue) Range("FilesManifestCheckpointEvery", u.FilesManifestCheckpointEvery.Value, 1, 4096);
            if (u.FilesDefaultFileMode.HasValue) FileMode("FilesDefaultFileMode", u.FilesDefaultFileMode.Value);
            if (u.FilesDefaultDirectoryMode.HasValue) FileMode("FilesDefaultDirectoryMode", u.FilesDefaultDirectoryMode.Value);
            if (u.FilesDefaultUid.HasValue) Range("FilesDefaultUid", u.FilesDefaultUid.Value, 0, Settings.FilesSettings.MaxPosixId);
            if (u.FilesDefaultGid.HasValue) Range("FilesDefaultGid", u.FilesDefaultGid.Value, 0, Settings.FilesSettings.MaxPosixId);
            if (u.FilesFeatureCheckIntervalSeconds.HasValue) Range("FilesFeatureCheckIntervalSeconds", u.FilesFeatureCheckIntervalSeconds.Value, 1, 3600);
            if (u.FilesEntryCacheEntries.HasValue) Range("FilesEntryCacheEntries", u.FilesEntryCacheEntries.Value, 0, 10000000);
            if (u.FilesWriteBackMaxBytes.HasValue) Range("FilesWriteBackMaxBytes", u.FilesWriteBackMaxBytes.Value, Settings.FilesSettings.MinWriteBackBytes, Settings.FilesSettings.MaxWriteBackBytes);
            if (u.FilesWriteBackMaxAgeMs.HasValue) Range("FilesWriteBackMaxAgeMs", u.FilesWriteBackMaxAgeMs.Value, Settings.FilesSettings.MinWriteBackAgeMs, Settings.FilesSettings.MaxWriteBackAgeMs);
            if (u.FilesCompactionMaxBytesPerSecond.HasValue) Range("FilesCompactionMaxBytesPerSecond", u.FilesCompactionMaxBytesPerSecond.Value, 0L, Settings.FilesSettings.MaxCompactionBytesPerSecond);
            if (u.FilesLockLeaseSeconds.HasValue) Range("FilesLockLeaseSeconds", u.FilesLockLeaseSeconds.Value, Settings.FilesSettings.MinLockLeaseSeconds, Settings.FilesSettings.MaxLockLeaseSeconds);
            if (u.FilesRecallTimeoutSeconds.HasValue) Range("FilesRecallTimeoutSeconds", u.FilesRecallTimeoutSeconds.Value, Settings.FilesSettings.MinRecallTimeoutSeconds, Settings.FilesSettings.MaxRecallTimeoutSeconds);
            if (u.FilesRenameBatchKeys.HasValue) Range("FilesRenameBatchKeys", u.FilesRenameBatchKeys.Value, Settings.FilesSettings.MinRenameBatchKeys, Settings.FilesSettings.MaxRenameBatchKeys);
            if (u.FilesRenameWorkers.HasValue) Range("FilesRenameWorkers", u.FilesRenameWorkers.Value, 0, Settings.FilesSettings.MaxRenameWorkers);
            if (u.FilesDeferredDeleteIntervalSeconds.HasValue) Range("FilesDeferredDeleteIntervalSeconds", u.FilesDeferredDeleteIntervalSeconds.Value, Settings.FilesSettings.MinDeferredDeleteIntervalSeconds, Settings.FilesSettings.MaxDeferredDeleteIntervalSeconds);
            if (u.FilesDeferredDeleteBatchSize.HasValue) Range("FilesDeferredDeleteBatchSize", u.FilesDeferredDeleteBatchSize.Value, Settings.FilesSettings.MinDeferredDeleteBatchSize, Settings.FilesSettings.MaxDeferredDeleteBatchSize);
            if (u.FilesMaxSymlinkDepth.HasValue) Range("FilesMaxSymlinkDepth", u.FilesMaxSymlinkDepth.Value, 1, Settings.FilesSettings.LargestMaxSymlinkDepth);
            if (u.FilesMaxLinkCount.HasValue) Range("FilesMaxLinkCount", u.FilesMaxLinkCount.Value, Settings.FilesSettings.SmallestMaxLinkCount, Settings.FilesSettings.LargestMaxLinkCount);
            if (u.FilesDeferredDeleteWorkers.HasValue) Range("FilesDeferredDeleteWorkers", u.FilesDeferredDeleteWorkers.Value, 0, Settings.FilesSettings.MaxDeferredDeleteWorkers);
            if (u.JobsLeaseSeconds.HasValue) Range("JobsLeaseSeconds", u.JobsLeaseSeconds.Value, Settings.JobsSettings.MinLeaseSeconds, Settings.JobsSettings.MaxLeaseSeconds);
            if (u.JobsPollMs.HasValue) Range("JobsPollMs", u.JobsPollMs.Value, Settings.JobsSettings.MinPollMs, Settings.JobsSettings.MaxPollMs);
            if (u.JobsMaxAttempts.HasValue) Range("JobsMaxAttempts", u.JobsMaxAttempts.Value, Settings.JobsSettings.MinMaxAttempts, Settings.JobsSettings.MaxMaxAttempts);
            if (u.JobsBackoffBaseSeconds.HasValue) Range("JobsBackoffBaseSeconds", u.JobsBackoffBaseSeconds.Value, Settings.JobsSettings.MinBackoffBaseSeconds, Settings.JobsSettings.MaxBackoffBaseSeconds);
            if (u.JobsBackoffMaxSeconds.HasValue) Range("JobsBackoffMaxSeconds", u.JobsBackoffMaxSeconds.Value, Settings.JobsSettings.MinBackoffMaxSeconds, Settings.JobsSettings.MaxBackoffMaxSeconds);
            if (u.JobsRetentionHours.HasValue) Range("JobsRetentionHours", u.JobsRetentionHours.Value, Settings.JobsSettings.MinRetentionHours, Settings.JobsSettings.MaxRetentionHours);
            if (u.JobsSchedulerIntervalMs.HasValue) Range("JobsSchedulerIntervalMs", u.JobsSchedulerIntervalMs.Value, Settings.JobsSettings.MinSchedulerIntervalMs, Settings.JobsSettings.MaxSchedulerIntervalMs);
            if (u.JobsSummaryIntervalSeconds.HasValue) Range("JobsSummaryIntervalSeconds", u.JobsSummaryIntervalSeconds.Value, Settings.JobsSettings.MinSummaryIntervalSeconds, Settings.JobsSettings.MaxSummaryIntervalSeconds);
            if (u.NfsGracePeriodSeconds.HasValue) Range("NfsGracePeriodSeconds", u.NfsGracePeriodSeconds.Value, Settings.NfsSettings.MinGracePeriodSeconds, Settings.NfsSettings.MaxGracePeriodSeconds);
            if (u.NfsHostname != null && !Settings.NfsSettings.IsListenHostname(u.NfsHostname)) Fail("NfsHostname", "use *, an IP address, or a host name");
            if (u.NfsPort.HasValue) Range("NfsPort", u.NfsPort.Value, Settings.NfsSettings.MinPort, Settings.NfsSettings.MaxPort);
            if (u.NfsMountPort.HasValue) Range("NfsMountPort", u.NfsMountPort.Value, Settings.NfsSettings.MinPort, Settings.NfsSettings.MaxPort);
            if (u.NfsLockManagerPort.HasValue) Range("NfsLockManagerPort", u.NfsLockManagerPort.Value, Settings.NfsSettings.MinPort, Settings.NfsSettings.MaxPort);
            if (u.NfsRpcBindPort.HasValue) Range("NfsRpcBindPort", u.NfsRpcBindPort.Value, 0, Settings.NfsSettings.MaxPort);
            if (u.NfsNsmPort.HasValue) Range("NfsNsmPort", u.NfsNsmPort.Value, 0, Settings.NfsSettings.MaxPort);
            foreach (string name in u.NfsServerHostnames ?? new List<string>())
            {
                if (!Settings.NfsSettings.IsServerHostname(name)) Fail("NfsServerHostnames", "'" + name + "' is not a host name or an IP address");
            }
            if (u.NfsProxyProtocolHeaderTimeoutMs.HasValue)
                Range("NfsProxyProtocolHeaderTimeoutMs", u.NfsProxyProtocolHeaderTimeoutMs.Value, Settings.ProxyProtocolSettings.MinHeaderTimeoutMs, Settings.ProxyProtocolSettings.MaxHeaderTimeoutMs);
            if (u.NfsMaxConnections.HasValue) Range("NfsMaxConnections", u.NfsMaxConnections.Value, Settings.NfsSettings.MinConnections, Settings.NfsSettings.MaxConnectionsLimit);
            if (u.NfsMaxIoBytes.HasValue) Range("NfsMaxIoBytes", u.NfsMaxIoBytes.Value, Settings.NfsSettings.MinIoBytes, Settings.NfsSettings.MaxIoBytesLimit);
            if (NfsChanged(u))
            {
                PepperXSettings nfs = new PepperXSettings();
                nfs.Nfs = _Settings.Nfs.Clone();
                u.ApplyTo(nfs);
                if (!nfs.Nfs.Validate(out string? nfsError)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, nfsError ?? "Nfs: invalid.");
            }
            if (u.SmbPort.HasValue) Range("SmbPort", u.SmbPort.Value, 1, 65535);
            if (u.SmbGuestUid.HasValue) Range("SmbGuestUid", u.SmbGuestUid.Value, 0, Settings.FilesSettings.MaxPosixId);
            if (u.SmbGuestGid.HasValue) Range("SmbGuestGid", u.SmbGuestGid.Value, 0, Settings.FilesSettings.MaxPosixId);
            if (u.SmbMinAccountPasswordLength.HasValue) Range("SmbMinAccountPasswordLength", u.SmbMinAccountPasswordLength.Value, Settings.SmbSettings.MinPasswordLengthFloor, Settings.SmbSettings.MaxPasswordLength);
            if (u.SmbMaxConnections.HasValue) Range("SmbMaxConnections", u.SmbMaxConnections.Value, 1, Settings.SmbSettings.MaxConnectionsCeiling);
            if (u.SmbMaxCredits.HasValue) Range("SmbMaxCredits", u.SmbMaxCredits.Value, 1, Settings.SmbSettings.MaxCreditsCeiling);
            if (u.SmbMinDialect != null || u.SmbMaxDialect != null || u.SmbServerName != null)
            {
                Settings.SmbSettings smb = _Settings.Smb.Clone();
                if (u.SmbMinDialect != null) smb.MinDialect = u.SmbMinDialect.Trim();
                if (u.SmbMaxDialect != null) smb.MaxDialect = u.SmbMaxDialect.Trim();
                if (u.SmbServerName != null) smb.ServerName = u.SmbServerName.Trim().Length == 0 ? null : u.SmbServerName.Trim();
                if (!smb.Validate(out string? smbError)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, smbError ?? "The SMB settings are not valid.");
            }
            if (NfsChanged(u) || u.SmbEnabled.HasValue || u.SmbPort.HasValue)
            {
                // A port in use would be saved, and the controller would not start again.
                PepperXSettings changed = Copy(_Settings);
                u.ApplyTo(changed);
                if (!changed.ValidateFilePorts(out string? portError)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, portError ?? "Two listeners share a port.");
            }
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

            if (u.DistributedWriteTimeoutMs.HasValue) Range("DistributedWriteTimeoutMs", u.DistributedWriteTimeoutMs.Value, 1000, 600000);
            if (u.DistributedHedgeAfterMs.HasValue) Range("DistributedHedgeAfterMs", u.DistributedHedgeAfterMs.Value, 0, 10000);
            if (u.DistributedStorageNodeHealthIntervalSeconds.HasValue) Range("DistributedStorageNodeHealthIntervalSeconds", u.DistributedStorageNodeHealthIntervalSeconds.Value, 1, 60);
            if (u.DistributedStorageNodeSuspectAfterSeconds.HasValue) Range("DistributedStorageNodeSuspectAfterSeconds", u.DistributedStorageNodeSuspectAfterSeconds.Value, 5, 600);
            if (u.DistributedStorageNodeDownAfterSeconds.HasValue) Range("DistributedStorageNodeDownAfterSeconds", u.DistributedStorageNodeDownAfterSeconds.Value, 10, 3600);
            if (u.DistributedRepairDelaySeconds.HasValue) Range("DistributedRepairDelaySeconds", u.DistributedRepairDelaySeconds.Value, 0, 86400);
            if (u.DistributedRepairConcurrency.HasValue) Range("DistributedRepairConcurrency", u.DistributedRepairConcurrency.Value, 1, 256);
            if (u.DistributedRepairBytesPerSecond.HasValue) Range("DistributedRepairBytesPerSecond", u.DistributedRepairBytesPerSecond.Value, 1048576, 10737418240);
            if (u.DistributedOrphanGraceSeconds.HasValue) Range("DistributedOrphanGraceSeconds", u.DistributedOrphanGraceSeconds.Value, 3600, 2592000);
            if (u.DistributedRebalanceTolerancePercent.HasValue) Range("DistributedRebalanceTolerancePercent", u.DistributedRebalanceTolerancePercent.Value, 1, 50);
            if (u.DistributedVolumeErrorLimit.HasValue) Range("DistributedVolumeErrorLimit", u.DistributedVolumeErrorLimit.Value, 1, 10000);
            if (u.DistributedScrubIntervalHours.HasValue) Range("DistributedScrubIntervalHours", u.DistributedScrubIntervalHours.Value, 1, 8760);
            if (u.DistributedScrubBytesPerSecond.HasValue) Range("DistributedScrubBytesPerSecond", u.DistributedScrubBytesPerSecond.Value, 1048576, 10737418240);
            ValidateDistributed(u);
            KeyspaceEventClassEnum flags;
            if (u.RespNotifyKeyspaceEvents != null && !KeyspaceEventFlags.TryParse(u.RespNotifyKeyspaceEvents, out flags))
                Fail("RespNotifyKeyspaceEvents", KeyspaceEventFlags.InvalidCharacterMessage);
        }

        private void ValidateDistributed(UpdateSettingsRequest u)
        {
            DistributedStorageSettings current = _Settings.Storage.Distributed;
            int suspect = u.DistributedStorageNodeSuspectAfterSeconds ?? current.StorageNodeSuspectAfterSeconds;
            int down = u.DistributedStorageNodeDownAfterSeconds ?? current.StorageNodeDownAfterSeconds;
            if (down <= suspect && (u.DistributedStorageNodeSuspectAfterSeconds.HasValue || u.DistributedStorageNodeDownAfterSeconds.HasValue))
                Fail(u.DistributedStorageNodeDownAfterSeconds.HasValue ? "DistributedStorageNodeDownAfterSeconds" : "DistributedStorageNodeSuspectAfterSeconds", "a storage node must be Down later (" + down + " seconds) than Suspect (" + suspect + " seconds)");
            if (u.DistributedSeeds == null) return;
            if (u.DistributedSeeds.Count == 0 && _RunningWithSeeds)
                Fail("DistributedSeeds", "cannot be emptied while this controller uses separate storage nodes, because it would not start again. Name at least one of them");
            foreach (string seed in u.DistributedSeeds)
            {
                try
                {
                    StorageSeed.Parse(seed);
                }
                catch (ArgumentException)
                {
                    Fail("DistributedSeeds", "'" + seed + "' is not valid; use host, host:port, http://host:port, or https://host:port");
                }
            }
            string? error;
            if (u.DistributedSeeds.Count > 0 && !new DistributedStorageSettings { Seeds = u.DistributedSeeds, ClusterKey = current.ClusterKey }.Validate(out error))
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "DistributedSeeds: " + error);
        }

        private static bool NfsChanged(UpdateSettingsRequest u)
        {
            return u.NfsEnabled.HasValue || u.NfsPort.HasValue || u.NfsMountPort.HasValue || u.NfsLockManagerPort.HasValue || u.NfsRpcBindPort.HasValue || u.NfsNsmPort.HasValue
                || u.NfsEnableV3.HasValue || u.NfsEnableV40.HasValue || u.NfsEnableV41.HasValue || u.NfsEnableV42.HasValue
                || u.NfsTlsPemCertificateFile != null || u.NfsTlsPemPrivateKeyFile != null || u.NfsTlsRequired.HasValue
                || u.NfsProxyProtocolEnabled.HasValue || u.NfsTrustedProxies != null;
        }

        private static void Range(string field, long value, long min, long max, string prefix = "")
        {
            if (value < min || value > max)
                Fail(field, value + " is out of range; use " + prefix + min + " to " + max);
        }

        private static void FileMode(string field, int value)
        {
            if (value < 0 || value > Settings.FilesSettings.ModeMask)
                Fail(field, value + " is out of range; use 0 to " + Settings.FilesSettings.ModeMask + ", as a decimal number: octal 0644 is 420");
        }

        private static void Fail(string field, string message)
        {
            throw new PepperXException(ApiErrorEnum.BadRequest, 400, field + ": " + message + ".");
        }

        // For the whole cluster, the settings of scrubbing go to separate storage nodes themselves, and no controller has to restart for them.
        private void Classify(UpdateSettingsRequest u, List<string> live, List<string> restart, bool forCluster)
        {
            bool memory = _RunningMode == ServerModeEnum.Memory;
            bool durable = !memory;

            Add(u.LogMinimumSeverity != null, "Logging.MinimumSeverity", _Logging != null, live, restart);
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

            // The snapshot service reads these from the shared settings on every operation.
            Add(u.SnapshotsEnabled.HasValue, "Snapshots.Enabled", true, live, restart);
            Add(u.SnapshotsMaxPerContainer.HasValue, "Snapshots.MaxPerContainer", true, live, restart);
            Add(u.SnapshotsMaxCaptureStallMs.HasValue, "Snapshots.MaxCaptureStallMs", true, live, restart);
            Add(u.SnapshotsCaptureAttempts.HasValue, "Snapshots.CaptureAttempts", true, live, restart);
            Add(u.SnapshotsCloneCopyBatchSize.HasValue, "Snapshots.CloneCopyBatchSize", true, live, restart);
            Add(u.SnapshotsExclusiveBytesIntervalSeconds.HasValue, "Snapshots.ExclusiveBytesIntervalSeconds", true, live, restart);
            Add(u.SnapshotsStaleJobSeconds.HasValue, "Snapshots.StaleJobSeconds", true, live, restart);

            // The content path and the container service read these from the shared settings on every operation.
            Add(u.FilesPieceBytes.HasValue, "Files.PieceBytes", true, live, restart);
            Add(u.FilesInlineMaxBytes.HasValue, "Files.InlineMaxBytes", true, live, restart);
            Add(u.FilesManifestCheckpointEvery.HasValue, "Files.ManifestCheckpointEvery", true, live, restart);
            Add(u.FilesDefaultFileMode.HasValue, "Files.DefaultFileMode", true, live, restart);
            Add(u.FilesDefaultDirectoryMode.HasValue, "Files.DefaultDirectoryMode", true, live, restart);
            Add(u.FilesDefaultUid.HasValue, "Files.DefaultUid", true, live, restart);
            Add(u.FilesDefaultGid.HasValue, "Files.DefaultGid", true, live, restart);
            Add(u.FilesFeatureCheckIntervalSeconds.HasValue, "Files.FeatureCheckIntervalSeconds", true, live, restart);
            Add(u.FilesEntryCacheEntries.HasValue, "Files.EntryCacheEntries", true, live, restart);
            Add(u.FilesWriteBackMaxBytes.HasValue, "Files.WriteBackMaxBytes", true, live, restart);
            Add(u.FilesWriteBackMaxAgeMs.HasValue, "Files.WriteBackMaxAgeMs", true, live, restart);
            Add(u.FilesCompactionMaxBytesPerSecond.HasValue, "Files.CompactionMaxBytesPerSecond", true, live, restart);

            // The file protocol state service reads these on every renewal and janitor pass.
            Add(u.FilesLockLeaseSeconds.HasValue, "Files.LockLeaseSeconds", true, live, restart);
            Add(u.FilesRecallTimeoutSeconds.HasValue, "Files.RecallTimeoutSeconds", true, live, restart);
            Add(u.NfsSnapshotDirectory.HasValue, "Nfs.SnapshotDirectory", true, live, restart);
            Add(u.NfsGracePeriodSeconds.HasValue, "Nfs.GracePeriodSeconds", true, live, restart);
            Add(u.FilesEnforceModeBits.HasValue, "Files.EnforceModeBits", true, live, restart);
            Add(u.NfsEnabled.HasValue, "Nfs.Enabled", false, live, restart);
            Add(u.NfsHostname != null, "Nfs.Hostname", false, live, restart);
            Add(u.NfsPort.HasValue, "Nfs.Port", false, live, restart);
            Add(u.NfsMountPort.HasValue, "Nfs.MountPort", false, live, restart);
            Add(u.NfsLockManagerPort.HasValue, "Nfs.LockManagerPort", false, live, restart);
            Add(u.NfsRpcBindPort.HasValue, "Nfs.RpcBindPort", false, live, restart);
            Add(u.NfsNsmPort.HasValue, "Nfs.NsmPort", false, live, restart);
            Add(u.NfsEnableNsmUdp.HasValue, "Nfs.EnableNsmUdp", false, live, restart);
            Add(u.NfsServerHostnames != null, "Nfs.ServerHostnames", true, live, restart);
            Add(u.NfsEnableV3.HasValue, "Nfs.EnableV3", false, live, restart);
            Add(u.NfsEnableV40.HasValue, "Nfs.EnableV40", false, live, restart);
            Add(u.NfsEnableV41.HasValue, "Nfs.EnableV41", false, live, restart);
            Add(u.NfsEnableV42.HasValue, "Nfs.EnableV42", false, live, restart);
            Add(u.NfsTlsPemCertificateFile != null, "Nfs.Tls.PemCertificateFile", false, live, restart);
            Add(u.NfsTlsPemPrivateKeyFile != null, "Nfs.Tls.PemPrivateKeyFile", false, live, restart);
            Add(u.NfsTlsRequired.HasValue, "Nfs.Tls.Required", false, live, restart);
            Add(u.NfsProxyProtocolEnabled.HasValue, "Nfs.ProxyProtocol.Enabled", false, live, restart);
            Add(u.NfsTrustedProxies != null, "Nfs.ProxyProtocol.TrustedProxies", false, live, restart);
            Add(u.NfsProxyProtocolHeaderTimeoutMs.HasValue, "Nfs.ProxyProtocol.HeaderTimeoutMs", false, live, restart);
            Add(u.NfsMaxConnections.HasValue, "Nfs.MaxConnections", false, live, restart);
            Add(u.NfsMaxIoBytes.HasValue, "Nfs.MaxIoBytes", false, live, restart);

            // F25: the rename job handler reads the batch size before each batch; its number of workers is fixed when the controller starts.
            Add(u.FilesRenameBatchKeys.HasValue, "Files.RenameBatchKeys", true, live, restart);
            Add(u.FilesRenameWorkers.HasValue, "Files.RenameWorkers", false, live, restart);

            // Deferred-delete jobs (F26) read the interval on every look; their number of workers is fixed when the controller starts.
            Add(u.FilesDeferredDeleteIntervalSeconds.HasValue, "Files.DeferredDeleteIntervalSeconds", true, live, restart);
            Add(u.FilesDeferredDeleteBatchSize.HasValue, "Files.DeferredDeleteBatchSize", true, live, restart);
            Add(u.FilesMaxSymlinkDepth.HasValue, "Files.MaxSymlinkDepth", true, live, restart);
            Add(u.FilesMaxLinkCount.HasValue, "Files.MaxLinkCount", true, live, restart);
            Add(u.FilesDeferredDeleteWorkers.HasValue, "Files.DeferredDeleteWorkers", false, live, restart);

            // The job framework (F27) reads its settings on every claim, wait, and pass.
            Add(u.JobsLeaseSeconds.HasValue, "Jobs.LeaseSeconds", true, live, restart);
            Add(u.JobsPollMs.HasValue, "Jobs.PollMs", true, live, restart);
            Add(u.JobsMaxAttempts.HasValue, "Jobs.MaxAttempts", true, live, restart);
            Add(u.JobsBackoffBaseSeconds.HasValue, "Jobs.BackoffBaseSeconds", true, live, restart);
            Add(u.JobsBackoffMaxSeconds.HasValue, "Jobs.BackoffMaxSeconds", true, live, restart);
            Add(u.JobsRetentionHours.HasValue, "Jobs.RetentionHours", true, live, restart);
            Add(u.JobsSchedulerIntervalMs.HasValue, "Jobs.SchedulerIntervalMs", true, live, restart);
            Add(u.JobsSummaryIntervalSeconds.HasValue, "Jobs.SummaryIntervalSeconds", true, live, restart);

            // The SMB listener reads these when it starts; guest access, credits, and password length apply to the next connection or change.
            Add(u.SmbEnabled.HasValue, "Smb.Enabled", false, live, restart);
            Add(u.SmbPort.HasValue, "Smb.Port", false, live, restart);
            Add(u.SmbMinDialect != null, "Smb.MinDialect", false, live, restart);
            Add(u.SmbMaxDialect != null, "Smb.MaxDialect", false, live, restart);
            Add(u.SmbServerName != null, "Smb.ServerName", false, live, restart);
            Add(u.SmbMaxConnections.HasValue, "Smb.MaxConnections", false, live, restart);
            Add(u.SmbMaxCredits.HasValue, "Smb.MaxCredits", true, live, restart);
            Add(u.SmbPreviousVersions.HasValue, "Smb.PreviousVersions", true, live, restart);
            Add(u.SmbAllowGuest.HasValue, "Smb.AllowGuest", true, live, restart);
            Add(u.SmbGuestUid.HasValue, "Smb.GuestUid", true, live, restart);
            Add(u.SmbGuestGid.HasValue, "Smb.GuestGid", true, live, restart);
            Add(u.SmbMinAccountPasswordLength.HasValue, "Smb.MinAccountPasswordLength", true, live, restart);

            // Between an empty list and one with entries lies a different shape of cluster, which only a start can build.
            Add(u.DistributedSeeds != null, "Storage.Distributed.Seeds", durable && u.DistributedSeeds?.Count > 0 && _RunningWithSeeds, live, restart);
            Add(u.DistributedWriteTimeoutMs.HasValue, "Storage.Distributed.WriteTimeoutMs", durable, live, restart);
            Add(u.DistributedHedgeAfterMs.HasValue, "Storage.Distributed.HedgeAfterMs", durable, live, restart);
            Add(u.DistributedStorageNodeHealthIntervalSeconds.HasValue, "Storage.Distributed.StorageNodeHealthIntervalSeconds", durable, live, restart);
            Add(u.DistributedStorageNodeSuspectAfterSeconds.HasValue, "Storage.Distributed.StorageNodeSuspectAfterSeconds", durable, live, restart);
            Add(u.DistributedStorageNodeDownAfterSeconds.HasValue, "Storage.Distributed.StorageNodeDownAfterSeconds", durable, live, restart);
            Add(u.DistributedRepairDelaySeconds.HasValue, "Storage.Distributed.RepairDelaySeconds", durable, live, restart);
            Add(u.DistributedRepairConcurrency.HasValue, "Storage.Distributed.RepairConcurrency", durable, live, restart);
            Add(u.DistributedRepairBytesPerSecond.HasValue, "Storage.Distributed.RepairBytesPerSecond", durable, live, restart);
            Add(u.DistributedOrphanGraceSeconds.HasValue, "Storage.Distributed.OrphanGraceSeconds", durable, live, restart);
            Add(u.DistributedRebalanceTolerancePercent.HasValue, "Storage.Distributed.RebalanceTolerancePercent", durable, live, restart);
            Add(u.DistributedVolumeErrorLimit.HasValue, "Storage.Distributed.VolumeErrorLimit", durable, live, restart);
            Add(u.DistributedScrubIntervalHours.HasValue, "Storage.Distributed.InProcessStorageNode.Scrub.IntervalHours", durable && (forCluster || _Settings.Storage.Distributed.Seeds.Count == 0), live, restart);
            Add(u.DistributedScrubBytesPerSecond.HasValue, "Storage.Distributed.InProcessStorageNode.Scrub.BytesPerSecond", durable && (forCluster || _Settings.Storage.Distributed.Seeds.Count == 0), live, restart);
            Add(u.DistributedRunBackgroundJobs.HasValue, "Storage.Distributed.RunBackgroundJobs", durable, live, restart);
        }

        private static void Add(bool present, string name, bool isLive, List<string> live, List<string> restart)
        {
            if (!present) return;
            if (isLive) live.Add(name);
            else restart.Add(name);
        }

        private void ApplyLive(UpdateSettingsRequest u)
        {
            if (_Logging != null && !String.IsNullOrWhiteSpace(u.LogMinimumSeverity)) _Logging.Settings.MinimumSeverity = Enum.Parse<Severity>(u.LogMinimumSeverity, true);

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
