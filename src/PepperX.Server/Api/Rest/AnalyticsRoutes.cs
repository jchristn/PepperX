namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Enums;
    using PepperX.Server.Analytics;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// REST routes of analytics (M25.6), all under <c>/v1.0/admin/analytics</c>, tag <b>Analytics</b>.
    /// </summary>
    public sealed class AnalyticsRoutes
    {
        #region Private-Members

        private const string Tag = AnalyticsOpenApi.Tag;
        private readonly AnalyticsHost _Analytics;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="analytics">Analytics host.</param>
        public AnalyticsRoutes(AnalyticsHost analytics)
        {
            _Analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        public void Register(Webserver server)
        {
            ArgumentNullException.ThrowIfNull(server);

            server.Get("/v1.0/admin/analytics/series", request => ViewAsync(request, AnalyticsViewEnum.Series), openApi => Window(openApi)
                .WithDescription("Requests, errors, latency, or throughput over time: one point per bucket of the window (empty buckets are zeros, the last point is Open while its bucket fills), grouped by groupBy with the groups past top merged into (other). Totals summarize the whole window.")
                .WithParameter(OpenApiParameterMetadata.Query("metric", "requests (default), errors, latency, or throughput", false))
                .WithParameter(OpenApiParameterMetadata.Query("latency", "total (default) or ttfb, for metric=latency", false))
                .WithParameter(OpenApiParameterMetadata.Query("groupBy", "none (default), protocol, operation, container, node, statusClass, commandFamily, statusCode, client, errorKind, or scriptCommand", false))
                .WithParameter(OpenApiParameterMetadata.Query("top", "Groups shown, 1 to 50 (default 8); the rest merge into (other)", false))
                .WithParameter(OpenApiParameterMetadata.Query("excludeBlocking", "Leave blocking RESP commands out of latency percentiles (default true)", false))
                .WithParameter(OpenApiParameterMetadata.Query("excludeStatus", "Status codes of 400 and up left out before aggregation, comma-separated (for example 404)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Series", "AnalyticsSeriesResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("A parameter is invalid, range and fromUtc/toUtc were both given, or the window holds more than 1,000 buckets (BadRequest)")));

            server.Get("/v1.0/admin/analytics/breakdown", request => ViewAsync(request, AnalyticsViewEnum.Breakdown), openApi => Window(openApi)
                .WithDescription("One row per group over the window: counts, share percent (0 to 100), error rate (0 to 1), bytes, request and response sizes, and time to first byte and total time percentiles. groupBy statusCode, client, and errorKind rows carry Value and counts only.")
                .WithParameter(OpenApiParameterMetadata.Query("groupBy", "operation (default), protocol, container, node, statusClass, commandFamily, statusCode, client, errorKind, or scriptCommand", false))
                .WithParameter(OpenApiParameterMetadata.Query("orderBy", "count (default), errors, errorRate, p99, or bytes", false))
                .WithParameter(OpenApiParameterMetadata.Query("limit", "Rows, 1 to 1000 (default 50)", false))
                .WithParameter(OpenApiParameterMetadata.Query("excludeBlocking", "Leave blocking RESP commands out of latency percentiles (default true)", false))
                .WithParameter(OpenApiParameterMetadata.Query("excludeStatus", "Status codes of 400 and up left out, comma-separated", false))
                .WithResponse(200, DataTypeOpenApi.Json("Breakdown", "AnalyticsBreakdownResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("A parameter is invalid (BadRequest)")));

            server.Get("/v1.0/admin/analytics/histogram", request => ViewAsync(request, AnalyticsViewEnum.Histogram), openApi => Window(openApi)
                .WithDescription("Distribution of a measure over the window, adjacent empty bins coalesced, at most 120 bins. Latency in milliseconds, sizes in bytes.")
                .WithParameter(OpenApiParameterMetadata.Query("measure", "total (default), ttfb, requestBytes, or responseBytes", false))
                .WithParameter(OpenApiParameterMetadata.Query("excludeBlocking", "Leave blocking RESP commands out (default true)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Histogram", "AnalyticsHistogramResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("A parameter is invalid (BadRequest)")));

            server.Get("/v1.0/admin/analytics/gauges", request => ViewAsync(request, AnalyticsViewEnum.Gauges), openApi => openApi
                .WithTag(Tag)
                .WithDescription("Sampled gauges (connections, multipart uploads, capacity, container and object counts, keyspace and cache counters) folded per bucket as last, min, max, sum, average, and sample count; SampleCount 0 is a gap. Capacity gauges add a growth Projection. Only the container, containers, and node filters apply; container filters restrict the per-container gauges and leave node and cluster gauges as they are.")
                .WithParameter(OpenApiParameterMetadata.Query("metric", "Gauge names, comma-separated, case-insensitive (Connections, ConnectionsPeak, MultipartUploadsActive, ContainerBytes, DiskFreeBytes, ...)", true))
                .WithParameter(OpenApiParameterMetadata.Query("groupBy", "none (default), protocol, container, node, or valueType", false))
                .WithParameter(OpenApiParameterMetadata.Query("range", "hour, day (default), week, or month", false))
                .WithParameter(OpenApiParameterMetadata.Query("fromUtc", "Window start (ISO 8601), instead of range", false))
                .WithParameter(OpenApiParameterMetadata.Query("toUtc", "Window end (ISO 8601)", false))
                .WithParameter(OpenApiParameterMetadata.Query("bucketMinutes", "1, 15, 60, or 360", false))
                .WithParameter(OpenApiParameterMetadata.Query("container", "Container name", false))
                .WithParameter(OpenApiParameterMetadata.Query("containers", "Container names, comma-separated, at most 1000: only these containers (names that match no container are skipped)", false))
                .WithParameter(OpenApiParameterMetadata.Query("node", "Node id", false))
                .WithResponse(200, DataTypeOpenApi.Json("Gauges", "AnalyticsGaugeResponse"))
                .WithResponse(400, DataTypeOpenApi.Error("metric is missing or unknown, or protocol or operation was given (BadRequest)")));

            server.Get("/v1.0/admin/analytics/live", request => ViewAsync(request, AnalyticsViewEnum.Live), openApi => openApi
                .WithTag(Tag)
                .WithDescription("Values read now rather than from rollups: connections per protocol and node with the peak of the last hour, WebSocket subscriptions, RESP clients by library, open multipart uploads, and capacity. Mode-specific fields are null in the other mode.")
                .WithParameter(OpenApiParameterMetadata.Query("maxUploads", "Uploads listed, 1 to 100 (default 20)", false))
                .WithParameter(OpenApiParameterMetadata.Query("containers", "Container names, comma-separated, at most 1000: list only these containers' multipart uploads", false))
                .WithResponse(200, DataTypeOpenApi.Json("Live values", "AnalyticsLiveResponse")));

            server.Get("/v1.0/admin/analytics/slow-requests", request => ViewAsync(request, AnalyticsViewEnum.SlowRequests), openApi => Window(openApi)
                .WithDescription("Requests slower than Analytics.SlowRequestThresholdMs, newest first. Keys appear only with Analytics.CaptureKeys, as Key, with KeyBase64 when the key is not valid UTF-8.")
                .WithParameter(OpenApiParameterMetadata.Query("limit", "Entries, 1 to 1000 (default 100)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Slow requests", "AnalyticsSlowRequestPage")));

            server.Get("/v1.0/admin/analytics/top-keys", request => ViewAsync(request, AnalyticsViewEnum.TopKeys), openApi => Window(openApi)
                .WithDescription("Most accessed keys per container over the window, sampled one in Analytics.KeySampleRate and scaled back up, with the most each estimate can overcount. Applicable is false while Analytics.CaptureKeys is off.")
                .WithParameter(OpenApiParameterMetadata.Query("limit", "Keys, 1 to 1000 (default 20)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Top keys", "AnalyticsTopKeysResponse")));

            server.Get("/v1.0/admin/analytics/catalog", request => ViewAsync(request, AnalyticsViewEnum.Catalog), openApi => openApi
                .WithTag(Tag)
                .WithDescription("What the filters can offer: protocols, the operations seen in the window, containers, nodes, tiers with retention and oldest bucket, stored bytes, the series count, and the analytics settings.")
                .WithParameter(OpenApiParameterMetadata.Query("range", "hour, day (default), week, or month", false))
                .WithParameter(OpenApiParameterMetadata.Query("node", "Node id", false))
                .WithParameter(OpenApiParameterMetadata.Query("containers", "Container names, comma-separated, at most 1000: list only these containers", false))
                .WithResponse(200, DataTypeOpenApi.Json("Catalog", "AnalyticsCatalog")));

            server.Delete("/v1.0/admin/analytics", ResetAsync, openApi => openApi
                .WithTag(Tag)
                .WithDescription("Delete every analytics row: every node's rows in Durable mode, this node's in Memory mode. The minute in progress is discarded too. Requires confirm=true.")
                .WithParameter(OpenApiParameterMetadata.Query("confirm", "Must be true", true))
                .WithResponse(200, DataTypeOpenApi.Json("Rows deleted", "AnalyticsResetResult"))
                .WithResponse(400, DataTypeOpenApi.Error("confirm=true is missing (BadRequest)")));
        }

        #endregion

        #region Private-Methods

        private static OpenApiRouteMetadata Window(OpenApiRouteMetadata openApi)
        {
            return openApi
                .WithTag(Tag)
                .WithParameter(OpenApiParameterMetadata.Query("range", "hour (1-minute buckets), day (15-minute, default), week (hour), or month (6-hour)", false))
                .WithParameter(OpenApiParameterMetadata.Query("fromUtc", "Window start (ISO 8601), instead of range", false))
                .WithParameter(OpenApiParameterMetadata.Query("toUtc", "Window end (ISO 8601); defaults to now", false))
                .WithParameter(OpenApiParameterMetadata.Query("bucketMinutes", "Bucket width override: 1, 15, 60, or 360", false))
                .WithParameter(OpenApiParameterMetadata.Query("protocol", "Rest, S3, Resp, Websocket, McpHttp, McpTcp, Nfs, Smb; comma-separated", false))
                .WithParameter(OpenApiParameterMetadata.Query("operation", "Operation names, comma-separated (case-insensitive)", false))
                .WithParameter(OpenApiParameterMetadata.Query("container", "Container name", false))
                .WithParameter(OpenApiParameterMetadata.Query("containers", "Container names, comma-separated, at most 1000: only these containers (names that match no container are skipped)", false))
                .WithParameter(OpenApiParameterMetadata.Query("node", "Node id", false))
                .WithParameter(OpenApiParameterMetadata.Query("statusClass", "Success, ClientError, or ServerError", false));
        }

        private Task<object> ViewAsync(ApiRequest request, AnalyticsViewEnum view)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                AnalyticsQuery query = AnalyticsQuery.Parse(view, name => RouteHelpers.OptionalQuery(request, name));
                return await _Analytics.Query.QueryAsync(query, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ResetAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string? confirm = RouteHelpers.OptionalQuery(request, "confirm");
                if (!String.Equals(confirm, "true", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("Pass confirm=true to delete every analytics row.");
                }
                return await _Analytics.Query.ResetAsync(request.CancellationToken).ConfigureAwait(false);
            });
        }

        #endregion
    }
}
