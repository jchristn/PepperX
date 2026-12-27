namespace PepperX.Server.Analytics
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Api;
    using SyslogLogging;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.Routing;

    /// <summary>
    /// The analytics of one node (D41, M25): the recorder and operation registry the protocols record into, the
    /// store of the node's mode, the flush service, the gauge sampler loop, and the query service. Also the REST
    /// and S3 recording, done after the response is sent (Watson <c>PostRouting</c> and S3Server's
    /// <c>PostRequestHandler</c>), and the shared helpers the WebSocket and MCP handlers record through.
    /// </summary>
    public sealed class AnalyticsHost : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// Recorder.
        /// </summary>
        public AnalyticsRecorder Recorder { get; }

        /// <summary>
        /// Operation registry.
        /// </summary>
        public AnalyticsOperationRegistry Registry { get; }

        /// <summary>
        /// Store.
        /// </summary>
        public IAnalyticsStore Store { get; }

        /// <summary>
        /// Flush service.
        /// </summary>
        public AnalyticsFlushService Flush { get; }

        /// <summary>
        /// Gauge sampler.
        /// </summary>
        public AnalyticsSampler Sampler { get; }

        /// <summary>
        /// Query service.
        /// </summary>
        public AnalyticsQueryService Query { get; }

        /// <summary>
        /// Node id.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Readings of the gauge sampler; the argument is true when this node samples the cluster-scope gauges.
        /// </summary>
        public Func<bool, CancellationToken, Task<List<AnalyticsGaugeReading>>>? GaugeSource { get; set; } = null;

        /// <summary>
        /// Whether this node samples cluster-scope gauges now (Durable: the live node with the lowest id); null
        /// for always.
        /// </summary>
        public Func<CancellationToken, Task<bool>>? IsClusterSampler { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly string _Header = "[AnalyticsHost] ";
        private readonly int _MaxCachedClientNames = 256;
        private readonly ConcurrentDictionary<string, string> _ClientNames = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private readonly AnalyticsSettings _Settings;
        private readonly bool _Durable;
        private readonly LoggingModule? _Logging;
        private AnalyticsPathFilter _PathFilter;
        private CancellationTokenSource? _SamplerCts;
        private Task? _SamplerLoop;
        private readonly SemaphoreSlim _SampleGate = new SemaphoreSlim(1, 1);
        private bool _Disposed = false;
        private long _LastStoredBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="mode">Server mode.</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="store">Store of the mode.</param>
        /// <param name="resolveContainerId">Container name to id.</param>
        /// <param name="logging">Logging module.</param>
        public AnalyticsHost(PepperXSettings settings, ServerModeEnum mode, string nodeId, IAnalyticsStore store, Func<string, CancellationToken, Task<string?>>? resolveContainerId, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            _Settings = settings.Analytics;
            _Durable = mode == ServerModeEnum.Durable;
            _Logging = logging;
            NodeId = nodeId ?? String.Empty;
            Store = store ?? throw new ArgumentNullException(nameof(store));
            Recorder = new AnalyticsRecorder(_Settings);
            Registry = new AnalyticsOperationRegistry(Recorder);
            Flush = new AnalyticsFlushService(Recorder, Store, _Settings, NodeId, resolveContainerId, logging);
            Sampler = new AnalyticsSampler(Store, NodeId);
            Query = new AnalyticsQueryService(Recorder, Registry, Store, _Settings, settings.Cluster, mode, NodeId) { Flush = Flush, Sampler = Sampler, ResolveContainerId = resolveContainerId };
            _PathFilter = new AnalyticsPathFilter(_Settings.ExcludePaths);
            AnalyticsTelemetry.SetProviders(() => Recorder.SeriesCount, () => Recorder.EstimatedBytes, () => StoredBytesForTelemetry());
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the flush service (continuing this node's open buckets in Durable mode) and the sampler loop.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(CancellationToken token)
        {
            Flush.Liveness = Liveness;
            await Flush.StartAsync(_Durable, token).ConfigureAwait(false);
            _SamplerCts = new CancellationTokenSource();
            _SamplerLoop = Task.Run(() => SamplerLoopAsync(_SamplerCts.Token));
        }

        /// <summary>
        /// Stop the sampler and complete the open minute.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task StopAsync()
        {
            try { _SamplerCts?.Cancel(); } catch (ObjectDisposedException) { }
            if (_SamplerLoop != null)
            {
                try { await _SamplerLoop.ConfigureAwait(false); } catch (Exception) { }
            }
            await Flush.StopAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Apply live analytics settings (the settings API's <c>AnalyticsApplied</c>).
        /// </summary>
        /// <param name="settings">Settings.</param>
        public void ApplySettings(AnalyticsSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            Recorder.ApplySettings(settings);
            Flush.ApplySettings(settings);
            if (Store is MemoryAnalyticsStore memory) memory.SetMaxBytes(settings.MemoryMaxBytes);
            _PathFilter = new AnalyticsPathFilter(settings.ExcludePaths);
        }

        /// <summary>
        /// Take one gauge sample now.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows written.</returns>
        public async Task<int> SampleNowAsync(CancellationToken token)
        {
            if (GaugeSource == null) return 0;
            await _SampleGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                bool cluster = IsClusterSampler == null || await IsClusterSampler(token).ConfigureAwait(false);
                List<AnalyticsGaugeReading> readings = await GaugeSource(cluster, token).ConfigureAwait(false);
                return await Sampler.SampleAsync(readings, DateTime.UtcNow, token).ConfigureAwait(false);
            }
            finally
            {
                _SampleGate.Release();
            }
        }

        /// <summary>
        /// Whether a REST path is left out of analytics (<c>Analytics.ExcludePaths</c>).
        /// </summary>
        /// <param name="path">Path without query string.</param>
        /// <returns>True when excluded.</returns>
        public bool IsExcluded(string? path)
        {
            return _PathFilter.IsExcluded(path ?? String.Empty);
        }

        /// <summary>
        /// Record a REST request after its response was sent (Watson <c>PostRouting</c>). Start is the PreRouting
        /// time, first byte the moment Watson wrote the status line and headers (<c>Response.Timestamp.Start</c>
        /// once <c>ResponseStarted</c>), total the PostRouting time; bytes are <c>Request.ContentLength</c> and
        /// <c>Response.ContentLength</c>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="forwarded">Resolves the client address of a slow request behind trusted proxies
        /// (<c>Rest.TrustedProxies</c>); null uses the peer address.</param>
        public void RecordRest(HttpContextBase context, ForwardedClientResolver? forwarded = null)
        {
            if (context == null || !Recorder.Enabled) return;
            if (context.Request.Method == HttpMethod.OPTIONS) return;
            string path = context.Request.Url.RawWithoutQuery ?? "/";
            if (_PathFilter.IsExcluded(path)) return;

            long endTicks = Stopwatch.GetTimestamp();
            DateTime endUtc = DateTime.UtcNow;
            long startTicks = endTicks - ToStopwatchTicks(endUtc - context.Timestamp.Start);
            long firstTicks = context.Response.ResponseStarted
                ? endTicks - ToStopwatchTicks(endUtc - context.Response.Timestamp.Start)
                : endTicks;

            string? template = null;
            object? route = context.Route;
            if (route is ParameterRoute parameterRoute) template = parameterRoute.Path;
            else if (route is StaticRoute staticRoute) template = staticRoute.Path;
            else if (route is ContentRoute contentRoute) template = contentRoute.Path;
            AnalyticsSeriesHandle series = Registry.Rest(MethodName(context.Request.Method), template != null ? route : null, template, path);

            int status = context.Response.StatusCode;
            AnalyticsStatusClassEnum cls = AnalyticsStatusClassMapper.FromHttpStatus(status);
            long bytesIn = Math.Max(0, context.Request.ContentLength);
            long bytesOut = Math.Max(0, context.Response.ContentLength);
            Recorder.Record(series, cls, startTicks, firstTicks, endTicks, bytesIn, bytesOut);
            Recorder.RecordStatusCode(series, status);
            // A typed REST error (the Error of the JSON error body, or a headers-only HEAD 412) is an error kind, as an
            // S3 error code is (S12.5: PreconditionFailed).
            if (status >= 400 && context.Metadata is PepperX.Server.Api.Rest.RestAnalyticsMark mark) Recorder.RecordDimension(AnalyticsDimensionKindEnum.RespErrorKind, AnalyticsProtocolEnum.Rest, mark.ErrorKind);
            if (Recorder.CaptureClients) Recorder.RecordDimension(AnalyticsDimensionKindEnum.Client, AnalyticsProtocolEnum.Rest, CachedClientName(context.Request.Useragent));

            // The container is sliced out of the path and looked up without building a string (M25-17: no added
            // allocation per request); the name is built only for a sampled key or a slow request, or when it is
            // percent-encoded.
            ReadOnlySpan<char> containerSpan = ContainerSpanFromPath(path);
            bool hasContainer = !containerSpan.IsEmpty;
            string? container = null;
            if (hasContainer)
            {
                if (containerSpan.IndexOf('%') >= 0)
                {
                    container = ContainerFromPath(path);
                    hasContainer = container != null;
                    if (container != null) Recorder.RecordContainer(container, AnalyticsProtocolEnum.Rest, cls, startTicks, endTicks, bytesIn, bytesOut);
                }
                else
                {
                    Recorder.RecordContainer(Recorder.GetContainer(containerSpan, AnalyticsProtocolEnum.Rest), cls, startTicks, endTicks, bytesIn, bytesOut);
                }
            }

            byte[]? key = null;
            if (hasContainer && Recorder.CaptureKeys)
            {
                bool slow = Recorder.IsSlow(startTicks, endTicks);
                bool sample = Recorder.ShouldSampleKey();
                if (slow || sample)
                {
                    container ??= ContainerFromPath(path);
                    key = KeyFromQuery(context);
                    if (key != null && sample) Recorder.RecordKey(container, key);
                }
            }

            if (Recorder.IsSlow(startTicks, endTicks))
            {
                if (hasContainer) container ??= ContainerFromPath(path);
                Recorder.AddSlowRequest(new AnalyticsSlowRequest
                {
                    NodeId = NodeId,
                    CreatedUtc = endUtc,
                    Protocol = AnalyticsProtocolEnum.Rest,
                    Operation = series.Operation,
                    ContainerName = container,
                    ObjectKey = key,
                    StatusClass = cls,
                    StatusCode = status,
                    TtfbUs = AnalyticsRecorder.TicksToMicroseconds(firstTicks - startTicks),
                    TotalUs = AnalyticsRecorder.TicksToMicroseconds(endTicks - startTicks),
                    BytesIn = bytesIn,
                    BytesOut = bytesOut,
                    Client = (forwarded ?? ForwardedClientResolver.None).Resolve(context)
                });
            }
        }

        /// <summary>
        /// Record an S3 request after its response was sent (S3Server's <c>PostRequestHandler</c>). Timing as for
        /// REST, on the S3 listener's Watson context.
        /// </summary>
        /// <param name="http">The Watson context of the request.</param>
        /// <param name="operation">Series of the S3 operation (set by the handler wrappers), or null for a request no handler ran for.</param>
        /// <param name="requestType">S3Server's request type name, used when no handler ran.</param>
        /// <param name="bucket">Bucket, or null.</param>
        /// <param name="key">Object key, or null.</param>
        /// <param name="errorCode">S3 error code of a refused request, or null.</param>
        /// <param name="forwarded">Resolves the client address of a slow request behind trusted proxies
        /// (<c>S3.TrustedProxies</c>); null uses the peer address.</param>
        public void RecordS3(HttpContextBase http, AnalyticsSeriesHandle? operation, string requestType, string? bucket, string? key, string? errorCode, ForwardedClientResolver? forwarded = null)
        {
            if (http == null || !Recorder.Enabled) return;
            long endTicks = Stopwatch.GetTimestamp();
            DateTime endUtc = DateTime.UtcNow;
            long startTicks = endTicks - ToStopwatchTicks(endUtc - http.Timestamp.Start);
            long firstTicks = http.Response.ResponseStarted ? endTicks - ToStopwatchTicks(endUtc - http.Response.Timestamp.Start) : endTicks;
            AnalyticsSeriesHandle series = operation ?? Registry.Get(AnalyticsProtocolEnum.S3, requestType);

            int status = http.Response.StatusCode;
            AnalyticsStatusClassEnum cls = AnalyticsStatusClassMapper.FromHttpStatus(status);
            long bytesIn = Math.Max(0, http.Request.ContentLength);
            long bytesOut = Math.Max(0, http.Response.ContentLength);
            Recorder.Record(series, cls, startTicks, firstTicks, endTicks, bytesIn, bytesOut);
            Recorder.RecordStatusCode(series, status);
            if (!String.IsNullOrEmpty(errorCode)) Recorder.RecordDimension(AnalyticsDimensionKindEnum.RespErrorKind, AnalyticsProtocolEnum.S3, errorCode);
            if (Recorder.CaptureClients) Recorder.RecordDimension(AnalyticsDimensionKindEnum.Client, AnalyticsProtocolEnum.S3, CachedClientName(http.Request.Useragent));

            if (!String.IsNullOrEmpty(bucket)) Recorder.RecordContainer(bucket, AnalyticsProtocolEnum.S3, cls, startTicks, endTicks, bytesIn, bytesOut);
            bool slow = Recorder.IsSlow(startTicks, endTicks);
            byte[]? keyBytes = null;
            if (!String.IsNullOrEmpty(bucket) && !String.IsNullOrEmpty(key) && Recorder.CaptureKeys)
            {
                bool sample = Recorder.ShouldSampleKey();
                if (sample || slow)
                {
                    keyBytes = Encoding.UTF8.GetBytes(key);
                    if (sample) Recorder.RecordKey(bucket, keyBytes);
                }
            }
            if (slow)
            {
                Recorder.AddSlowRequest(new AnalyticsSlowRequest
                {
                    NodeId = NodeId,
                    CreatedUtc = endUtc,
                    Protocol = AnalyticsProtocolEnum.S3,
                    Operation = series.Operation,
                    ContainerName = String.IsNullOrEmpty(bucket) ? null : bucket,
                    ObjectKey = keyBytes,
                    StatusClass = cls,
                    StatusCode = status,
                    TtfbUs = AnalyticsRecorder.TicksToMicroseconds(firstTicks - startTicks),
                    TotalUs = AnalyticsRecorder.TicksToMicroseconds(endTicks - startTicks),
                    BytesIn = bytesIn,
                    BytesOut = bytesOut,
                    Client = (forwarded ?? ForwardedClientResolver.None).Resolve(http)
                });
            }
        }

        /// <summary>
        /// Record a WebSocket or MCP request.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation name.</param>
        /// <param name="statusCode">HTTP-style status code of the outcome.</param>
        /// <param name="startTicks">Start.</param>
        /// <param name="firstTicks">First byte (reply ready).</param>
        /// <param name="endTicks">End.</param>
        /// <param name="bytesIn">Request bytes.</param>
        /// <param name="bytesOut">Response bytes.</param>
        /// <param name="container">Container name, or null.</param>
        /// <param name="key">Object key, or null.</param>
        /// <param name="client">Client address, or null.</param>
        public void RecordRequest(AnalyticsProtocolEnum protocol, string operation, int statusCode, long startTicks, long firstTicks, long endTicks, long bytesIn, long bytesOut, string? container, string? key, string? client)
        {
            if (!Recorder.Enabled) return;
            AnalyticsSeriesHandle series = Registry.Get(protocol, operation);
            AnalyticsStatusClassEnum cls = AnalyticsStatusClassMapper.FromHttpStatus(statusCode);
            Recorder.Record(series, cls, startTicks, firstTicks, endTicks, bytesIn, bytesOut);
            Recorder.RecordStatusCode(series, statusCode);
            if (!String.IsNullOrEmpty(container)) Recorder.RecordContainer(container, protocol, cls, startTicks, endTicks, bytesIn, bytesOut);
            bool slow = Recorder.IsSlow(startTicks, endTicks);
            byte[]? keyBytes = null;
            if (!String.IsNullOrEmpty(container) && !String.IsNullOrEmpty(key) && Recorder.CaptureKeys)
            {
                bool sample = Recorder.ShouldSampleKey();
                if (sample || slow)
                {
                    keyBytes = RedisKeyCodec.Encode(key);
                    if (sample) Recorder.RecordKey(container, keyBytes);
                }
            }
            if (slow)
            {
                Recorder.AddSlowRequest(new AnalyticsSlowRequest
                {
                    NodeId = NodeId,
                    CreatedUtc = DateTime.UtcNow,
                    Protocol = protocol,
                    Operation = series.Operation,
                    ContainerName = String.IsNullOrEmpty(container) ? null : container,
                    ObjectKey = keyBytes,
                    StatusClass = cls,
                    StatusCode = statusCode,
                    TtfbUs = AnalyticsRecorder.TicksToMicroseconds(firstTicks - startTicks),
                    TotalUs = AnalyticsRecorder.TicksToMicroseconds(endTicks - startTicks),
                    BytesIn = bytesIn,
                    BytesOut = bytesOut,
                    Client = client
                });
            }
        }

        /// <summary>
        /// Delete per-tier rows and slow requests past retention (the janitor's analytics maintenance).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task PruneAsync(CancellationToken token)
        {
            long deleted = await Flush.PruneAsync(DateTime.UtcNow, token).ConfigureAwait(false);
            PepperXTelemetry.AddJanitorItems("analytics", deleted);
        }

        /// <summary>
        /// Release resources.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try { _SamplerCts?.Cancel(); } catch (ObjectDisposedException) { }
            _SamplerCts?.Dispose();
            Flush.Dispose();
            _SampleGate.Dispose();
            AnalyticsTelemetry.SetProviders(null, null, null);
        }

        /// <summary>
        /// Container name of a REST path (<c>/v1.0/containers/{name}/...</c>), or null.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <returns>Container name, or null.</returns>
        public static string? ContainerFromPath(string path)
        {
            if (String.IsNullOrEmpty(path)) return null;
            const string marker = "/containers/";
            int index = path.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0) return null;
            int start = index + marker.Length;
            int end = path.IndexOf('/', start);
            string name = end < 0 ? path.Substring(start) : path.Substring(start, end - start);
            if (name.Length == 0) return null;
            return Uri.UnescapeDataString(name);
        }

        /// <summary>
        /// The container segment of a REST path (<c>/v1.0/containers/{name}/...</c>) as characters, still
        /// percent-encoded, or empty.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <returns>Container segment, or empty.</returns>
        public static ReadOnlySpan<char> ContainerSpanFromPath(string path)
        {
            if (String.IsNullOrEmpty(path)) return ReadOnlySpan<char>.Empty;
            const string marker = "/containers/";
            int index = path.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0) return ReadOnlySpan<char>.Empty;
            int start = index + marker.Length;
            int end = path.IndexOf('/', start);
            return end < 0 ? path.AsSpan(start) : path.AsSpan(start, end - start);
        }

        /// <summary>
        /// <see cref="ClientName"/>, cached by User-Agent string so a repeated User-Agent allocates nothing. The
        /// cache holds at most 256 User-Agents; past that, names are computed per request.
        /// </summary>
        /// <param name="userAgent">User-Agent.</param>
        /// <returns>Client name.</returns>
        public string CachedClientName(string? userAgent)
        {
            if (String.IsNullOrWhiteSpace(userAgent)) return "unknown";
            string? name;
            if (_ClientNames.TryGetValue(userAgent, out name)) return name;
            name = ClientName(userAgent);
            if (_ClientNames.Count < _MaxCachedClientNames) _ClientNames.TryAdd(userAgent, name);
            return name;
        }

        /// <summary>
        /// The name of an HTTP method without boxing it: <c>Enum.ToString</c> boxes the value (24 B per request).
        /// </summary>
        /// <param name="method">Method.</param>
        /// <returns>Upper-case method name.</returns>
        public static string MethodName(HttpMethod method)
        {
            switch (method)
            {
                case HttpMethod.GET: return "GET";
                case HttpMethod.HEAD: return "HEAD";
                case HttpMethod.PUT: return "PUT";
                case HttpMethod.POST: return "POST";
                case HttpMethod.DELETE: return "DELETE";
                case HttpMethod.PATCH: return "PATCH";
                case HttpMethod.CONNECT: return "CONNECT";
                case HttpMethod.OPTIONS: return "OPTIONS";
                case HttpMethod.TRACE: return "TRACE";
                default: return method.ToString();
            }
        }

        /// <summary>
        /// The product name of a User-Agent (<c>curl/8.4</c> gives <c>curl</c>), or <c>unknown</c>.
        /// </summary>
        /// <param name="userAgent">User-Agent.</param>
        /// <returns>Client name.</returns>
        public static string ClientName(string? userAgent)
        {
            if (String.IsNullOrWhiteSpace(userAgent)) return "unknown";
            int end = 0;
            while (end < userAgent.Length && userAgent[end] != '/' && userAgent[end] != ' ' && userAgent[end] != '(') end++;
            if (end == 0) return "unknown";
            return end > 64 ? userAgent.Substring(0, 64) : userAgent.Substring(0, end);
        }

        #endregion

        #region Private-Methods

        private long StoredBytesForTelemetry()
        {
            if (Store is MemoryAnalyticsStore memory) return memory.UsedBytes;
            return Interlocked.Read(ref _LastStoredBytes);
        }

        private static long ToStopwatchTicks(TimeSpan span)
        {
            if (span <= TimeSpan.Zero) return 0;
            return (long)(span.Ticks * ((double)Stopwatch.Frequency / TimeSpan.TicksPerSecond));
        }

        private static byte[]? KeyFromQuery(HttpContextBase context)
        {
            string? keyBase64 = context.Request.Query.Elements["keyBase64"];
            if (!String.IsNullOrEmpty(keyBase64))
            {
                try
                {
                    return Convert.FromBase64String(keyBase64);
                }
                catch (FormatException)
                {
                    return null;
                }
            }
            string? key = context.Request.Query.Elements["key"];
            if (String.IsNullOrEmpty(key)) return null;
            return Encoding.UTF8.GetBytes(key);
        }

        private async Task SamplerLoopAsync(CancellationToken token)
        {
            // First sample soon after start, then every SampleIntervalSeconds aligned to the interval.
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            using LivenessHandle? live = Liveness?.Register("analytics.sampler", "Samples the gauges that the analytics keep.", TimeSpan.FromSeconds(Math.Max(10, _Settings.SampleIntervalSeconds)));
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await SampleNowAsync(token).ConfigureAwait(false);
                    if (_Durable) Interlocked.Exchange(ref _LastStoredBytes, await Store.SizeBytesAsync(token).ConfigureAwait(false));
                    live?.Tick();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "gauge sample failed: " + ex.Message);
                }
                try
                {
                    int interval = Math.Max(10, _Settings.SampleIntervalSeconds);
                    if (live != null) live.ExpectedInterval = TimeSpan.FromSeconds(interval);
                    DateTime now = DateTime.UtcNow;
                    long intervalTicks = interval * TimeSpan.TicksPerSecond;
                    DateTime next = new DateTime(now.Ticks - (now.Ticks % intervalTicks) + intervalTicks, DateTimeKind.Utc);
                    await Task.Delay(next - now, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        #endregion
    }
}
