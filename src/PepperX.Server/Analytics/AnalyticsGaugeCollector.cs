namespace PepperX.Server.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Api.Mcp;
    using PepperX.Server.Api.Resp;
    using PepperX.Server.Api.Websockets;

    /// <summary>
    /// Reads the gauges of M25.5 from counters and statistics that already exist (nothing new runs on a request
    /// path), and the live view's values. Counter gauges are reported as deltas since the previous sample.
    /// </summary>
    public sealed class AnalyticsGaugeCollector
    {
        #region Public-Members

        /// <summary>
        /// RESP handler, or null.
        /// </summary>
        public RespProtocolHandler? Resp { get; set; } = null;

        /// <summary>
        /// WebSocket handler, or null.
        /// </summary>
        public WebsocketProtocolHandler? Websocket { get; set; } = null;

        /// <summary>
        /// MCP handler, or null.
        /// </summary>
        public McpProtocolHandler? Mcp { get; set; } = null;

        /// <summary>
        /// The NFS listener, or null.
        /// </summary>
        public PepperX.Core.Nfs.NfsFrontend? Nfs { get; set; } = null;

        /// <summary>
        /// The SMB listener, or null when SMB is off.
        /// </summary>
        public PepperX.Core.Smb.SmbFrontend? Smb { get; set; } = null;

        /// <summary>
        /// Janitor (expired multipart uploads), or null.
        /// </summary>
        public JanitorService? Janitor { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly StatisticsService _Statistics;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ContainerCacheManager? _Cache;
        private readonly MultipartUploadService _Multipart;
        private readonly AnalyticsRecorder _Recorder;
        private readonly AnalyticsSettings _Settings;
        private readonly MemoryStore? _MemoryStore;
        private readonly object _Lock = new object();
        private readonly Dictionary<string, long> _Previous = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _PreviousCommands = new Dictionary<string, long>(StringComparer.Ordinal);
        private DateTime _PreviousCommandsUtc = DateTime.MinValue;
        private readonly HashSet<string> _VersionedContainers = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="statistics">Statistics service.</param>
        /// <param name="db">Metadata driver.</param>
        /// <param name="cache">Container cache manager, or null.</param>
        /// <param name="multipart">Multipart upload service.</param>
        /// <param name="recorder">Analytics recorder.</param>
        /// <param name="settings">Analytics settings.</param>
        /// <param name="memoryStore">Memory store in Memory mode, else null.</param>
        public AnalyticsGaugeCollector(StatisticsService statistics, IMetadataDatabaseDriver db, ContainerCacheManager? cache, MultipartUploadService multipart, AnalyticsRecorder recorder, AnalyticsSettings settings, MemoryStore? memoryStore)
        {
            _Statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Cache = cache;
            _Multipart = multipart ?? throw new ArgumentNullException(nameof(multipart));
            _Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _MemoryStore = memoryStore;
            // Counters start from now, so the first sample reports what happened since start rather than since the
            // process began counting.
            Delta("init", 0);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read every gauge.
        /// </summary>
        /// <param name="cluster">Also read the cluster-scope gauges (this node is the cluster sampler).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Readings.</returns>
        public async Task<List<AnalyticsGaugeReading>> CollectAsync(bool cluster, CancellationToken token)
        {
            List<AnalyticsGaugeReading> r = new List<AnalyticsGaugeReading>();

            // Connections (node scope).
            foreach (KeyValuePair<AnalyticsProtocolEnum, long> pair in LiveConnections())
            {
                string protocol = pair.Key.ToString();
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.Connections, protocol, false, pair.Value));
                if (pair.Key == AnalyticsProtocolEnum.Resp || pair.Key == AnalyticsProtocolEnum.Websocket)
                {
                    AnalyticsConnectionSnapshot snapshot = _Recorder.DrainConnections(pair.Key);
                    r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ConnectionsPeak, protocol, false, Math.Max(snapshot.Peak, pair.Value)));
                    r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ConnectionsOpened, protocol, false, snapshot.Opened));
                    r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ConnectionsClosed, protocol, false, snapshot.Closed));
                }
                else
                {
                    r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ConnectionsPeak, protocol, false, pair.Value));
                }
            }
            if (Websocket != null) r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.WebsocketSubscriptions, null, false, Websocket.SubscriptionCount));

            // Counters as deltas (node scope).
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MultipartInitiated, null, false, Delta("mpu.initiated", _Multipart.InitiatedCount)));
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MultipartCompleted, null, false, Delta("mpu.completed", _Multipart.CompletedCount)));
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MultipartAborted, null, false, Delta("mpu.aborted", _Multipart.AbortedCount)));
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MultipartExpired, null, false, Delta("mpu.expired", Janitor != null ? Janitor.ExpiredMultipartUploads : 0)));
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ExpirySwept, null, false, Delta("expiry.swept", PepperXTelemetry.ExpirySweptTotal)));
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ExpiredOnRead, null, false, Delta("expiry.read", PepperXTelemetry.ExpiredOnReadTotal)));

            StatisticsResponse stats = await _Statistics.GetAsync(token).ConfigureAwait(false);
            if (_MemoryStore != null && stats.Memory != null)
            {
                MemoryStatisticsResponse m = stats.Memory;
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MemoryLimitBytes, null, false, m.MaxMemoryBytes));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MemoryUsedBytes, null, false, m.UsedBytes));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MemoryRssBytes, null, false, m.UsedMemoryRssBytes));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.KeyspaceHits, null, false, Delta("ks.hits", m.KeyspaceHits)));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.KeyspaceMisses, null, false, Delta("ks.misses", m.KeyspaceMisses)));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.EvictedKeys, null, false, Delta("ks.evicted", m.EvictedKeys)));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ExpiredKeys, null, false, Delta("ks.expired", m.ExpiredKeys)));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ExpiredFields, null, false, Delta("ks.expiredFields", m.ExpiredFields)));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.OomRejections, null, false, Delta("ks.oom", m.OomRejections)));
            }
            else
            {
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.DiskTotalBytes, null, true, stats.StorageTotalBytes));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.DiskFreeBytes, null, true, stats.StorageFreeBytes));
                if (_Cache != null && _Cache.Applicable && stats.Containers != null)
                {
                    foreach (ContainerStatistics c in stats.Containers)
                    {
                        global::Caching.CacheStatistics? cs = _Cache.Statistics(c.Id);
                        if (cs == null) continue;
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.CacheHits, c.Id, false, Delta("cache.hits." + c.Id, cs.HitCount)));
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.CacheMisses, c.Id, false, Delta("cache.misses." + c.Id, cs.MissCount)));
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.CacheEvictions, c.Id, false, Delta("cache.evictions." + c.Id, cs.EvictionCount)));
                    }
                }
            }

            if (!cluster) return r;

            // Cluster scope: one node samples these for the cluster.
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerCount, null, true, stats.ContainerCount));
            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ObjectCount, null, true, stats.ObjectCount));
            if (_MemoryStore == null) r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.DatabaseBytes, null, true, stats.DatabaseSizeBytes));
            if (stats.KeysByType != null)
            {
                foreach (KeyValuePair<string, long> pair in stats.KeysByType) r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.KeysByType, pair.Key, true, pair.Value));
            }
            if (stats.Containers != null)
            {
                List<ContainerStatistics> containers = new List<ContainerStatistics>(stats.Containers);
                containers.Sort((a, b) => b.TotalBytes.CompareTo(a.TotalBytes));
                long otherObjects = 0;
                long otherBytes = 0;
                long otherNoncurrent = 0;
                long otherNoncurrentBytes = 0;
                long otherMarkers = 0;
                HashSet<string> versioned = new HashSet<string>(StringComparer.Ordinal);
                HashSet<string> previouslyVersioned;
                lock (_Lock) previouslyVersioned = new HashSet<string>(_VersionedContainers, StringComparer.Ordinal);
                for (int i = 0; i < containers.Count; i++)
                {
                    ContainerStatistics c = containers[i];
                    bool hasVersions = c.NoncurrentVersionCount > 0 || c.NoncurrentBytes > 0 || c.DeleteMarkerCount > 0;
                    if (i < _Settings.MaxContainers)
                    {
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerObjects, c.Id, true, c.ObjectCount));
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerBytes, c.Id, true, c.TotalBytes));

                        // Versioning gauges (S3_VERSIONING_PLAN.md V12) only for containers that hold noncurrent
                        // versions or delete markers, plus one zero reading after the last one goes, so a container
                        // that never versioned adds no rows.
                        if (hasVersions || previouslyVersioned.Contains(c.Id))
                        {
                            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerNoncurrentVersions, c.Id, true, c.NoncurrentVersionCount));
                            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerNoncurrentBytes, c.Id, true, c.NoncurrentBytes));
                            r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerDeleteMarkers, c.Id, true, c.DeleteMarkerCount));
                        }
                        if (hasVersions) versioned.Add(c.Id);
                    }
                    else
                    {
                        otherObjects += c.ObjectCount;
                        otherBytes += c.TotalBytes;
                        otherNoncurrent += c.NoncurrentVersionCount;
                        otherNoncurrentBytes += c.NoncurrentBytes;
                        otherMarkers += c.DeleteMarkerCount;
                    }
                }
                if (containers.Count > _Settings.MaxContainers)
                {
                    r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerObjects, AnalyticsRecorder.OtherName, true, otherObjects));
                    r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerBytes, AnalyticsRecorder.OtherName, true, otherBytes));
                    bool otherHasVersions = otherNoncurrent > 0 || otherNoncurrentBytes > 0 || otherMarkers > 0;
                    if (otherHasVersions || previouslyVersioned.Contains(AnalyticsRecorder.OtherName))
                    {
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerNoncurrentVersions, AnalyticsRecorder.OtherName, true, otherNoncurrent));
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerNoncurrentBytes, AnalyticsRecorder.OtherName, true, otherNoncurrentBytes));
                        r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.ContainerDeleteMarkers, AnalyticsRecorder.OtherName, true, otherMarkers));
                    }
                    if (otherHasVersions) versioned.Add(AnalyticsRecorder.OtherName);
                }
                lock (_Lock)
                {
                    _VersionedContainers.Clear();
                    _VersionedContainers.UnionWith(versioned);
                }
            }

            // Open multipart uploads and their staged bytes per container.
            IReadOnlyList<MultipartUpload> uploads = await _Db.MultipartUploads.ListActiveUploadsAsync(1000, token).ConfigureAwait(false);
            Dictionary<string, long[]> byContainer = new Dictionary<string, long[]>(StringComparer.Ordinal);
            foreach (MultipartUpload upload in uploads)
            {
                long[]? entry;
                if (!byContainer.TryGetValue(upload.ContainerId, out entry))
                {
                    entry = new long[2];
                    byContainer[upload.ContainerId] = entry;
                }
                entry[0]++;
                IReadOnlyList<MultipartPart> parts = await _Db.MultipartUploads.ListAllPartsAsync(upload.Id, token).ConfigureAwait(false);
                foreach (MultipartPart part in parts) entry[1] += part.SizeBytes;
            }
            long totalUploads = 0;
            foreach (KeyValuePair<string, long[]> pair in byContainer)
            {
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MultipartUploadsActive, pair.Key, true, pair.Value[0]));
                r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MultipartStagedBytes, pair.Key, true, pair.Value[1]));
                totalUploads += pair.Value[0];
            }
            if (byContainer.Count == 0) r.Add(new AnalyticsGaugeReading(AnalyticsGaugeEnum.MultipartUploadsActive, null, true, 0));
            return r;
        }

        /// <summary>
        /// This node's open connections per protocol.
        /// </summary>
        /// <returns>Protocol to connections.</returns>
        public Dictionary<AnalyticsProtocolEnum, long> LiveConnections()
        {
            Dictionary<AnalyticsProtocolEnum, long> result = new Dictionary<AnalyticsProtocolEnum, long>();
            if (Resp != null) result[AnalyticsProtocolEnum.Resp] = Resp.ConnectionCount;
            if (Websocket != null) result[AnalyticsProtocolEnum.Websocket] = _Recorder.GetConnectionCount(AnalyticsProtocolEnum.Websocket);
            if (Mcp != null)
            {
                result[AnalyticsProtocolEnum.McpHttp] = Mcp.HttpSessionCount;
                result[AnalyticsProtocolEnum.McpTcp] = Mcp.TcpClientCount;
            }
            if (Nfs != null) result[AnalyticsProtocolEnum.Nfs] = Nfs.ActiveConnectionCount;
            if (Smb != null) result[AnalyticsProtocolEnum.Smb] = Smb.ActiveConnectionCount;
            return result;
        }

        /// <summary>
        /// RESP clients by library with commands per second since the previous call.
        /// </summary>
        /// <returns>Groups, most connections first.</returns>
        public List<AnalyticsClientGroup> RespClients()
        {
            List<AnalyticsClientGroup> groups = new List<AnalyticsClientGroup>();
            if (Resp == null) return groups;
            Dictionary<string, long[]> current = Resp.ClientGroups();
            DateTime now = DateTime.UtcNow;
            lock (_Lock)
            {
                double seconds = _PreviousCommandsUtc == DateTime.MinValue ? 0 : (now - _PreviousCommandsUtc).TotalSeconds;
                foreach (KeyValuePair<string, long[]> pair in current)
                {
                    long previous;
                    double rate = 0;
                    if (seconds > 0 && _PreviousCommands.TryGetValue(pair.Key, out previous) && pair.Value[1] >= previous) rate = Math.Round((pair.Value[1] - previous) / seconds, 2);
                    groups.Add(new AnalyticsClientGroup { Client = pair.Key, Connections = pair.Value[0], CommandsPerSecond = rate });
                }
                _PreviousCommands.Clear();
                foreach (KeyValuePair<string, long[]> pair in current) _PreviousCommands[pair.Key] = pair.Value[1];
                _PreviousCommandsUtc = now;
            }
            groups.Sort((a, b) => b.Connections.CompareTo(a.Connections));
            return groups;
        }

        /// <summary>
        /// Open multipart uploads, oldest first.
        /// </summary>
        /// <param name="maxUploads">Most listed.</param>
        /// <param name="containerIds">Only uploads in these containers; null for every container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Uploads and the total count.</returns>
        public async Task<AnalyticsUploadList> LiveUploadsAsync(int maxUploads, IReadOnlyCollection<string>? containerIds, CancellationToken token)
        {
            IReadOnlyList<MultipartUpload> all = await _Db.MultipartUploads.ListActiveUploadsAsync(0, containerIds, token).ConfigureAwait(false);
            AnalyticsUploadList list = new AnalyticsUploadList { TotalCount = all.Count };
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < all.Count && i < maxUploads; i++)
            {
                MultipartUpload upload = all[i];
                string? name;
                if (!names.TryGetValue(upload.ContainerId, out name))
                {
                    Container? container = await _Db.Containers.ReadByIdAsync(upload.ContainerId, token).ConfigureAwait(false);
                    name = container?.Name ?? upload.ContainerId;
                    names[upload.ContainerId] = name;
                }
                IReadOnlyList<MultipartPart> parts = await _Db.MultipartUploads.ListAllPartsAsync(upload.Id, token).ConfigureAwait(false);
                long staged = 0;
                foreach (MultipartPart part in parts) staged += part.SizeBytes;
                AnalyticsUploadInfo info = new AnalyticsUploadInfo
                {
                    UploadId = upload.Id,
                    ContainerName = name,
                    InitiatedUtc = upload.InitiatedUtc,
                    ExpiresUtc = upload.ExpiresUtc,
                    PartCount = parts.Count,
                    StagedBytes = staged
                };
                // Upload keys are key strings under the M24 codec; Key/KeyBase64 follow the M24 rule.
                info.SetKey(PepperX.Core.DataTypes.RedisKeyCodec.Encode(upload.Key));
                list.Uploads.Add(info);
            }
            return list;
        }

        /// <summary>
        /// Capacity now; mode-specific fields are null in the other mode.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Capacity.</returns>
        public async Task<AnalyticsCapacityNow> LiveCapacityAsync(CancellationToken token)
        {
            StatisticsResponse stats = await _Statistics.GetAsync(token).ConfigureAwait(false);
            AnalyticsCapacityNow now = new AnalyticsCapacityNow
            {
                LogicalBytes = stats.TotalBytes,
                ContainerCount = stats.ContainerCount,
                ObjectCount = stats.ObjectCount
            };
            if (_MemoryStore != null)
            {
                now.MemoryLimitBytes = _MemoryStore.MaxMemoryBytes;
                now.MemoryUsedBytes = stats.Memory != null ? stats.Memory.UsedBytes : _MemoryStore.Accountant.UsedBytes;
            }
            else
            {
                now.DiskTotalBytes = stats.StorageTotalBytes;
                now.DiskFreeBytes = stats.StorageFreeBytes;
                now.DatabaseBytes = stats.DatabaseSizeBytes;
            }
            return now;
        }

        #endregion

        #region Private-Methods

        private long Delta(string name, long value)
        {
            lock (_Lock)
            {
                long previous;
                bool known = _Previous.TryGetValue(name, out previous);
                _Previous[name] = value;
                if (!known) return 0;
                return value >= previous ? value - previous : value;
            }
        }

        #endregion
    }
}
