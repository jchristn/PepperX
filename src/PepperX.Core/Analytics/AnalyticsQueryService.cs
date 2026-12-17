namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;

    /// <summary>
    /// Answers every analytics view (M25.6): picks the tier and aligns the window, reads every node's rows
    /// (or one node's), merges them in C# (percentiles of the merge equal percentiles of the union), fills empty
    /// buckets, marks the open bucket, groups with <c>top</c> and <c>(other)</c>, and reports nodes and partial
    /// windows. Rollup views flush this node's recorder first when the last flush is older than a second, so a
    /// request made just before a query is visible in it. Thread-safe.
    /// </summary>
    public sealed class AnalyticsQueryService
    {
        #region Public-Members

        /// <summary>
        /// <c>Memory</c> or <c>Durable</c>.
        /// </summary>
        public string Mode { get; }

        /// <summary>
        /// This node's id.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Flush service of this node, flushed before rollup queries; null to skip.
        /// </summary>
        public AnalyticsFlushService? Flush { get; set; } = null;

        /// <summary>
        /// Gauge sampler of this node, cleared on reset; null when absent.
        /// </summary>
        public AnalyticsSampler? Sampler { get; set; } = null;

        /// <summary>
        /// Container name to id, or null when unknown.
        /// </summary>
        public Func<string, CancellationToken, Task<string?>>? ResolveContainerId { get; set; } = null;

        /// <summary>
        /// Container id to name, or null when unknown.
        /// </summary>
        public Func<string, CancellationToken, Task<string?>>? ResolveContainerName { get; set; } = null;

        /// <summary>
        /// Every container (catalog); null for none.
        /// </summary>
        public Func<CancellationToken, Task<List<AnalyticsContainerRef>>>? ListContainers { get; set; } = null;

        /// <summary>
        /// The containers among some names, with their ids, in one read; names that match no container are left
        /// out. Null to resolve each name through <see cref="ResolveContainerId"/> instead.
        /// </summary>
        public Func<IReadOnlyCollection<string>, CancellationToken, Task<List<AnalyticsContainerRef>>>? ResolveContainers { get; set; } = null;

        /// <summary>
        /// Every node of the cluster (Durable); null in Memory mode, where this node is the only one.
        /// </summary>
        public Func<CancellationToken, Task<IReadOnlyList<NodeRecord>>>? ListNodes { get; set; } = null;

        /// <summary>
        /// This node's open connections per protocol, read now.
        /// </summary>
        public Func<Dictionary<AnalyticsProtocolEnum, long>>? LiveConnections { get; set; } = null;

        /// <summary>
        /// This node's WebSocket event subscriptions, read now.
        /// </summary>
        public Func<long>? LiveWebsocketSubscriptions { get; set; } = null;

        /// <summary>
        /// This node's RESP clients by library, read now.
        /// </summary>
        public Func<List<AnalyticsClientGroup>>? LiveRespClients { get; set; } = null;

        /// <summary>
        /// Open multipart uploads, oldest first, at most the given count, with the total count; only uploads in
        /// the given container ids when they are not null.
        /// </summary>
        public Func<int, IReadOnlyCollection<string>?, CancellationToken, Task<AnalyticsUploadList>>? LiveUploads { get; set; } = null;

        /// <summary>
        /// Capacity read now.
        /// </summary>
        public Func<CancellationToken, Task<AnalyticsCapacityNow>>? LiveCapacity { get; set; } = null;

        /// <summary>
        /// Request history bytes (Memory mode); null in Durable mode.
        /// </summary>
        public Func<long>? RequestHistoryBytes { get; set; } = null;

        #endregion

        #region Private-Members

        private const string OtherName = "(other)";
        private static readonly AnalyticsProtocolEnum[] _Protocols = new AnalyticsProtocolEnum[]
        {
            AnalyticsProtocolEnum.Rest, AnalyticsProtocolEnum.S3, AnalyticsProtocolEnum.Resp,
            AnalyticsProtocolEnum.Websocket, AnalyticsProtocolEnum.McpHttp, AnalyticsProtocolEnum.McpTcp
        };

        private readonly AnalyticsRecorder _Recorder;
        private readonly AnalyticsOperationRegistry _Registry;
        private readonly IAnalyticsStore _Store;
        private readonly AnalyticsSettings _Settings;
        private readonly ClusterSettings _Cluster;
        private readonly Dictionary<string, string?> _NameCache = new Dictionary<string, string?>(StringComparer.Ordinal);
        private readonly object _NameLock = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="recorder">Recorder.</param>
        /// <param name="registry">Operation registry.</param>
        /// <param name="store">Store.</param>
        /// <param name="settings">Live analytics settings.</param>
        /// <param name="cluster">Cluster settings (node liveness).</param>
        /// <param name="mode">Server mode.</param>
        /// <param name="nodeId">This node's id.</param>
        public AnalyticsQueryService(AnalyticsRecorder recorder, AnalyticsOperationRegistry registry, IAnalyticsStore store, AnalyticsSettings settings, ClusterSettings cluster, ServerModeEnum mode, string nodeId)
        {
            _Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            _Registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
            Mode = mode == ServerModeEnum.Memory ? "Memory" : "Durable";
            NodeId = nodeId ?? String.Empty;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Answer a view.
        /// </summary>
        /// <param name="query">Parsed query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The view's response body.</returns>
        public async Task<object> QueryAsync(AnalyticsQuery query, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(query);
            string? conflict = query.ContainersConflict();
            if (conflict != null && !await MatchesNoContainerAsync(query, token).ConfigureAwait(false)) throw new ArgumentException(conflict);
            switch (query.View)
            {
                case AnalyticsViewEnum.Series: return await SeriesAsync(query, token).ConfigureAwait(false);
                case AnalyticsViewEnum.Breakdown: return await BreakdownAsync(query, token).ConfigureAwait(false);
                case AnalyticsViewEnum.Histogram: return await HistogramAsync(query, token).ConfigureAwait(false);
                case AnalyticsViewEnum.Gauges: return await GaugesAsync(query, token).ConfigureAwait(false);
                case AnalyticsViewEnum.Live: return await LiveAsync(query, token).ConfigureAwait(false);
                case AnalyticsViewEnum.SlowRequests: return await SlowRequestsAsync(query, token).ConfigureAwait(false);
                case AnalyticsViewEnum.TopKeys: return await TopKeysAsync(query, token).ConfigureAwait(false);
                case AnalyticsViewEnum.Catalog: return await CatalogAsync(query, token).ConfigureAwait(false);
                default: throw new ArgumentException("Unknown view.");
            }
        }

        /// <summary>
        /// The series view.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsSeriesResponse> SeriesAsync(AnalyticsQuery q, CancellationToken token)
        {
            await FlushIfStaleAsync(token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Window w = ResolveWindow(q, now);
            AnalyticsGroupByEnum groupBy = q.GroupBy ?? AnalyticsGroupByEnum.None;
            bool latency = q.Metric == AnalyticsMetricEnum.Latency;
            Collected c = await CollectAsync(q, w, groupBy, true, true, token).ConfigureAwait(false);

            AnalyticsSeriesResponse response = new AnalyticsSeriesResponse { Metric = q.Metric, Latency = q.Latency, GroupBy = groupBy };
            await FillWindowAsync(response, w, now, token).ConfigureAwait(false);

            // Totals over everything, and the peak bucket.
            Agg all = new Agg();
            Agg[] perBucket = new Agg[w.Points];
            for (int i = 0; i < w.Points; i++) perBucket[i] = new Agg();
            foreach (Group g in c.Groups.Values)
            {
                all.Add(g.Total);
                if (g.Points == null) continue;
                for (int i = 0; i < w.Points; i++) if (g.Points[i] != null) perBucket[i].Add(g.Points[i]!);
            }
            response.Totals = BuildSummary(all, perBucket, w, now, c.TtfbObserved);

            List<Group> ordered = Order(c.Groups.Values, AnalyticsOrderByEnum.Count);
            List<Group> shown = ApplyTop(ordered, q.Top, w.Points);
            if (shown.Count == 0)
            {
                // Every bucket is present even with no traffic: one empty group.
                Group empty = NewGroup(groupBy == AnalyticsGroupByEnum.None ? "All" : OtherName, w.Points);
                empty.Label.Name = groupBy == AnalyticsGroupByEnum.None ? "All" : "(none)";
                if (groupBy == AnalyticsGroupByEnum.None) shown.Add(empty);
            }
            foreach (Group g in shown)
            {
                AnalyticsSeries s = new AnalyticsSeries
                {
                    Name = g.Label.Name,
                    Value = g.Label.Value,
                    Protocol = g.Label.Protocol,
                    Operation = g.Label.Operation,
                    ContainerId = g.Label.ContainerId,
                    ContainerName = g.Label.ContainerName,
                    NodeId = g.Label.NodeId,
                    StatusClass = g.Label.StatusClass,
                    TotalMeasured = g.Total.TotalMeasured(),
                    BytesMeasured = g.Total.BytesMeasured()
                };
                for (int i = 0; i < w.Points; i++)
                {
                    Agg? a = g.Points != null ? g.Points[i] : null;
                    s.Points.Add(BuildPoint(a, w, i, now, latency, q.Latency, c.TtfbObserved));
                }
                response.Series.Add(s);
            }
            return response;
        }

        /// <summary>
        /// The breakdown view.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsBreakdownResponse> BreakdownAsync(AnalyticsQuery q, CancellationToken token)
        {
            await FlushIfStaleAsync(token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Window w = ResolveWindow(q, now);
            AnalyticsGroupByEnum groupBy = q.GroupBy ?? AnalyticsGroupByEnum.Operation;
            if (groupBy == AnalyticsGroupByEnum.None) groupBy = AnalyticsGroupByEnum.Protocol;
            Collected c = await CollectAsync(q, w, groupBy, false, true, token).ConfigureAwait(false);

            AnalyticsBreakdownResponse response = new AnalyticsBreakdownResponse { GroupBy = groupBy, OrderBy = q.OrderBy };
            await FillWindowAsync(response, w, now, token).ConfigureAwait(false);

            long total = 0;
            foreach (Group g in c.Groups.Values) total += g.Total.Count;
            response.TotalCount = total;

            int limit = q.Limit ?? 50;
            List<Group> ordered = Order(c.Groups.Values, q.OrderBy);
            for (int i = 0; i < ordered.Count && i < limit; i++)
            {
                Group g = ordered[i];
                Agg a = g.Total;
                AnalyticsBreakdownRow row = new AnalyticsBreakdownRow
                {
                    Value = g.Label.Value,
                    Protocol = g.Label.Protocol,
                    Operation = g.Label.Operation,
                    ContainerId = g.Label.ContainerId,
                    ContainerName = g.Label.ContainerName,
                    NodeId = g.Label.NodeId,
                    StatusClass = g.Label.StatusClass,
                    Count = a.Count,
                    SharePercent = total > 0 ? Round(100.0 * a.Count / total) : 0,
                    SuccessCount = a.Success,
                    ClientErrorCount = a.ClientError,
                    ServerErrorCount = a.ServerError,
                    ErrorRate = a.ErrorRate(),
                    BytesIn = a.BytesIn,
                    BytesOut = a.BytesOut,
                    TotalMeasured = a.TotalMeasured(),
                    BytesMeasured = a.BytesMeasured()
                };
                if (!c.CountsOnly)
                {
                    row.RequestBytesAverage = a.Count > 0 ? Round((double)a.BytesIn / a.Count) : 0;
                    row.ResponseBytesAverage = a.Count > 0 ? Round((double)a.BytesOut / a.Count) : 0;
                    row.RequestBytesP95 = a.RequestSize != null ? (long)a.RequestSize.GetPercentile(95) : 0;
                    row.ResponseBytesP95 = a.ResponseSize != null ? (long)a.ResponseSize.GetPercentile(95) : 0;
                    row.Ttfb = c.TtfbObserved ? Stats(a.Ttfb, a.LatencyCount) : EmptyStats();
                    row.Total = Stats(a.Total, a.LatencyCount);
                }
                response.Rows.Add(row);
            }
            return response;
        }

        /// <summary>
        /// The histogram view.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsHistogramResponse> HistogramAsync(AnalyticsQuery q, CancellationToken token)
        {
            await FlushIfStaleAsync(token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Window w = ResolveWindow(q, now);
            if (q.GroupBy.HasValue && q.GroupBy.Value != AnalyticsGroupByEnum.None) throw new ArgumentException("The 'groupBy' parameter does not apply to the histogram.");
            if (q.HasContainerFilter && (q.Measure == AnalyticsMeasureEnum.Ttfb || q.Measure == AnalyticsMeasureEnum.RequestBytes || q.Measure == AnalyticsMeasureEnum.ResponseBytes)
                && !await MatchesNoContainerAsync(q, token).ConfigureAwait(false))
            {
                throw new ArgumentException("With the 'container' filter only measure=total is kept (container rollups hold the total-time histogram only).");
            }
            Collected c = await CollectAsync(q, w, AnalyticsGroupByEnum.None, false, true, token).ConfigureAwait(false);
            Agg all = new Agg();
            foreach (Group g in c.Groups.Values) all.Add(g.Total);

            AnalyticsHistogramResponse response = new AnalyticsHistogramResponse { Measure = q.Measure };
            await FillWindowAsync(response, w, now, token).ConfigureAwait(false);
            AnalyticsBucketHistogram? h;
            double scale;
            switch (q.Measure)
            {
                case AnalyticsMeasureEnum.Ttfb: h = all.Ttfb; scale = 1000.0; response.Unit = "ms"; break;
                case AnalyticsMeasureEnum.RequestBytes: h = all.RequestSize; scale = 1.0; response.Unit = "bytes"; break;
                case AnalyticsMeasureEnum.ResponseBytes: h = all.ResponseSize; scale = 1.0; response.Unit = "bytes"; break;
                default: h = all.Total; scale = 1000.0; response.Unit = "ms"; break;
            }
            if (h == null || h.Count == 0) return response;
            response.Count = h.Count;
            response.Bins = BuildBins(h, scale);
            return response;
        }

        /// <summary>
        /// The gauges view.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsGaugeResponse> GaugesAsync(AnalyticsQuery q, CancellationToken token)
        {
            DateTime now = DateTime.UtcNow;
            Window w = ResolveWindow(q, now);
            AnalyticsGaugeResponse response = new AnalyticsGaugeResponse();
            await FillWindowAsync(response, w, now, token).ConfigureAwait(false);
            AnalyticsGroupByEnum groupBy = q.GroupBy ?? AnalyticsGroupByEnum.None;

            string? containerId = null;
            if (q.Container != null)
            {
                containerId = await ContainerIdAsync(q.Container, token).ConfigureAwait(false);
                if (containerId == null) throw new ArgumentException("The container '" + q.Container + "' does not exist.");
            }
            HashSet<string>? containerIds = await ContainerIdsAsync(q, containerId, token).ConfigureAwait(false);

            HashSet<AnalyticsGaugeEnum> wanted = new HashSet<AnalyticsGaugeEnum>(q.Gauges);
            AnalyticsGaugeEnum? capacityMetric = null;
            foreach (AnalyticsGaugeEnum g in q.Gauges)
            {
                if (g == AnalyticsGaugeEnum.DiskFreeBytes || g == AnalyticsGaugeEnum.DiskTotalBytes || g == AnalyticsGaugeEnum.MemoryUsedBytes
                    || g == AnalyticsGaugeEnum.MemoryLimitBytes || g == AnalyticsGaugeEnum.DatabaseBytes)
                {
                    capacityMetric = g;
                    break;
                }
            }
            HashSet<AnalyticsGaugeEnum> read = new HashSet<AnalyticsGaugeEnum>(wanted);
            if (capacityMetric.HasValue)
            {
                read.Add(AnalyticsGaugeEnum.DiskFreeBytes);
                read.Add(AnalyticsGaugeEnum.DiskTotalBytes);
                read.Add(AnalyticsGaugeEnum.MemoryUsedBytes);
                read.Add(AnalyticsGaugeEnum.MemoryLimitBytes);
                read.Add(AnalyticsGaugeEnum.DatabaseBytes);
            }

            List<AnalyticsSampleRow> rows = await _Store.ReadSamplesAsync(w.Tier, w.From, w.To, new List<AnalyticsGaugeEnum>(read), containerIds, token).ConfigureAwait(false);
            Dictionary<string, GaugeGroup> groups = new Dictionary<string, GaugeGroup>(StringComparer.Ordinal);
            List<AnalyticsSampleRow> capacityRows = new List<AnalyticsSampleRow>();
            foreach (AnalyticsSampleRow row in rows)
            {
                if (q.Node != null && row.ScopeNodeId.Length > 0 && !String.Equals(row.ScopeNodeId, q.Node, StringComparison.Ordinal)) continue;
                if (containerIds != null && IsContainerGauge(row.Metric) && !containerIds.Contains(row.Dimension)) continue;
                int index = (int)((row.BucketUtc - w.From).Ticks / (w.Tier * TimeSpan.TicksPerMinute));
                if (index < 0 || index >= w.Points) continue;
                if (capacityMetric.HasValue && IsCapacityGauge(row.Metric)) capacityRows.Add(row);
                if (!wanted.Contains(row.Metric)) continue;

                // Disk gauges are per node and never summed; other node-scope gauges are summed across nodes unless
                // grouped by node.
                bool byNode = groupBy == AnalyticsGroupByEnum.Node || row.Metric == AnalyticsGaugeEnum.DiskFreeBytes || row.Metric == AnalyticsGaugeEnum.DiskTotalBytes;
                bool byDimension = groupBy == AnalyticsGroupByEnum.Protocol || groupBy == AnalyticsGroupByEnum.Container || groupBy == AnalyticsGroupByEnum.ValueType;
                string dimension = byDimension ? row.Dimension : String.Empty;
                string node = byNode ? row.ScopeNodeId : String.Empty;
                string key = (int)row.Metric + "\u001f" + dimension + "\u001f" + node;
                GaugeGroup? group;
                if (!groups.TryGetValue(key, out group))
                {
                    group = new GaugeGroup(row.Metric, dimension, node.Length > 0 ? node : null, w.Points);
                    groups[key] = group;
                }
                group.Add(index, row);
            }

            List<GaugeGroup> ordered = new List<GaugeGroup>(groups.Values);
            ordered.Sort((a, b) =>
            {
                int m = ((int)a.Metric).CompareTo((int)b.Metric);
                if (m != 0) return m;
                int d = String.CompareOrdinal(a.Dimension, b.Dimension);
                return d != 0 ? d : String.CompareOrdinal(a.NodeId ?? String.Empty, b.NodeId ?? String.Empty);
            });
            foreach (AnalyticsGaugeEnum metric in q.Gauges)
            {
                bool any = false;
                foreach (GaugeGroup g in ordered) if (g.Metric == metric) any = true;
                if (!any) ordered.Add(new GaugeGroup(metric, String.Empty, null, w.Points));
            }

            if (capacityMetric.HasValue) response.Projection = Project(capacityRows, capacityMetric.Value, w, now);

            foreach (GaugeGroup g in ordered)
            {
                AnalyticsGaugeSeries s = new AnalyticsGaugeSeries { Metric = g.Metric, Dimension = g.Dimension, NodeId = g.NodeId };
                if (g.Dimension.Length > 0 && IsContainerGauge(g.Metric))
                {
                    s.ContainerId = g.Dimension;
                    s.ContainerName = await ContainerNameAsync(g.Dimension, token).ConfigureAwait(false);
                    s.Dimension = s.ContainerName ?? g.Dimension;
                }
                if (capacityMetric.HasValue && IsCapacityGauge(g.Metric)) s.Projection = response.Projection;
                for (int i = 0; i < w.Points; i++)
                {
                    AnalyticsGaugePoint p = new AnalyticsGaugePoint { BucketStartUtc = w.From.AddMinutes((double)w.Tier * i) };
                    GaugeCell cell = g.Cells[i];
                    if (cell.SampleCount > 0)
                    {
                        p.Last = cell.Last;
                        p.Min = cell.Min;
                        p.Max = cell.Max;
                        p.Sum = cell.Sum;
                        p.SampleCount = cell.SampleCount;
                        p.Average = Round(cell.Average);
                    }
                    s.Points.Add(p);
                }
                response.Series.Add(s);
            }
            return response;
        }

        /// <summary>
        /// The live view.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsLiveResponse> LiveAsync(AnalyticsQuery q, CancellationToken token)
        {
            DateTime now = DateTime.UtcNow;
            AnalyticsLiveResponse response = new AnalyticsLiveResponse { Mode = Mode, AsOfUtc = now };
            response.Nodes = await NodesAsync(now, token).ConfigureAwait(false);

            // Peaks of the last hour, and other nodes' latest connection samples.
            List<AnalyticsSampleRow> samples = await _Store.ReadSamplesAsync(1, AnalyticsTiers.Floor(now, 1).AddMinutes(-60), now.AddMinutes(1),
                new List<AnalyticsGaugeEnum> { AnalyticsGaugeEnum.Connections, AnalyticsGaugeEnum.ConnectionsPeak }, token).ConfigureAwait(false);
            Dictionary<string, long> peaks = new Dictionary<string, long>(StringComparer.Ordinal);
            Dictionary<string, AnalyticsSampleRow> latest = new Dictionary<string, AnalyticsSampleRow>(StringComparer.Ordinal);
            foreach (AnalyticsSampleRow row in samples)
            {
                string key = row.ScopeNodeId + "\u001f" + row.Dimension;
                long peak;
                long value = row.Max;
                if (!peaks.TryGetValue(key, out peak) || value > peak) peaks[key] = value;
                if (row.Metric != AnalyticsGaugeEnum.Connections) continue;
                AnalyticsSampleRow? existing;
                if (!latest.TryGetValue(key, out existing) || row.BucketUtc > existing.BucketUtc) latest[key] = row;
            }

            Dictionary<AnalyticsProtocolEnum, long> current = LiveConnections != null ? LiveConnections() : new Dictionary<AnalyticsProtocolEnum, long>();
            foreach (AnalyticsProtocolEnum protocol in _Protocols)
            {
                long value;
                if (!current.TryGetValue(protocol, out value)) value = _Recorder.GetConnectionCount(protocol);
                string key = NodeId + "\u001f" + protocol;
                long peak;
                if (!peaks.TryGetValue(key, out peak)) peak = 0;
                // The recorder's peak since the last sample has not reached a gauge row yet.
                peak = Math.Max(peak, _Recorder.GetConnectionPeak(protocol));
                response.Connections.Add(new AnalyticsConnectionCount { Protocol = protocol, NodeId = NodeId, Current = value, PeakLastHour = Math.Max(peak, value) });
            }
            foreach (KeyValuePair<string, AnalyticsSampleRow> pair in latest)
            {
                if (String.Equals(pair.Value.ScopeNodeId, NodeId, StringComparison.Ordinal) || pair.Value.ScopeNodeId.Length == 0) continue;
                AnalyticsProtocolEnum protocol;
                if (!Enum.TryParse<AnalyticsProtocolEnum>(pair.Value.Dimension, out protocol)) continue;
                long peak;
                if (!peaks.TryGetValue(pair.Key, out peak)) peak = pair.Value.Last;
                response.Connections.Add(new AnalyticsConnectionCount { Protocol = protocol, NodeId = pair.Value.ScopeNodeId, Current = pair.Value.Last, PeakLastHour = Math.Max(peak, pair.Value.Last) });
            }

            response.WebsocketSubscriptions = LiveWebsocketSubscriptions != null ? LiveWebsocketSubscriptions() : 0;
            if (LiveRespClients != null) response.RespClients = LiveRespClients();
            if (LiveUploads != null)
            {
                HashSet<string>? uploadContainers = q.Containers.Count > 0 ? await ContainerIdsAsync(q, null, token).ConfigureAwait(false) : null;
                AnalyticsUploadList uploads = await LiveUploads(q.MaxUploads, uploadContainers, token).ConfigureAwait(false);
                response.MultipartUploads = uploads.Uploads;
                response.MultipartUploadCount = uploads.TotalCount;
            }
            if (LiveCapacity != null) response.Capacity = await LiveCapacity(token).ConfigureAwait(false);
            if (Mode == "Memory")
            {
                response.RequestHistoryBytes = RequestHistoryBytes != null ? RequestHistoryBytes() : 0;
                response.AnalyticsBytes = await _Store.SizeBytesAsync(token).ConfigureAwait(false);
            }
            return response;
        }

        /// <summary>
        /// The slow-requests view.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsSlowRequestPage> SlowRequestsAsync(AnalyticsQuery q, CancellationToken token)
        {
            await FlushIfStaleAsync(token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Window w = ResolveWindow(q, now);
            AnalyticsSlowRequestPage response = new AnalyticsSlowRequestPage { ThresholdMs = _Settings.SlowRequestThresholdMs };
            await FillWindowAsync(response, w, now, token).ConfigureAwait(false);

            string? containerId = null;
            if (q.Container != null)
            {
                containerId = await ContainerIdAsync(q.Container, token).ConfigureAwait(false);
                if (containerId == null) return response;
            }
            HashSet<string>? containerIds = await ContainerIdsAsync(q, containerId, token).ConfigureAwait(false);
            if (containerIds != null && containerIds.Count == 0) return response;
            int limit = q.Limit ?? 100;
            List<AnalyticsSlowRequest> rows = await _Store.ReadSlowRequestsAsync(w.From, w.To, 10000, containerIds, token).ConfigureAwait(false);
            rows.Sort((a, b) => b.CreatedUtc.CompareTo(a.CreatedUtc));
            foreach (AnalyticsSlowRequest r in rows)
            {
                if (q.Protocols.Count > 0 && !q.Protocols.Contains(r.Protocol)) continue;
                if (q.Operations.Count > 0 && !q.Operations.Contains(r.Operation)) continue;
                if (q.Node != null && !String.Equals(r.NodeId, q.Node, StringComparison.Ordinal)) continue;
                if (q.StatusClass.HasValue && r.StatusClass != q.StatusClass.Value) continue;
                if (containerIds != null && (r.ContainerId == null || !containerIds.Contains(r.ContainerId))) continue;
                AnalyticsSlowRequestEntry e = new AnalyticsSlowRequestEntry
                {
                    Id = r.Id,
                    NodeId = r.NodeId,
                    CreatedUtc = r.CreatedUtc,
                    Protocol = r.Protocol,
                    Operation = r.Operation,
                    ContainerId = r.ContainerId,
                    ContainerName = r.ContainerName,
                    StatusClass = r.StatusClass,
                    StatusCode = r.StatusCode,
                    TtfbMs = Round(r.TtfbUs / 1000.0),
                    TotalMs = Round(r.TotalUs / 1000.0),
                    BytesIn = r.BytesIn,
                    BytesOut = r.BytesOut,
                    Client = r.Client
                };
                if (e.ContainerName == null && !String.IsNullOrEmpty(r.ContainerId)) e.ContainerName = await ContainerNameAsync(r.ContainerId, token).ConfigureAwait(false);
                e.SetKey(r.ObjectKey);
                response.Entries.Add(e);
                if (response.Entries.Count >= limit) break;
            }
            return response;
        }

        /// <summary>
        /// The top-keys view. Keys are sampled one in <c>KeySampleRate</c>; counts are scaled back up.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsTopKeysResponse> TopKeysAsync(AnalyticsQuery q, CancellationToken token)
        {
            await FlushIfStaleAsync(token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Window w = ResolveWindow(q, now);
            AnalyticsTopKeysResponse response = new AnalyticsTopKeysResponse { Applicable = _Settings.CaptureKeys, SampleRate = _Settings.KeySampleRate };
            await FillWindowAsync(response, w, now, token).ConfigureAwait(false);
            if (!_Settings.CaptureKeys) return response;

            string? containerId = null;
            if (q.Container != null)
            {
                containerId = await ContainerIdAsync(q.Container, token).ConfigureAwait(false);
                if (containerId == null) return response;
            }
            HashSet<string>? containerIds = await ContainerIdsAsync(q, containerId, token).ConfigureAwait(false);
            if (containerIds != null && containerIds.Count == 0) return response;
            List<AnalyticsStoredBucket> buckets = await _Store.ReadBucketsAsync(new AnalyticsBucketQuery
            {
                Tier = w.Tier, FromUtc = w.From, ToUtc = w.To, NodeId = q.Node, Series = false, Containers = false, Dimensions = false, TopKeys = true,
                ContainerIds = containerIds != null ? new List<string>(containerIds) : null
            }, token).ConfigureAwait(false);
            Dictionary<string, SpaceSavingSketch> merged = new Dictionary<string, SpaceSavingSketch>(StringComparer.Ordinal);
            foreach (AnalyticsStoredBucket b in buckets)
            {
                foreach (KeyValuePair<string, SpaceSavingSketch> pair in b.Rows.TopKeys)
                {
                    if (containerIds != null && !containerIds.Contains(pair.Key)) continue;
                    SpaceSavingSketch? sketch;
                    if (!merged.TryGetValue(pair.Key, out sketch))
                    {
                        sketch = new SpaceSavingSketch(Math.Max(64, _Settings.TopKeysPerContainer * 4));
                        merged[pair.Key] = sketch;
                    }
                    sketch.Merge(pair.Value);
                }
            }
            int limit = q.Limit ?? 20;
            long rate = Math.Max(1, _Settings.KeySampleRate);
            List<AnalyticsTopKey> keys = new List<AnalyticsTopKey>();
            foreach (KeyValuePair<string, SpaceSavingSketch> pair in merged)
            {
                string? name = await ContainerNameAsync(pair.Key, token).ConfigureAwait(false);
                foreach (SpaceSavingEntry entry in pair.Value.GetTop(limit))
                {
                    AnalyticsTopKey k = new AnalyticsTopKey
                    {
                        ContainerId = pair.Key,
                        ContainerName = name ?? pair.Key,
                        EstimatedCount = entry.EstimatedCount * rate,
                        ErrorBound = entry.ErrorBound * rate
                    };
                    k.SetKey(entry.Key);
                    keys.Add(k);
                }
            }
            keys.Sort((a, b) => b.EstimatedCount.CompareTo(a.EstimatedCount));
            if (keys.Count > limit) keys.RemoveRange(limit, keys.Count - limit);
            response.Keys = keys;
            return response;
        }

        /// <summary>
        /// The catalog view.
        /// </summary>
        /// <param name="q">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsCatalog> CatalogAsync(AnalyticsQuery q, CancellationToken token)
        {
            await FlushIfStaleAsync(token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            Window w = ResolveWindow(q, now);
            AnalyticsCatalog response = new AnalyticsCatalog
            {
                Enabled = _Settings.Enabled,
                CaptureKeys = _Settings.CaptureKeys,
                SeriesCount = _Recorder.SeriesCount,
                Series = _Recorder.SeriesCount,
                OverflowedSeries = _Recorder.OverflowedSeries,
                Settings = AnalyticsSettingsView.FromSettings(_Settings)
            };
            await FillWindowAsync(response, w, now, token).ConfigureAwait(false);
            foreach (AnalyticsProtocolEnum p in _Protocols) response.Protocols.Add(p.ToString());

            List<AnalyticsStoredBucket> buckets = await _Store.ReadBucketsAsync(new AnalyticsBucketQuery
            {
                Tier = w.Tier, FromUtc = w.From, ToUtc = w.To, NodeId = q.Node, Series = true
            }, token).ConfigureAwait(false);
            Dictionary<string, AnalyticsOperationCount> ops = new Dictionary<string, AnalyticsOperationCount>(StringComparer.Ordinal);
            foreach (AnalyticsStoredBucket b in buckets)
            {
                foreach (AnalyticsSeriesRollup s in b.Rows.Series)
                {
                    if (s.RequestCount == 0) continue;
                    string key = (int)s.Protocol + "\u001f" + s.Operation;
                    AnalyticsOperationCount? oc;
                    if (!ops.TryGetValue(key, out oc))
                    {
                        oc = new AnalyticsOperationCount
                        {
                            Protocol = s.Protocol,
                            Operation = s.Operation,
                            Blocking = _Registry.IsBlocking(s.Protocol, s.Operation),
                            CommandFamily = s.Protocol == AnalyticsProtocolEnum.Resp ? _Registry.CommandFamily(s.Operation) : null
                        };
                        ops[key] = oc;
                    }
                    oc.Count += s.RequestCount;
                }
            }
            response.Operations = new List<AnalyticsOperationCount>(ops.Values);
            response.Operations.Sort((a, b) => b.Count != a.Count ? b.Count.CompareTo(a.Count) : String.CompareOrdinal(a.Operation, b.Operation));

            if (q.Containers.Count > 0)
            {
                // Only the named containers (and only the one named by 'container' as well, when given).
                List<AnalyticsContainerRef> named = await ResolveNamesAsync(q.Containers, token).ConfigureAwait(false);
                response.Containers = new List<AnalyticsContainerRef>();
                foreach (AnalyticsContainerRef r in named)
                {
                    if (q.Container == null || String.Equals(r.Name, q.Container, StringComparison.Ordinal)) response.Containers.Add(r);
                }
            }
            else if (ListContainers != null)
            {
                response.Containers = await ListContainers(token).ConfigureAwait(false);
            }

            Dictionary<int, DateTime> oldest = await _Store.ReadOldestBucketsAsync(token).ConfigureAwait(false);
            foreach (int tier in AnalyticsTiers.Minutes)
            {
                DateTime o;
                response.Tiers.Add(new AnalyticsTierInfo
                {
                    BucketMinutes = tier,
                    BucketSeconds = tier * 60,
                    Resolution = AnalyticsTiers.Resolution(tier),
                    RetentionHours = (int)AnalyticsTiers.Retention(_Settings, tier).TotalHours,
                    OldestBucketUtc = oldest.TryGetValue(tier, out o) ? o : null
                });
            }
            response.StoredBytes = await _Store.SizeBytesAsync(token).ConfigureAwait(false);
            response.MaxBytes = _Store.MaxBytes;
            return response;
        }

        /// <summary>
        /// Delete every analytics row (every node in Durable mode, this node in Memory mode). The minute in
        /// progress on this node is discarded too.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        public async Task<AnalyticsResetResult> ResetAsync(CancellationToken token)
        {
            if (Flush != null) await Flush.FlushNowAsync(token).ConfigureAwait(false);
            long deleted = await _Store.ResetAsync(token).ConfigureAwait(false);
            if (Flush != null) Flush.Writer.Clear(DateTime.UtcNow);
            Sampler?.Clear();
            List<AnalyticsSlowRequest> drained = new List<AnalyticsSlowRequest>();
            _Recorder.DrainSlowRequests(drained);
            return new AnalyticsResetResult { DeletedRows = deleted };
        }

        #endregion

        #region Private-Methods

        private async Task FlushIfStaleAsync(CancellationToken token)
        {
            AnalyticsFlushService? flush = Flush;
            if (flush == null) return;
            if (DateTime.UtcNow - flush.LastFlushUtc < TimeSpan.FromSeconds(1)) return;
            await flush.FlushNowAsync(token).ConfigureAwait(false);
        }

        private Window ResolveWindow(AnalyticsQuery q, DateTime now)
        {
            int tier;
            DateTime from;
            DateTime to;
            if (q.Range != null)
            {
                int points;
                switch (q.Range)
                {
                    case "hour": tier = 1; points = 60; break;
                    case "week": tier = 60; points = 168; break;
                    case "month": tier = 360; points = 120; break;
                    default: tier = 15; points = 96; break;
                }
                to = AnalyticsTiers.Floor(now, tier).AddMinutes(tier);
                from = to.AddMinutes(-(double)tier * points);
                if (q.BucketMinutes.HasValue)
                {
                    tier = q.BucketMinutes.Value;
                    to = AnalyticsTiers.Ceiling(to, tier);
                    from = AnalyticsTiers.Floor(from, tier);
                }
            }
            else
            {
                DateTime f = q.FromUtc ?? now.AddDays(-1);
                DateTime t = q.ToUtc ?? now;
                if (q.BucketMinutes.HasValue)
                {
                    tier = q.BucketMinutes.Value;
                }
                else
                {
                    tier = 360;
                    foreach (int candidate in AnalyticsTiers.Minutes)
                    {
                        long count = (AnalyticsTiers.Ceiling(t, candidate) - AnalyticsTiers.Floor(f, candidate)).Ticks / (candidate * TimeSpan.TicksPerMinute);
                        if (count <= 360)
                        {
                            tier = candidate;
                            break;
                        }
                    }
                    while (tier < 360 && f < now - AnalyticsTiers.Retention(_Settings, tier)) tier = NextTier(tier);
                }
                from = AnalyticsTiers.Floor(f, tier);
                to = AnalyticsTiers.Ceiling(t, tier);
                if (to <= from) to = from.AddMinutes(tier);
            }

            long n = (to - from).Ticks / (tier * TimeSpan.TicksPerMinute);
            if (n > 1000) throw new ArgumentException("The window holds " + n + " buckets of " + tier + " minutes; at most 1,000 are allowed (widen 'bucketMinutes' or narrow the window).");
            Window w = new Window(tier, from, to, (int)n);
            w.Partial = from < now - AnalyticsTiers.Retention(_Settings, tier);
            return w;
        }

        private static int NextTier(int tier)
        {
            switch (tier)
            {
                case 1: return 15;
                case 15: return 60;
                default: return 360;
            }
        }

        private async Task FillWindowAsync(AnalyticsWindowResponse response, Window w, DateTime now, CancellationToken token)
        {
            response.Mode = Mode;
            response.FromUtc = w.From;
            response.ToUtc = w.To;
            response.BucketMinutes = w.Tier;
            response.BucketSeconds = w.Tier * 60;
            response.Resolution = AnalyticsTiers.Resolution(w.Tier);
            response.Nodes = await NodesAsync(now, token).ConfigureAwait(false);
            bool stale = false;
            TimeSpan allowed = TimeSpan.FromSeconds(2 * Math.Max(1, _Settings.FlushIntervalSeconds)) + TimeSpan.FromMinutes(1);
            foreach (AnalyticsNodeStatus node in response.Nodes)
            {
                if (node.IsAlive && node.LastFlushUtc.HasValue && now - node.LastFlushUtc.Value > allowed) stale = true;
            }
            response.Partial = w.Partial || stale;
        }

        private async Task<List<AnalyticsNodeStatus>> NodesAsync(DateTime now, CancellationToken token)
        {
            Dictionary<string, DateTime> flushes = await _Store.ReadLastFlushAsync(token).ConfigureAwait(false);
            List<AnalyticsNodeStatus> nodes = new List<AnalyticsNodeStatus>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            if (ListNodes != null)
            {
                IReadOnlyList<NodeRecord> records = await ListNodes(token).ConfigureAwait(false);
                foreach (NodeRecord r in records)
                {
                    bool alive = now - r.LastHeartbeatUtc <= TimeSpan.FromSeconds(_Cluster.NodeDeadAfterSeconds);
                    nodes.Add(NodeStatus(r.Id, String.IsNullOrEmpty(r.Hostname) ? r.Id : r.Hostname!, alive, flushes));
                    seen.Add(r.Id);
                }
            }
            if (!seen.Contains(NodeId))
            {
                nodes.Add(NodeStatus(NodeId, Environment.MachineName, true, flushes));
                seen.Add(NodeId);
            }
            foreach (KeyValuePair<string, DateTime> pair in flushes)
            {
                if (seen.Contains(pair.Key) || pair.Key.Length == 0) continue;
                nodes.Add(NodeStatus(pair.Key, pair.Key, false, flushes));
            }
            nodes.Sort((a, b) => String.CompareOrdinal(a.NodeId, b.NodeId));
            return nodes;
        }

        private static AnalyticsNodeStatus NodeStatus(string id, string name, bool alive, Dictionary<string, DateTime> flushes)
        {
            DateTime last;
            return new AnalyticsNodeStatus
            {
                NodeId = id,
                Id = id,
                Name = name,
                IsAlive = alive,
                Live = alive,
                LastFlushUtc = flushes.TryGetValue(id, out last) ? last : null
            };
        }

        private async Task<Collected> CollectAsync(AnalyticsQuery q, Window w, AnalyticsGroupByEnum groupBy, bool perPoint, bool histograms, CancellationToken token)
        {
            Collected c = new Collected();
            c.PointHistograms = perPoint && q.Metric == AnalyticsMetricEnum.Latency;
            bool dimensionGroup = groupBy == AnalyticsGroupByEnum.StatusCode || groupBy == AnalyticsGroupByEnum.Client || groupBy == AnalyticsGroupByEnum.ErrorKind
                || groupBy == AnalyticsGroupByEnum.ScriptCommand;
            bool containerRows = q.HasContainerFilter || groupBy == AnalyticsGroupByEnum.Container;

            string? containerId = null;
            if (q.Container != null)
            {
                containerId = await ContainerIdAsync(q.Container, token).ConfigureAwait(false);
                if (containerId == null) throw new ArgumentException("The container '" + q.Container + "' does not exist.");
            }
            HashSet<string>? containerIds = await ContainerIdsAsync(q, containerId, token).ConfigureAwait(false);

            // A container filter naming no existing container matches nothing, whatever the grouping: the answer is
            // empty, not a refusal (a tenant with no containers yet, behind a gateway that scopes by container).
            if (containerIds != null && containerIds.Count == 0)
            {
                c.TtfbObserved = !containerRows || dimensionGroup;
                c.CountsOnly = dimensionGroup;
                return c;
            }

            // Dimension counts are kept per protocol, not per container: a container filter cannot narrow them, and
            // answering node-wide counts to a filtered query would show traffic outside the filter.
            if (dimensionGroup && q.HasContainerFilter)
            {
                throw new ArgumentException("Dimension counts are kept per protocol, not per container: groupBy=" + groupBy + " cannot be combined with the 'container' filter.");
            }
            if (dimensionGroup) containerIds = null;
            if (containerRows && !dimensionGroup && q.Operations.Count > 0) throw new ArgumentException("The 'container' and 'operation' filters cannot be combined.");
            if (containerRows && !dimensionGroup && (groupBy == AnalyticsGroupByEnum.Operation || groupBy == AnalyticsGroupByEnum.CommandFamily))
            {
                throw new ArgumentException("Container rollups are kept per protocol, not per operation: groupBy=" + groupBy + " cannot be combined with the 'container' filter.");
            }
            if (containerRows && !dimensionGroup && groupBy == AnalyticsGroupByEnum.StatusClass)
            {
                throw new ArgumentException("Container rollups keep error counts, not status classes: groupBy=statusClass cannot be combined with the 'container' filter.");
            }

            // A container filter naming no existing container matches nothing: nothing to read.
            List<AnalyticsStoredBucket> buckets = containerIds != null && containerIds.Count == 0
                ? new List<AnalyticsStoredBucket>()
                : await _Store.ReadBucketsAsync(new AnalyticsBucketQuery
                {
                    Tier = w.Tier,
                    FromUtc = w.From,
                    ToUtc = w.To,
                    NodeId = q.Node,
                    ContainerIds = containerIds != null ? new List<string>(containerIds) : null,
                    Series = !containerRows && !dimensionGroup,
                    Containers = containerRows && !dimensionGroup,
                    Dimensions = dimensionGroup || q.ExcludeStatus.Count > 0
                }, token).ConfigureAwait(false);

            long tierTicks = w.Tier * TimeSpan.TicksPerMinute;
            c.TtfbObserved = !containerRows || dimensionGroup;
            c.CountsOnly = dimensionGroup;
            foreach (AnalyticsStoredBucket b in buckets)
            {
                int index = (int)((b.BucketUtc - w.From).Ticks / tierTicks);
                if (index < 0 || index >= w.Points) continue;

                if (dimensionGroup)
                {
                    AnalyticsDimensionKindEnum kind = groupBy == AnalyticsGroupByEnum.StatusCode ? AnalyticsDimensionKindEnum.StatusCode
                        : groupBy == AnalyticsGroupByEnum.Client ? AnalyticsDimensionKindEnum.Client
                        : groupBy == AnalyticsGroupByEnum.ScriptCommand ? AnalyticsDimensionKindEnum.ScriptCommand : AnalyticsDimensionKindEnum.RespErrorKind;
                    foreach (AnalyticsDimensionRollup d in b.Rows.Dimensions)
                    {
                        if (d.Kind != kind || d.Count == 0) continue;
                        if (q.Protocols.Count > 0 && !q.Protocols.Contains(d.Protocol)) continue;
                        if (kind == AnalyticsDimensionKindEnum.StatusCode && q.ExcludeStatus.Count > 0)
                        {
                            int code;
                            if (Int32.TryParse(d.Value, out code) && q.ExcludeStatus.Contains(code)) continue;
                        }
                        Group g = GetGroup(c, d.Value, w.Points, perPoint);
                        g.Label.Name = d.Value;
                        g.Label.Value = d.Value;
                        Agg a = new Agg();
                        a.Count = d.Count;
                        if (kind == AnalyticsDimensionKindEnum.StatusCode)
                        {
                            int code;
                            if (Int32.TryParse(d.Value, out code))
                            {
                                if (code >= 500) a.ServerError = d.Count;
                                else if (code >= 400) a.ClientError = d.Count;
                                else a.Success = d.Count;
                            }
                        }
                        else if (kind == AnalyticsDimensionKindEnum.RespErrorKind)
                        {
                            if (String.Equals(d.Value, "OOM", StringComparison.Ordinal) || String.Equals(d.Value, "ERR-INTERNAL", StringComparison.Ordinal)) a.ServerError = d.Count;
                            else a.ClientError = d.Count;
                        }
                        else
                        {
                            a.Success = d.Count;
                        }
                        a.MarkProtocol(d.Protocol);
                        AddTo(g, index, a, perPoint);
                    }
                    continue;
                }

                if (containerRows)
                {
                    foreach (AnalyticsContainerRollup r in b.Rows.Containers)
                    {
                        if (r.RequestCount == 0) continue;
                        if (containerIds != null && !containerIds.Contains(r.ContainerId)) continue;
                        if (q.Protocols.Count > 0 && !q.Protocols.Contains(r.Protocol)) continue;
                        Agg a = new Agg();
                        a.Count = r.RequestCount;
                        a.ServerError = r.ServerErrorCount;
                        a.ClientError = Math.Max(0, r.ErrorCount - r.ServerErrorCount);
                        a.Success = Math.Max(0, r.RequestCount - r.ErrorCount);
                        if (q.StatusClass.HasValue)
                        {
                            long kept = q.StatusClass.Value == AnalyticsStatusClassEnum.Success ? a.Success
                                : q.StatusClass.Value == AnalyticsStatusClassEnum.ClientError ? a.ClientError : a.ServerError;
                            if (kept == 0) continue;
                            a.Success = q.StatusClass.Value == AnalyticsStatusClassEnum.Success ? kept : 0;
                            a.ClientError = q.StatusClass.Value == AnalyticsStatusClassEnum.ClientError ? kept : 0;
                            a.ServerError = q.StatusClass.Value == AnalyticsStatusClassEnum.ServerError ? kept : 0;
                            a.Count = kept;
                        }
                        a.BytesIn = r.BytesIn;
                        a.BytesOut = r.BytesOut;
                        a.MarkProtocol(r.Protocol);
                        if (histograms)
                        {
                            a.Total = new AnalyticsHistogram();
                            a.Total.Merge(r.Total);
                            a.LatencyCount = r.Total.Count;
                        }
                        string key;
                        Group g;
                        if (groupBy == AnalyticsGroupByEnum.Container)
                        {
                            key = r.ContainerId;
                            g = GetGroup(c, key, w.Points, perPoint);
                            if (g.Label.ContainerId == null)
                            {
                                g.Label.ContainerId = r.ContainerId;
                                g.Label.ContainerName = await ContainerNameAsync(r.ContainerId, token).ConfigureAwait(false) ?? r.ContainerId;
                                g.Label.Name = g.Label.ContainerName;
                                g.Label.Value = g.Label.ContainerName;
                            }
                        }
                        else
                        {
                            g = GetGroupFor(c, groupBy, r.Protocol, String.Empty, null, b.NodeId, w.Points, perPoint);
                        }
                        AddTo(g, index, a, perPoint);
                    }
                    continue;
                }

                Dictionary<string, long>? excluded = null;
                if (q.ExcludeStatus.Count > 0) excluded = ExcludedCounts(b.Rows, q.ExcludeStatus);

                foreach (AnalyticsSeriesRollup s in b.Rows.Series)
                {
                    if (s.RequestCount == 0) continue;
                    if (q.Protocols.Count > 0 && !q.Protocols.Contains(s.Protocol)) continue;
                    if (q.Operations.Count > 0 && !q.Operations.Contains(s.Operation)) continue;
                    if (q.StatusClass.HasValue && s.StatusClass != q.StatusClass.Value) continue;
                    if (groupBy == AnalyticsGroupByEnum.CommandFamily && s.Protocol != AnalyticsProtocolEnum.Resp) continue;

                    long count = s.RequestCount;
                    if (excluded != null)
                    {
                        long minus;
                        if (excluded.TryGetValue(ExcludedKey(s.Protocol, s.Operation, s.StatusClass), out minus)) count -= Math.Min(count, minus);
                        if (count == 0) continue;
                    }

                    Agg a = new Agg();
                    a.Count = count;
                    if (s.StatusClass == AnalyticsStatusClassEnum.Success) a.Success = count;
                    else if (s.StatusClass == AnalyticsStatusClassEnum.ClientError) a.ClientError = count;
                    else a.ServerError = count;
                    a.BytesIn = s.BytesIn;
                    a.BytesOut = s.BytesOut;
                    a.MarkProtocol(s.Protocol);
                    if (histograms)
                    {
                        bool latencyKept = !(q.ExcludeBlocking && _Registry.IsBlocking(s.Protocol, s.Operation));
                        if (latencyKept)
                        {
                            a.Ttfb = s.Ttfb;
                            a.Total = s.Total;
                            a.LatencyCount = s.Total.Count;
                        }
                        a.RequestSize = s.RequestSize;
                        a.ResponseSize = s.ResponseSize;
                    }

                    Group g = GetGroupFor(c, groupBy, s.Protocol, s.Operation, s.StatusClass, b.NodeId, w.Points, perPoint);
                    AddTo(g, index, a, perPoint);
                }
            }
            return c;
        }

        private static Dictionary<string, long> ExcludedCounts(AnalyticsMinuteRollup rows, HashSet<int> codes)
        {
            Dictionary<string, long> result = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (AnalyticsDimensionRollup d in rows.Dimensions)
            {
                if (d.Kind != AnalyticsDimensionKindEnum.OperationStatusCode) continue;
                int space = d.Value.IndexOf(' ');
                if (space <= 0) continue;
                int code;
                if (!Int32.TryParse(d.Value.AsSpan(0, space), out code) || !codes.Contains(code)) continue;
                string operation = d.Value.Substring(space + 1);
                AnalyticsStatusClassEnum cls = code >= 500 ? AnalyticsStatusClassEnum.ServerError : AnalyticsStatusClassEnum.ClientError;
                string key = ExcludedKey(d.Protocol, operation, cls);
                long existing;
                result.TryGetValue(key, out existing);
                result[key] = existing + d.Count;
            }
            return result;
        }

        private static string ExcludedKey(AnalyticsProtocolEnum protocol, string operation, AnalyticsStatusClassEnum cls)
        {
            return (int)protocol + "\u001f" + (int)cls + "\u001f" + operation;
        }

        private Group GetGroupFor(Collected c, AnalyticsGroupByEnum groupBy, AnalyticsProtocolEnum protocol, string operation, AnalyticsStatusClassEnum? cls, string nodeId, int points, bool perPoint)
        {
            Group g;
            switch (groupBy)
            {
                case AnalyticsGroupByEnum.Protocol:
                    g = GetGroup(c, protocol.ToString(), points, perPoint);
                    g.Label.Protocol = protocol;
                    g.Label.Name = protocol.ToString();
                    g.Label.Value = protocol.ToString();
                    return g;
                case AnalyticsGroupByEnum.Operation:
                    g = GetGroup(c, (int)protocol + "\u001f" + operation, points, perPoint);
                    g.Label.Protocol = protocol;
                    g.Label.Operation = operation;
                    g.Label.Name = operation;
                    g.Label.Value = operation;
                    return g;
                case AnalyticsGroupByEnum.Node:
                    g = GetGroup(c, nodeId, points, perPoint);
                    g.Label.NodeId = nodeId;
                    g.Label.Name = nodeId;
                    g.Label.Value = nodeId;
                    return g;
                case AnalyticsGroupByEnum.StatusClass:
                    string name = (cls ?? AnalyticsStatusClassEnum.Success).ToString();
                    g = GetGroup(c, name, points, perPoint);
                    g.Label.StatusClass = cls;
                    g.Label.Name = name;
                    g.Label.Value = name;
                    return g;
                case AnalyticsGroupByEnum.CommandFamily:
                    string family = _Registry.CommandFamily(operation);
                    g = GetGroup(c, family, points, perPoint);
                    g.Label.Protocol = AnalyticsProtocolEnum.Resp;
                    g.Label.Name = family;
                    g.Label.Value = family;
                    return g;
                default:
                    g = GetGroup(c, "All", points, perPoint);
                    g.Label.Name = "All";
                    g.Label.Value = null;
                    return g;
            }
        }

        private static Group GetGroup(Collected c, string key, int points, bool perPoint)
        {
            Group? g;
            if (!c.Groups.TryGetValue(key, out g))
            {
                g = NewGroup(key, perPoint ? points : 0);
                g.PointHistograms = c.PointHistograms;
                c.Groups[key] = g;
            }
            return g;
        }

        private static Group NewGroup(string key, int points)
        {
            Group g = new Group(key);
            if (points > 0) g.Points = new Agg?[points];
            return g;
        }

        private static void AddTo(Group g, int index, Agg a, bool perPoint)
        {
            g.Total.Add(a);
            if (!perPoint || g.Points == null) return;
            Agg? p = g.Points[index];
            if (p == null)
            {
                p = new Agg();
                g.Points[index] = p;
            }
            p.Add(a, g.PointHistograms);
        }

        private static List<Group> Order(IEnumerable<Group> groups, AnalyticsOrderByEnum orderBy)
        {
            List<Group> list = new List<Group>(groups);
            list.Sort((a, b) =>
            {
                int cmp;
                switch (orderBy)
                {
                    case AnalyticsOrderByEnum.Errors: cmp = (b.Total.ClientError + b.Total.ServerError).CompareTo(a.Total.ClientError + a.Total.ServerError); break;
                    case AnalyticsOrderByEnum.ErrorRate: cmp = b.Total.ErrorRate().CompareTo(a.Total.ErrorRate()); break;
                    case AnalyticsOrderByEnum.P99: cmp = (b.Total.Total != null ? b.Total.Total.GetPercentile(99) : 0).CompareTo(a.Total.Total != null ? a.Total.Total.GetPercentile(99) : 0); break;
                    case AnalyticsOrderByEnum.Bytes: cmp = (b.Total.BytesIn + b.Total.BytesOut).CompareTo(a.Total.BytesIn + a.Total.BytesOut); break;
                    default: cmp = 0; break;
                }
                if (cmp == 0) cmp = b.Total.Count.CompareTo(a.Total.Count);
                return cmp != 0 ? cmp : String.CompareOrdinal(a.Key, b.Key);
            });
            return list;
        }

        private static List<Group> ApplyTop(List<Group> ordered, int top, int points)
        {
            if (ordered.Count <= top) return ordered;
            List<Group> shown = ordered.GetRange(0, top);
            Group other = NewGroup(OtherName, points);
            other.Label.Name = OtherName;
            other.Label.Value = OtherName;
            for (int i = top; i < ordered.Count; i++)
            {
                Group g = ordered[i];
                other.Total.Add(g.Total);
                if (g.Points == null || other.Points == null) continue;
                for (int p = 0; p < points; p++)
                {
                    Agg? a = g.Points[p];
                    if (a == null) continue;
                    Agg? o = other.Points[p];
                    if (o == null)
                    {
                        o = new Agg();
                        other.Points[p] = o;
                    }
                    o.Add(a);
                }
            }
            shown.Add(other);
            return shown;
        }

        private static AnalyticsPoint BuildPoint(Agg? a, Window w, int index, DateTime now, bool latency, AnalyticsLatencyEnum measure, bool ttfbObserved)
        {
            DateTime start = w.From.AddMinutes((double)w.Tier * index);
            DateTime end = start.AddMinutes(w.Tier);
            bool open = start <= now && now < end;
            double seconds = open ? Math.Max(1.0, (now - start).TotalSeconds) : w.Tier * 60.0;
            if (start > now) seconds = w.Tier * 60.0;
            AnalyticsPoint p = new AnalyticsPoint { BucketStartUtc = start, Open = open };
            if (a == null) return p;
            p.Count = a.Count;
            p.SuccessCount = a.Success;
            p.ClientErrorCount = a.ClientError;
            p.ServerErrorCount = a.ServerError;
            p.ErrorRate = a.ErrorRate();
            p.RequestsPerSecond = Round(a.Count / seconds);
            p.BytesIn = a.BytesIn;
            p.BytesOut = a.BytesOut;
            p.BytesInPerSecond = Round(a.BytesIn / seconds);
            p.BytesOutPerSecond = Round(a.BytesOut / seconds);
            if (latency)
            {
                AnalyticsHistogram? h = measure == AnalyticsLatencyEnum.Ttfb ? (ttfbObserved ? a.Ttfb : null) : a.Total;
                if (h != null && h.Count > 0)
                {
                    p.AverageMs = Ms(h.Average);
                    p.P50Ms = Ms(h.GetPercentile(50));
                    p.P95Ms = Ms(h.GetPercentile(95));
                    p.P99Ms = Ms(h.GetPercentile(99));
                    p.P999Ms = Ms(h.GetPercentile(99.9));
                    p.MaxMs = Ms(h.Max);
                }
            }
            return p;
        }

        private static AnalyticsSummary BuildSummary(Agg all, Agg[] perBucket, Window w, DateTime now, bool ttfbObserved)
        {
            AnalyticsSummary s = new AnalyticsSummary
            {
                Count = all.Count,
                ErrorRate = all.ErrorRate(),
                BytesIn = all.BytesIn,
                BytesOut = all.BytesOut
            };
            double peak = 0;
            DateTime? peakStart = null;
            for (int i = 0; i < perBucket.Length; i++)
            {
                if (perBucket[i].Count == 0) continue;
                DateTime start = w.From.AddMinutes((double)w.Tier * i);
                bool open = start <= now && now < start.AddMinutes(w.Tier);
                double seconds = open ? Math.Max(1.0, (now - start).TotalSeconds) : w.Tier * 60.0;
                double rate = perBucket[i].Count / seconds;
                if (rate > peak)
                {
                    peak = rate;
                    peakStart = start;
                }
            }
            s.PeakRequestsPerSecond = Round(peak);
            s.PeakBucketStartUtc = peakStart;
            if (ttfbObserved && all.Ttfb != null && all.Ttfb.Count > 0)
            {
                s.TtfbAverageMs = Ms(all.Ttfb.Average);
                s.TtfbP50Ms = Ms(all.Ttfb.GetPercentile(50));
                s.TtfbP95Ms = Ms(all.Ttfb.GetPercentile(95));
                s.TtfbP99Ms = Ms(all.Ttfb.GetPercentile(99));
                s.TtfbP999Ms = Ms(all.Ttfb.GetPercentile(99.9));
            }
            if (all.Total != null && all.Total.Count > 0)
            {
                s.TotalAverageMs = Ms(all.Total.Average);
                s.TotalP50Ms = Ms(all.Total.GetPercentile(50));
                s.TotalP95Ms = Ms(all.Total.GetPercentile(95));
                s.TotalP99Ms = Ms(all.Total.GetPercentile(99));
                s.TotalP999Ms = Ms(all.Total.GetPercentile(99.9));
                s.TotalMaxMs = Ms(all.Total.Max);
            }
            return s;
        }

        private static AnalyticsLatencyStats Stats(AnalyticsHistogram? h, long count)
        {
            if (h == null || h.Count == 0 || count == 0) return EmptyStats();
            return new AnalyticsLatencyStats
            {
                AverageMs = Ms(h.Average),
                P50Ms = Ms(h.GetPercentile(50)),
                P95Ms = Ms(h.GetPercentile(95)),
                P99Ms = Ms(h.GetPercentile(99)),
                P999Ms = Ms(h.GetPercentile(99.9)),
                MaxMs = Ms(h.Max)
            };
        }

        private static AnalyticsLatencyStats EmptyStats()
        {
            return new AnalyticsLatencyStats();
        }

        private static List<AnalyticsHistogramBin> BuildBins(AnalyticsBucketHistogram h, double scale)
        {
            // Non-empty buckets with empty runs between them coalesced into one empty bin.
            List<AnalyticsHistogramBin> bins = new List<AnalyticsHistogramBin>();
            int first = -1;
            int last = -1;
            for (int i = 0; i < h.BucketCount; i++)
            {
                if (h.GetBucketCount(i) == 0) continue;
                if (first < 0) first = i;
                last = i;
            }
            if (first < 0) return bins;
            AnalyticsHistogramBin? emptyRun = null;
            for (int i = first; i <= last; i++)
            {
                long count = h.GetBucketCount(i);
                double lower = h.GetLowerBound(i) / scale;
                double upper = (h.GetUpperBound(i) + 1) / scale;
                if (count == 0)
                {
                    if (emptyRun == null)
                    {
                        emptyRun = new AnalyticsHistogramBin { LowerBound = Round(lower), UpperBound = Round(upper), Count = 0 };
                        bins.Add(emptyRun);
                    }
                    else
                    {
                        emptyRun.UpperBound = Round(upper);
                    }
                    continue;
                }
                emptyRun = null;
                bins.Add(new AnalyticsHistogramBin { LowerBound = Round(lower), UpperBound = Round(upper), Count = count });
            }
            while (bins.Count > 120)
            {
                List<AnalyticsHistogramBin> merged = new List<AnalyticsHistogramBin>((bins.Count + 1) / 2);
                for (int i = 0; i < bins.Count; i += 2)
                {
                    if (i + 1 >= bins.Count)
                    {
                        merged.Add(bins[i]);
                        break;
                    }
                    merged.Add(new AnalyticsHistogramBin { LowerBound = bins[i].LowerBound, UpperBound = bins[i + 1].UpperBound, Count = bins[i].Count + bins[i + 1].Count });
                }
                bins = merged;
            }
            return bins;
        }

        private static bool IsContainerGauge(AnalyticsGaugeEnum metric)
        {
            return AnalyticsContainerGauges.Contains(metric);
        }

        private static bool IsCapacityGauge(AnalyticsGaugeEnum metric)
        {
            return metric == AnalyticsGaugeEnum.DiskFreeBytes || metric == AnalyticsGaugeEnum.DiskTotalBytes || metric == AnalyticsGaugeEnum.MemoryUsedBytes
                || metric == AnalyticsGaugeEnum.MemoryLimitBytes || metric == AnalyticsGaugeEnum.DatabaseBytes;
        }

        private AnalyticsCapacityProjection Project(List<AnalyticsSampleRow> rows, AnalyticsGaugeEnum asked, Window w, DateTime now)
        {
            // Used bytes per bucket: disk total minus free (Durable, the node with the least free space), or memory
            // used against its limit (Memory), or the database size with no capacity (rate only).
            bool memory = asked == AnalyticsGaugeEnum.MemoryUsedBytes || asked == AnalyticsGaugeEnum.MemoryLimitBytes;
            bool database = asked == AnalyticsGaugeEnum.DatabaseBytes;
            SortedDictionary<DateTime, long> used = new SortedDictionary<DateTime, long>();
            long capacity = 0;
            Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (AnalyticsSampleRow r in rows)
            {
                if (r.SampleCount == 0) continue;
                if (r.Metric == AnalyticsGaugeEnum.DiskTotalBytes) totals[r.BucketUtc.Ticks + "\u001f" + r.ScopeNodeId] = r.Last;
            }
            AnalyticsGaugeEnum metric;
            if (memory) metric = AnalyticsGaugeEnum.MemoryUsedBytes;
            else if (database) metric = AnalyticsGaugeEnum.DatabaseBytes;
            else metric = AnalyticsGaugeEnum.DiskFreeBytes;
            foreach (AnalyticsSampleRow r in rows)
            {
                if (r.SampleCount == 0) continue;
                if (memory && r.Metric == AnalyticsGaugeEnum.MemoryLimitBytes && r.Last > 0) capacity = r.Last;
                if (r.Metric != metric) continue;
                long value;
                if (metric == AnalyticsGaugeEnum.DiskFreeBytes)
                {
                    long total;
                    if (!totals.TryGetValue(r.BucketUtc.Ticks + "\u001f" + r.ScopeNodeId, out total)) continue;
                    value = total - r.Last;
                    capacity = Math.Max(capacity, total);
                }
                else
                {
                    value = r.Last;
                }
                long existing;
                if (!used.TryGetValue(r.BucketUtc, out existing) || value > existing) used[r.BucketUtc] = value;
            }

            AnalyticsCapacityProjection p = new AnalyticsCapacityProjection { Metric = asked };
            if (used.Count < 2) return p;
            double n = used.Count;
            double sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            DateTime origin = w.From;
            double lastX = 0;
            double lastY = 0;
            foreach (KeyValuePair<DateTime, long> pair in used)
            {
                double x = (pair.Key - origin).TotalDays;
                double y = pair.Value;
                sx += x; sy += y; sxx += x * x; sxy += x * y; syy += y * y;
                lastX = x;
                lastY = y;
            }
            double denominator = n * sxx - sx * sx;
            if (denominator <= 0) return p;
            double slope = (n * sxy - sx * sy) / denominator;
            double intercept = (sy - slope * sx) / n;
            double ssTot = syy - sy * sy / n;
            double ssRes = 0;
            foreach (KeyValuePair<DateTime, long> pair in used)
            {
                double x = (pair.Key - origin).TotalDays;
                double e = pair.Value - (intercept + slope * x);
                ssRes += e * e;
            }
            p.GrowthBytesPerDay = Round(slope);
            p.Confidence = ssTot > 0 ? Round(Math.Clamp(1.0 - ssRes / ssTot, 0, 1)) : 0;
            if (slope > 0 && capacity > 0)
            {
                double fitted = intercept + slope * lastX;
                double days = (capacity - Math.Max(fitted, lastY)) / slope;
                if (days >= 0 && days < 36500) p.ProjectedFullUtc = now.AddDays(days);
            }
            return p;
        }

        private async Task<bool> MatchesNoContainerAsync(AnalyticsQuery q, CancellationToken token)
        {
            // True when a container filter names only containers that do not exist (the query's answer is empty). A
            // single container that does not exist is left to the caller's own "does not exist" refusal.
            if (!q.HasContainerFilter) return false;
            string? containerId = null;
            if (q.Container != null)
            {
                containerId = await ContainerIdAsync(q.Container, token).ConfigureAwait(false);
                if (containerId == null) return false;
            }
            HashSet<string>? ids = await ContainerIdsAsync(q, containerId, token).ConfigureAwait(false);
            return ids != null && ids.Count == 0;
        }

        private async Task<HashSet<string>?> ContainerIdsAsync(AnalyticsQuery q, string? singleId, CancellationToken token)
        {
            // Null: no container filter. Empty: a filter that matches no existing container.
            if (q.Containers.Count == 0)
            {
                if (singleId == null) return null;
                HashSet<string> single = new HashSet<string>(StringComparer.Ordinal);
                single.Add(singleId);
                return single;
            }
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (AnalyticsContainerRef r in await ResolveNamesAsync(q.Containers, token).ConfigureAwait(false))
            {
                if (singleId == null || String.Equals(r.Id, singleId, StringComparison.Ordinal)) ids.Add(r.Id);
            }
            return ids;
        }

        private async Task<List<AnalyticsContainerRef>> ResolveNamesAsync(IReadOnlyCollection<string> names, CancellationToken token)
        {
            if (ResolveContainers != null) return await ResolveContainers(names, token).ConfigureAwait(false);
            List<AnalyticsContainerRef> result = new List<AnalyticsContainerRef>();
            foreach (string name in names)
            {
                token.ThrowIfCancellationRequested();
                string? id = await ContainerIdAsync(name, token).ConfigureAwait(false);
                if (id != null) result.Add(new AnalyticsContainerRef { Id = id, Name = name });
            }
            return result;
        }

        private async Task<string?> ContainerIdAsync(string name, CancellationToken token)
        {
            if (ResolveContainerId == null) return name;
            return await ResolveContainerId(name, token).ConfigureAwait(false);
        }

        private async Task<string?> ContainerNameAsync(string id, CancellationToken token)
        {
            if (String.Equals(id, OtherName, StringComparison.Ordinal)) return OtherName;
            if (ResolveContainerName == null) return id;
            lock (_NameLock)
            {
                string? cached;
                if (_NameCache.TryGetValue(id, out cached)) return cached;
            }
            string? name = await ResolveContainerName(id, token).ConfigureAwait(false);
            lock (_NameLock)
            {
                if (_NameCache.Count > 10000) _NameCache.Clear();
                if (name != null) _NameCache[id] = name;
            }
            return name;
        }

        private static double Ms(double us)
        {
            return Math.Round(us / 1000.0, 3);
        }

        private static double Round(double value)
        {
            return Math.Round(value, 4);
        }

        #endregion

        #region Private-Types

        private sealed class Window
        {
            internal readonly int Tier;
            internal readonly DateTime From;
            internal readonly DateTime To;
            internal readonly int Points;
            internal bool Partial;

            internal Window(int tier, DateTime from, DateTime to, int points)
            {
                Tier = tier;
                From = from;
                To = to;
                Points = points;
            }
        }

        private sealed class Label
        {
            internal string Name = String.Empty;
            internal string? Value;
            internal AnalyticsProtocolEnum? Protocol;
            internal string? Operation;
            internal string? ContainerId;
            internal string? ContainerName;
            internal string? NodeId;
            internal AnalyticsStatusClassEnum? StatusClass;
        }

        private sealed class Group
        {
            internal readonly string Key;
            internal readonly Label Label = new Label();
            internal readonly Agg Total = new Agg();
            internal Agg?[]? Points;
            internal bool PointHistograms = true;

            internal Group(string key)
            {
                Key = key;
            }
        }

        private sealed class Collected
        {
            internal readonly Dictionary<string, Group> Groups = new Dictionary<string, Group>(StringComparer.Ordinal);
            internal bool TtfbObserved = true;
            internal bool CountsOnly = false;
            internal bool PointHistograms = false;
        }

        private sealed class Agg
        {
            internal long Count;
            internal long Success;
            internal long ClientError;
            internal long ServerError;
            internal long BytesIn;
            internal long BytesOut;
            internal long LatencyCount;
            internal AnalyticsHistogram? Ttfb;
            internal AnalyticsHistogram? Total;
            internal AnalyticsSizeHistogram? RequestSize;
            internal AnalyticsSizeHistogram? ResponseSize;
            internal int ProtocolMask;

            internal void MarkProtocol(AnalyticsProtocolEnum protocol)
            {
                ProtocolMask |= 1 << (int)protocol;
            }

            internal double ErrorRate()
            {
                return Count > 0 ? Math.Round((double)(ClientError + ServerError) / Count, 6) : 0;
            }

            internal bool BytesMeasured()
            {
                // False only when every request of the group came over MCP, whose sizes are not observable.
                int mcp = (1 << (int)AnalyticsProtocolEnum.McpHttp) | (1 << (int)AnalyticsProtocolEnum.McpTcp);
                return ProtocolMask == 0 || (ProtocolMask & ~mcp) != 0;
            }

            internal bool TotalMeasured()
            {
                // MCP total time is the handler's completion (Voltaic serializes after it), so it is not measured
                // separately from time to first byte; false only when every request of the group came over MCP.
                return BytesMeasured();
            }

            internal void Add(Agg other)
            {
                Add(other, true);
            }

            internal void Add(Agg other, bool histograms)
            {
                Count += other.Count;
                Success += other.Success;
                ClientError += other.ClientError;
                ServerError += other.ServerError;
                BytesIn += other.BytesIn;
                BytesOut += other.BytesOut;
                LatencyCount += other.LatencyCount;
                ProtocolMask |= other.ProtocolMask;
                if (!histograms) return;
                if (other.Ttfb != null) (Ttfb ??= new AnalyticsHistogram()).Merge(other.Ttfb);
                if (other.Total != null) (Total ??= new AnalyticsHistogram()).Merge(other.Total);
                if (other.RequestSize != null) (RequestSize ??= new AnalyticsSizeHistogram()).Merge(other.RequestSize);
                if (other.ResponseSize != null) (ResponseSize ??= new AnalyticsSizeHistogram()).Merge(other.ResponseSize);
            }
        }

        private struct GaugeCell
        {
            internal long Last;
            internal long Min;
            internal long Max;
            internal long Sum;
            internal int SampleCount;
            internal double Average;
        }

        private sealed class GaugeGroup
        {
            internal readonly AnalyticsGaugeEnum Metric;
            internal readonly string Dimension;
            internal readonly string? NodeId;
            internal readonly GaugeCell[] Cells;

            internal GaugeGroup(AnalyticsGaugeEnum metric, string dimension, string? nodeId, int points)
            {
                Metric = metric;
                Dimension = dimension;
                NodeId = nodeId;
                Cells = new GaugeCell[points];
            }

            internal void Add(int index, AnalyticsSampleRow row)
            {
                if (row.SampleCount == 0) return;
                // Rows folded into one cell are different dimensions or nodes of the same bucket: summed.
                GaugeCell c = Cells[index];
                double average = (double)row.Sum / row.SampleCount;
                if (c.SampleCount == 0)
                {
                    c.Last = row.Last;
                    c.Min = row.Min;
                    c.Max = row.Max;
                    c.Sum = row.Sum;
                    c.Average = average;
                    c.SampleCount = row.SampleCount;
                }
                else
                {
                    c.Last += row.Last;
                    c.Min += row.Min;
                    c.Max += row.Max;
                    c.Sum += row.Sum;
                    c.Average += average;
                    c.SampleCount = Math.Max(c.SampleCount, row.SampleCount);
                }
                Cells[index] = c;
            }
        }

        #endregion
    }
}
