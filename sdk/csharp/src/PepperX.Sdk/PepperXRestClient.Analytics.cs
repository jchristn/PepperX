namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Analytics reads (<c>/v1.0/admin/analytics</c>). See docs/ANALYTICS.md for what each view measures.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Public-Methods-Analytics

        /// <summary>
        /// Read a time series of requests, errors, latency, or throughput (<c>GET /v1.0/admin/analytics/series</c>).
        /// </summary>
        /// <param name="metric">The metric.</param>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The series response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsSeriesResponse> AnalyticsSeriesAsync(AnalyticsMetricEnum metric, AnalyticsQuery? query = null, CancellationToken token = default)
        {
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.Series, Clone(query));
            request.Metric = metric;
            return await ReadAnalyticsAsync<AnalyticsSeriesResponse>(request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read totals per group: per protocol, operation, container, node, status class, RESP command family, status code, or client (<c>GET /v1.0/admin/analytics/breakdown</c>).
        /// </summary>
        /// <param name="groupBy">How to group the rows; overrides <see cref="AnalyticsQuery.GroupBy"/>.</param>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        /// <param name="orderBy">Row order, or null for the server default.</param>
        /// <param name="limit">Most rows, or null for the server default.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The breakdown response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsBreakdownResponse> AnalyticsBreakdownAsync(AnalyticsGroupByEnum groupBy, AnalyticsQuery? query = null, AnalyticsOrderByEnum? orderBy = null, int? limit = null, CancellationToken token = default)
        {
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.Breakdown, Clone(query));
            request.Query.GroupBy = groupBy;
            request.OrderBy = orderBy;
            request.Limit = limit;
            return await ReadAnalyticsAsync<AnalyticsBreakdownResponse>(request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a latency or size distribution, at most 120 bins (<c>GET /v1.0/admin/analytics/histogram</c>).
        /// </summary>
        /// <param name="measure">The measure.</param>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The histogram response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsHistogramResponse> AnalyticsHistogramAsync(AnalyticsHistogramMeasureEnum measure, AnalyticsQuery? query = null, CancellationToken token = default)
        {
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.Histogram, Clone(query));
            request.Measure = measure;
            return await ReadAnalyticsAsync<AnalyticsHistogramResponse>(request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read sampled gauges over time (connections, multipart uploads, capacity, counts, keyspace and cache counters) (<c>GET /v1.0/admin/analytics/gauges</c>).
        /// </summary>
        /// <param name="metrics">The gauges to read; at least one.</param>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The gauges response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsGaugeResponse> AnalyticsGaugesAsync(IEnumerable<AnalyticsGaugeEnum> metrics, AnalyticsQuery? query = null, CancellationToken token = default)
        {
            if (metrics == null) throw new ArgumentNullException(nameof(metrics));
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.Gauges, Clone(query));
            request.Gauges = new List<AnalyticsGaugeEnum>(metrics);
            if (request.Gauges.Count == 0) throw new ArgumentException("Name at least one gauge.", nameof(metrics));
            return await ReadAnalyticsAsync<AnalyticsGaugeResponse>(request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the current state: connections, RESP clients, WebSocket subscriptions, multipart uploads, and capacity (<c>GET /v1.0/admin/analytics/live</c>).
        /// </summary>
        /// <param name="maxUploads">Most multipart uploads to list, 1 to 100, or null for the server default (20).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The live response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsLiveResponse> AnalyticsLiveAsync(int? maxUploads = null, CancellationToken token = default)
        {
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.Live, Clone(null));
            request.MaxUploads = maxUploads;
            return await ReadAnalyticsAsync<AnalyticsLiveResponse>(request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read recent requests over <c>Analytics.SlowRequestThresholdMs</c>, newest first (<c>GET /v1.0/admin/analytics/slow-requests</c>).
        /// </summary>
        /// <param name="limit">Most entries, or null for the server default (100).</param>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The slow requests response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsSlowRequestPage> AnalyticsSlowRequestsAsync(int? limit = null, AnalyticsQuery? query = null, CancellationToken token = default)
        {
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.SlowRequests, Clone(query));
            request.Limit = limit;
            return await ReadAnalyticsAsync<AnalyticsSlowRequestPage>(request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the most requested keys. While <c>Analytics.CaptureKeys</c> is off the response has <see cref="AnalyticsTopKeysResponse.Applicable"/> false and no keys (<c>GET /v1.0/admin/analytics/top-keys</c>).
        /// </summary>
        /// <param name="container">Only keys in this container; overrides <see cref="AnalyticsQuery.Container"/> when set.</param>
        /// <param name="limit">Most rows, or null for the server default.</param>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The top keys response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsTopKeysResponse> AnalyticsTopKeysAsync(string? container = null, int? limit = null, AnalyticsQuery? query = null, CancellationToken token = default)
        {
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.TopKeys, Clone(query));
            if (!String.IsNullOrEmpty(container)) request.Query.Container = container;
            request.Limit = limit;
            return await ReadAnalyticsAsync<AnalyticsTopKeysResponse>(request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read what analytics holds: protocols, operations, containers, nodes, tiers, stored bytes, and settings (<c>GET /v1.0/admin/analytics/catalog</c>).
        /// </summary>
        /// <param name="query">The window and filters, or null for the server's defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The catalog response.</returns>
        /// <exception cref="PepperXException">A parameter is invalid (400, naming it).</exception>
        public async Task<AnalyticsCatalog> AnalyticsCatalogAsync(AnalyticsQuery? query = null, CancellationToken token = default)
        {
            AnalyticsRequest request = new AnalyticsRequest(AnalyticsViewEnum.Catalog, Clone(query));
            return await ReadAnalyticsAsync<AnalyticsCatalog>(request, token).ConfigureAwait(false);
        }
        /// <summary>
        /// Clear stored analytics (<c>DELETE /v1.0/admin/analytics?confirm=true</c>): every tier on every node in Durable
        /// mode, this node in Memory mode. Without <paramref name="confirm"/> the server refuses with 400.
        /// </summary>
        /// <param name="confirm">Confirm the reset.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The rows deleted.</returns>
        /// <exception cref="PepperXException">Not confirmed (400).</exception>
        public async Task<AnalyticsResetResult> ResetAnalyticsAsync(bool confirm, CancellationToken token = default)
        {
            string path = Path("/v1.0/admin/analytics") + (confirm ? "?confirm=true" : String.Empty);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, path))
            {
                AnalyticsResetResult? result = await SendAsync<AnalyticsResetResult>(request, token).ConfigureAwait(false);
                return result ?? new AnalyticsResetResult();
            }
        }

        #endregion

        #region Private-Methods-Analytics

        private async Task<T> ReadAnalyticsAsync<T>(AnalyticsRequest analytics, CancellationToken token) where T : class, new()
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path(analytics.ToRestPath())))
            {
                T? result = await SendAsync<T>(request, token).ConfigureAwait(false);
                return result ?? new T();
            }
        }

        private static AnalyticsQuery Clone(AnalyticsQuery? query)
        {
            AnalyticsQuery copy = new AnalyticsQuery();
            if (query == null) return copy;
            copy.Range = query.Range;
            copy.FromUtc = query.FromUtc;
            copy.ToUtc = query.ToUtc;
            copy.BucketMinutes = query.BucketMinutes;
            copy.Protocols = new List<AnalyticsProtocolEnum>(query.Protocols);
            copy.Operations = new List<string>(query.Operations);
            copy.Container = query.Container;
            copy.Node = query.Node;
            copy.StatusClass = query.StatusClass;
            copy.GroupBy = query.GroupBy;
            copy.Top = query.Top;
            copy.Latency = query.Latency;
            copy.ExcludeBlocking = query.ExcludeBlocking;
            copy.ExcludeStatus = new List<int>(query.ExcludeStatus);
            return copy;
        }

        #endregion
    }
}
