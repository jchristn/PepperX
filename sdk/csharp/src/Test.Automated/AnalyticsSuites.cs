namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Analytics (M25) tests. <c>SdkAnalyticsUnit</c> needs no node: it checks request building and response parsing
    /// against the contract fixtures in <c>sdk/fixtures/analytics</c>, through a fake HTTP handler and an in-process
    /// WebSocket server. <c>SdkAnalytics</c> runs against the node at <c>PEPPERX_URL</c> and skips until that node
    /// answers <c>GET /v1.0/admin/analytics/catalog</c>; run it once against a Durable node and once against a Memory
    /// node (T-SDK-CS-61 to 72).
    /// </summary>
    public static class AnalyticsSuites
    {
        #region Private-Members

        private static bool? _Supported;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Unit tests that need no node.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            const string S = "SdkAnalyticsUnit";
            return new TestSuiteDescriptor(S, "SDK: analytics models and request building (no node)", new List<TestCaseDescriptor>
            {
                Unit(S, "QueryStrings", "Each view renders its REST path and query string from the contract", () =>
                {
                    AnalyticsQuery day = new AnalyticsQuery(AnalyticsRangeEnum.Day);
                    day.Protocols.Add(AnalyticsProtocolEnum.Resp);
                    day.Protocols.Add(AnalyticsProtocolEnum.McpHttp);
                    day.Operations.Add("GET");
                    day.Operations.Add("CONFIG|GET");
                    day.GroupBy = AnalyticsGroupByEnum.CommandFamily;
                    day.Top = 5;
                    day.Latency = AnalyticsLatencyMeasureEnum.Ttfb;
                    day.ExcludeBlocking = false;
                    day.StatusClass = AnalyticsStatusClassEnum.ClientError;
                    AnalyticsRequest series = new AnalyticsRequest(AnalyticsViewEnum.Series, day) { Metric = AnalyticsMetricEnum.Latency };
                    SdkSuites.AssertEqual(
                        "/v1.0/admin/analytics/series?metric=latency&range=day&protocol=Resp,McpHttp&operation=GET,CONFIG%7CGET&statusClass=ClientError&groupBy=commandFamily&top=5&latency=ttfb&excludeBlocking=false",
                        series.ToRestPath(), "series path");

                    AnalyticsQuery window = new AnalyticsQuery(new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 6, 11, 0, 0, DateTimeKind.Utc));
                    window.BucketMinutes = 15;
                    window.Container = "my cache";
                    window.Node = "node-a";
                    SdkSuites.AssertEqual(
                        "/v1.0/admin/analytics/catalog?fromUtc=2026-12-06T10%3A00%3A00.0000000Z&toUtc=2026-12-06T11%3A00%3A00.0000000Z&bucketMinutes=15&container=my%20cache&node=node-a",
                        new AnalyticsRequest(AnalyticsViewEnum.Catalog, window).ToRestPath(), "custom window");

                    AnalyticsRequest breakdown = new AnalyticsRequest(AnalyticsViewEnum.Breakdown) { OrderBy = AnalyticsOrderByEnum.ErrorRate, Limit = 50 };
                    breakdown.Query.GroupBy = AnalyticsGroupByEnum.StatusCode;
                    SdkSuites.AssertEqual("/v1.0/admin/analytics/breakdown?groupBy=statusCode&orderBy=errorRate&limit=50", breakdown.ToRestPath(), "breakdown");
                    SdkSuites.AssertEqual("/v1.0/admin/analytics/breakdown?orderBy=p99", new AnalyticsRequest(AnalyticsViewEnum.Breakdown) { OrderBy = AnalyticsOrderByEnum.P99 }.ToRestPath(), "p99 order");
                    SdkSuites.AssertEqual("/v1.0/admin/analytics/histogram?measure=requestBytes", new AnalyticsRequest(AnalyticsViewEnum.Histogram) { Measure = AnalyticsHistogramMeasureEnum.RequestBytes }.ToRestPath(), "histogram");

                    AnalyticsRequest gauges = new AnalyticsRequest(AnalyticsViewEnum.Gauges, new AnalyticsQuery(AnalyticsRangeEnum.Month) { GroupBy = AnalyticsGroupByEnum.ValueType });
                    gauges.Gauges.Add(AnalyticsGaugeEnum.DiskFreeBytes);
                    gauges.Gauges.Add(AnalyticsGaugeEnum.KeysByType);
                    SdkSuites.AssertEqual("/v1.0/admin/analytics/gauges?metric=DiskFreeBytes,KeysByType&range=month&groupBy=valueType", gauges.ToRestPath(), "gauges");
                    SdkSuites.AssertEqual("/v1.0/admin/analytics/live?maxUploads=10", new AnalyticsRequest(AnalyticsViewEnum.Live) { MaxUploads = 10 }.ToRestPath(), "live");
                    SdkSuites.AssertEqual("/v1.0/admin/analytics/slow-requests?limit=100", new AnalyticsRequest(AnalyticsViewEnum.SlowRequests) { Limit = 100 }.ToRestPath(), "slow");
                    SdkSuites.AssertEqual("/v1.0/admin/analytics/top-keys", new AnalyticsRequest(AnalyticsViewEnum.TopKeys).ToRestPath(), "top keys without parameters");
                    return Task.CompletedTask;
                }),

                Unit(S, "WebsocketBody", "The Analytics operation body carries View and the REST parameters in PascalCase", () =>
                {
                    AnalyticsQuery query = new AnalyticsQuery(AnalyticsRangeEnum.Hour) { Top = 3, ExcludeBlocking = true, GroupBy = AnalyticsGroupByEnum.Protocol };
                    query.Protocols.Add(AnalyticsProtocolEnum.Rest);
                    Dictionary<string, object> body = new AnalyticsRequest(AnalyticsViewEnum.Series, query) { Metric = AnalyticsMetricEnum.Requests }.ToWebsocketBody();
                    SdkSuites.AssertEqual("Series", (string)body["View"], "view");
                    SdkSuites.AssertEqual("requests", (string)body["Metric"], "metric");
                    SdkSuites.AssertEqual("hour", (string)body["Range"], "range");
                    SdkSuites.AssertEqual("Rest", (string)body["Protocol"], "protocol");
                    SdkSuites.AssertEqual("protocol", (string)body["GroupBy"], "group by");
                    SdkSuites.AssertEqual(3, (int)body["Top"], "top is a number");
                    SdkSuites.AssertEqual(true, (bool)body["ExcludeBlocking"], "exclude blocking is a boolean");
                    SdkSuites.Assert(!body.ContainsKey("FromUtc"), "unset fields are absent");
                    return Task.CompletedTask;
                }),

                Unit(S, "RestRoutes", "Every REST read and the reset hit their routes and parse the fixtures", async () =>
                {
                    FixtureHandler handler = new FixtureHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        AnalyticsQuery hour = new AnalyticsQuery(AnalyticsRangeEnum.Hour) { GroupBy = AnalyticsGroupByEnum.Protocol };
                        AnalyticsSeriesResponse series = await client.AnalyticsSeriesAsync(AnalyticsMetricEnum.Requests, hour);
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/series?metric=requests&range=hour&groupBy=protocol", handler.Last, "series request");
                        SdkSuites.AssertEqual(3, series.Series.Count, "series count");

                        AnalyticsBreakdownResponse breakdown = await client.AnalyticsBreakdownAsync(AnalyticsGroupByEnum.Operation, hour, AnalyticsOrderByEnum.Count, 20);
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/breakdown?range=hour&groupBy=operation&orderBy=count&limit=20", handler.Last, "breakdown request");
                        SdkSuites.AssertEqual(AnalyticsGroupByEnum.Protocol, hour.GroupBy, "group by not overwritten on the caller's query");
                        SdkSuites.AssertEqual("GET", breakdown.Rows[0].Operation, "breakdown row");

                        AnalyticsHistogramResponse histogram = await client.AnalyticsHistogramAsync(AnalyticsHistogramMeasureEnum.Total);
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/histogram?measure=total", handler.Last, "histogram request");
                        SdkSuites.AssertEqual(1003L, histogram.Count, "histogram count");

                        AnalyticsGaugeResponse gauges = await client.AnalyticsGaugesAsync(new[] { AnalyticsGaugeEnum.Connections, AnalyticsGaugeEnum.DatabaseBytes }, new AnalyticsQuery(AnalyticsRangeEnum.Month));
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/gauges?metric=Connections,DatabaseBytes&range=month", handler.Last, "gauges request");
                        SdkSuites.AssertEqual(2, gauges.Series.Count, "gauge series");

                        AnalyticsLiveResponse live = await client.AnalyticsLiveAsync(5);
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/live?maxUploads=5", handler.Last, "live request");
                        SdkSuites.AssertEqual(2L, live.MultipartUploadCount, "upload count");

                        AnalyticsSlowRequestPage slow = await client.AnalyticsSlowRequestsAsync(100);
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/slow-requests?limit=100", handler.Last, "slow request");
                        SdkSuites.AssertEqual(2, slow.Entries.Count, "slow entries");

                        AnalyticsTopKeysResponse top = await client.AnalyticsTopKeysAsync("cache", 20);
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/top-keys?container=cache&limit=20", handler.Last, "top keys request");
                        SdkSuites.AssertEqual(3, top.Keys.Count, "top keys");

                        AnalyticsCatalog catalog = await client.AnalyticsCatalogAsync();
                        SdkSuites.AssertEqual("GET http://test/v1.0/admin/analytics/catalog", handler.Last, "catalog request");
                        SdkSuites.Assert(catalog.Enabled, "catalog enabled");

                        AnalyticsResetResult reset = await client.ResetAnalyticsAsync(true);
                        SdkSuites.AssertEqual("DELETE http://test/v1.0/admin/analytics?confirm=true", handler.Last, "reset request");
                        SdkSuites.AssertEqual(4821L, reset.DeletedRows, "deleted rows");

                        try
                        {
                            await client.ResetAnalyticsAsync(false);
                            throw new Exception("Assertion failed: reset without confirmation did not raise");
                        }
                        catch (PepperXException ex)
                        {
                            SdkSuites.AssertEqual("DELETE http://test/v1.0/admin/analytics", handler.Last, "unconfirmed reset request");
                            SdkSuites.AssertEqual(400, ex.StatusCode, "unconfirmed reset is 400");
                        }

                        try
                        {
                            await client.AnalyticsSeriesAsync(AnalyticsMetricEnum.Requests, new AnalyticsQuery(AnalyticsRangeEnum.Day) { FromUtc = DateTime.UtcNow.AddHours(-1), ToUtc = DateTime.UtcNow });
                            throw new Exception("Assertion failed: range with a window did not raise");
                        }
                        catch (PepperXException ex)
                        {
                            SdkSuites.AssertEqual(400, ex.StatusCode, "range with a window is 400");
                            SdkSuites.AssertEqual(ApiErrorEnum.BadRequest, ex.ErrorType, "bad request");
                        }
                    }
                }),

                Unit(S, "SeriesModels", "Series, points, open buckets, empty buckets, and summaries parse from the fixtures", () =>
                {
                    AnalyticsSeriesResponse series = Fixture<AnalyticsSeriesResponse>("series-requests.json");
                    SdkSuites.AssertEqual("Durable", series.Mode, "mode");
                    SdkSuites.AssertEqual(AnalyticsMetricEnum.Requests, series.Metric, "metric");
                    SdkSuites.AssertEqual(AnalyticsLatencyMeasureEnum.Total, series.Latency, "latency measure");
                    SdkSuites.AssertEqual(AnalyticsResolutionEnum.Minute, series.Resolution, "resolution");
                    SdkSuites.AssertEqual(1, series.BucketMinutes, "bucket minutes");
                    SdkSuites.AssertEqual(new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc), series.FromUtc!.Value.ToUniversalTime(), "from");
                    SdkSuites.Assert(!series.Partial, "not partial");
                    SdkSuites.AssertEqual(2, series.Nodes.Count, "nodes");
                    SdkSuites.Assert(series.Nodes[0].IsAlive && series.Nodes[0].LastFlushUtc.HasValue, "node status");
                    SdkSuites.AssertEqual(12345L, series.Totals.Count, "total count");
                    SdkSuites.AssertEqual(41.5, series.Totals.PeakRequestsPerSecond, "peak");
                    SdkSuites.AssertEqual(2.4, series.Totals.TtfbP99Ms, "ttfb p99");
                    SdkSuites.AssertEqual(48.2, series.Totals.TotalMaxMs, "total max");
                    AnalyticsSeries resp = series.Series[0];
                    SdkSuites.AssertEqual(AnalyticsProtocolEnum.Resp, resp.Protocol, "protocol");
                    SdkSuites.Assert(resp.Operation == null && resp.StatusClass == null, "ungrouped fields are null");
                    SdkSuites.AssertEqual(2400L, resp.Points[0].Count, "point count");
                    SdkSuites.AssertEqual(10L, resp.Points[0].ClientErrorCount, "client errors");
                    SdkSuites.Assert(!resp.Points[0].Open && resp.Points[1].Open, "last point open");
                    SdkSuites.Assert(resp.Points[0].P99Ms == null, "no latency fields outside metric=latency");
                    SdkSuites.AssertEqual("(other)", series.Series[2].Name, "other group");
                    SdkSuites.Assert(series.Series[2].Protocol == null, "other has no protocol");

                    AnalyticsSeriesResponse latency = Fixture<AnalyticsSeriesResponse>("series-latency.json");
                    SdkSuites.AssertEqual(AnalyticsResolutionEnum.QuarterHour, latency.Resolution, "quarter hour");
                    SdkSuites.AssertEqual(AnalyticsLatencyMeasureEnum.Ttfb, latency.Latency, "ttfb");
                    SdkSuites.AssertEqual(2.4, latency.Series[0].Points[0].P99Ms, "p99");
                    SdkSuites.AssertEqual(9.8, latency.Series[0].Points[0].P999Ms, "p99.9");
                    SdkSuites.Assert(latency.Series[0].Points[1].AverageMs == null && latency.Series[0].Points[1].MaxMs == null, "empty bucket latency is null");
                    return Task.CompletedTask;
                }),

                Unit(S, "BreakdownHistogramGauges", "Breakdown rows, status-code rows, histogram bins, gauge gaps, and projections parse", () =>
                {
                    AnalyticsBreakdownResponse breakdown = Fixture<AnalyticsBreakdownResponse>("breakdown-operation.json");
                    AnalyticsBreakdownRow get = breakdown.Rows[0];
                    SdkSuites.AssertEqual(AnalyticsProtocolEnum.Resp, get.Protocol, "protocol");
                    SdkSuites.AssertEqual(64.8, get.SharePercent, "share");
                    SdkSuites.AssertEqual(16L, get.RequestBytesP95, "request p95");
                    SdkSuites.AssertEqual(0.9, get.Ttfb!.P99Ms, "ttfb p99");
                    SdkSuites.AssertEqual(9.0, get.Total!.MaxMs, "total max");
                    SdkSuites.Assert(get.TotalMeasured && get.BytesMeasured, "measured");
                    AnalyticsBreakdownRow mcp = breakdown.Rows[1];
                    SdkSuites.AssertEqual(AnalyticsProtocolEnum.McpHttp, mcp.Protocol, "mcp");
                    SdkSuites.Assert(!mcp.TotalMeasured && !mcp.BytesMeasured, "mcp not measured");

                    AnalyticsBreakdownResponse codes = Fixture<AnalyticsBreakdownResponse>("breakdown-status-code.json");
                    SdkSuites.AssertEqual("404", codes.Rows[0].Value, "status code value");
                    SdkSuites.AssertEqual(42L, codes.Rows[0].Count, "status code count");
                    SdkSuites.Assert(codes.Rows[0].Ttfb == null && codes.Rows[0].Protocol == null, "value rows carry only Value and Count");
                    SdkSuites.Assert(codes.Rows.Exists(r => r.Value == "412") && codes.Rows.Exists(r => r.Value == "304"), "conditional request status codes 412 and 304");

                    AnalyticsBreakdownResponse kinds = Fixture<AnalyticsBreakdownResponse>("breakdown-error-kind.json");
                    SdkSuites.AssertEqual(3, kinds.Rows.Count, "error kind rows");
                    SdkSuites.AssertEqual("PreconditionFailed", kinds.Rows[0].Value, "PreconditionFailed error kind");
                    SdkSuites.AssertEqual(3L, kinds.Rows[0].ClientErrorCount, "client errors");
                    SdkSuites.AssertEqual(0L, kinds.Rows[0].SuccessCount, "success count");
                    SdkSuites.Assert(kinds.Rows[0].ContainerId == null, "no container");
                    SdkSuites.AssertEqual("AccessControlListNotSupported", kinds.Rows[1].Value, "ACL error kind");
                    SdkSuites.AssertEqual("InvalidPartNumber", kinds.Rows[2].Value, "part number error kind");
                    SdkSuites.AssertEqual(900, kinds.BucketSeconds, "bucket seconds");

                    AnalyticsHistogramResponse histogram = Fixture<AnalyticsHistogramResponse>("histogram.json");
                    SdkSuites.AssertEqual(AnalyticsHistogramMeasureEnum.Total, histogram.Measure, "measure");
                    SdkSuites.AssertEqual("ms", histogram.Unit, "unit");
                    SdkSuites.AssertEqual(4, histogram.Bins.Count, "bins");
                    SdkSuites.AssertEqual(0.256, histogram.Bins[1].LowerBound, "lower bound");
                    SdkSuites.AssertEqual(900L, histogram.Bins[1].Count, "bin count");

                    AnalyticsGaugeResponse gauges = Fixture<AnalyticsGaugeResponse>("gauges.json");
                    SdkSuites.AssertEqual(AnalyticsResolutionEnum.SixHour, gauges.Resolution, "six hour");
                    AnalyticsGaugeSeries connections = gauges.Series[0];
                    SdkSuites.AssertEqual(AnalyticsGaugeEnum.Connections, connections.Metric, "gauge metric");
                    SdkSuites.AssertEqual("Resp", connections.Dimension, "dimension");
                    SdkSuites.AssertEqual(20L, connections.Points[0].Max, "max");
                    SdkSuites.AssertEqual(0, connections.Points[1].SampleCount, "gap");
                    SdkSuites.Assert(connections.Projection == null, "no projection on connections");
                    AnalyticsGaugeSeries database = gauges.Series[1];
                    SdkSuites.Assert(database.NodeId == null, "cluster scope");
                    SdkSuites.AssertEqual(536870912L, database.Points[0].Last, "last");
                    SdkSuites.AssertEqual(10485760.5, database.Projection!.GrowthBytesPerDay, "growth");
                    SdkSuites.AssertEqual(new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc), database.Projection.ProjectedFullUtc!.Value.ToUniversalTime(), "projected full");
                    return Task.CompletedTask;
                }),

                Unit(S, "KeyBearingModels", "Live uploads, slow requests, and top keys carry Key, KeyBase64, and KeyBytes", () =>
                {
                    AnalyticsLiveResponse live = Fixture<AnalyticsLiveResponse>("live.json");
                    SdkSuites.AssertEqual(2, live.Connections.Count, "connections");
                    SdkSuites.AssertEqual(AnalyticsProtocolEnum.Websocket, live.Connections[1].Protocol, "websocket");
                    SdkSuites.AssertEqual(20L, live.Connections[0].PeakLastHour, "peak");
                    SdkSuites.AssertEqual(3L, live.WebsocketSubscriptions, "subscriptions");
                    SdkSuites.AssertEqual("redis-py", live.RespClients[0].Client, "client");
                    SdkSuites.AssertEqual(120.5, live.RespClients[0].CommandsPerSecond, "commands per second");
                    SdkSuites.AssertEqual("videos/a.mp4", live.MultipartUploads[0].Key, "text key");
                    SdkSuites.AssertEqual("videos/a.mp4", Encoding.UTF8.GetString(live.MultipartUploads[0].KeyBytes!), "text key bytes");
                    SdkSuites.Assert(live.MultipartUploads[1].Key == null, "binary key has no text");
                    SdkSuites.AssertEqual("ff00 6162", Hex(live.MultipartUploads[1].KeyBytes!), "binary key bytes");
                    SdkSuites.Assert(live.MultipartUploads[1].ExpiresUtc == null, "no expiry");
                    SdkSuites.AssertEqual(1099511627776L, live.Capacity.DiskTotalBytes, "disk total");
                    SdkSuites.Assert(live.Capacity.MemoryLimitBytes == null, "memory fields null in Durable mode");
                    SdkSuites.AssertEqual(120000L, live.Capacity.ObjectCount, "objects");

                    AnalyticsSlowRequestPage slow = Fixture<AnalyticsSlowRequestPage>("slow-requests.json");
                    AnalyticsSlowRequest first = slow.Entries[0];
                    SdkSuites.AssertEqual(AnalyticsProtocolEnum.Rest, first.Protocol, "protocol");
                    SdkSuites.AssertEqual("GET /v1.0/containers/{container}/object", first.Operation, "operation template");
                    SdkSuites.AssertEqual(AnalyticsStatusClassEnum.Success, first.StatusClass, "status class");
                    SdkSuites.AssertEqual(412.7, first.TotalMs, "total ms");
                    SdkSuites.AssertEqual("curl", first.Client, "client");
                    AnalyticsSlowRequest second = slow.Entries[1];
                    SdkSuites.AssertEqual(AnalyticsStatusClassEnum.ServerError, second.StatusClass, "server error");
                    SdkSuites.AssertEqual("0001 02", Hex(second.KeyBytes!), "slow binary key");
                    SdkSuites.Assert(second.Client == null, "no client");

                    AnalyticsTopKeysResponse top = Fixture<AnalyticsTopKeysResponse>("top-keys.json");
                    SdkSuites.Assert(top.Applicable, "applicable");
                    SdkSuites.AssertEqual(100, top.SampleRate, "sample rate");
                    SdkSuites.AssertEqual("session:42", top.Keys[0].Key, "text key");
                    SdkSuites.AssertEqual(5300L, top.Keys[0].EstimatedCount, "estimate");
                    SdkSuites.AssertEqual(100L, top.Keys[0].ErrorBound, "error bound");
                    SdkSuites.AssertEqual("ff00", Hex(top.Keys[1].KeyBytes!), "binary top key");
                    SdkSuites.AssertEqual(String.Empty, top.Keys[2].Key, "the empty key");
                    SdkSuites.AssertEqual(0, top.Keys[2].KeyBytes!.Length, "empty key bytes");

                    AnalyticsTopKeysResponse off = Fixture<AnalyticsTopKeysResponse>("top-keys-off.json");
                    SdkSuites.Assert(!off.Applicable && off.Keys.Count == 0, "capture off");
                    return Task.CompletedTask;
                }),

                Unit(S, "CatalogAndSettings", "The catalog, the settings block, and the flat settings update parse and serialize", () =>
                {
                    AnalyticsCatalog catalog = Fixture<AnalyticsCatalog>("catalog.json");
                    SdkSuites.AssertEqual("Memory", catalog.Mode, "mode");
                    SdkSuites.AssertEqual(8, catalog.Protocols.Count, "protocols");
                    SdkSuites.Assert(catalog.Protocols.Contains("Nfs") && catalog.Protocols.Contains("Smb"), "NFS and SMB (FP14)");
                    SdkSuites.Assert(catalog.Operations.Exists(o => o.Protocol == AnalyticsProtocolEnum.Smb && o.Operation == "CREATE"), "an SMB operation");
                    SdkSuites.AssertEqual("GET", catalog.Operations[0].Operation, "operation");
                    SdkSuites.AssertEqual(AnalyticsProtocolEnum.Resp, catalog.Operations[0].Protocol, "operation protocol");
                    foreach (string s3Operation in new[] { "ObjectRead", "ObjectReadPart", "ObjectExists", "ObjectExistsPart", "ObjectWrite", "PostObject", "CreateMultipartUpload", "UploadPart", "GetBucketAcl", "GetObjectAcl", "GetBucketOwnershipControls" })
                    {
                        SdkSuites.Assert(catalog.Operations.Exists(o => o.Protocol == AnalyticsProtocolEnum.S3 && o.Operation == s3Operation), "the catalog lists the S3 operation " + s3Operation);
                    }
                    SdkSuites.AssertEqual("media", catalog.Containers[1], "containers");
                    SdkSuites.AssertEqual(4, catalog.Tiers.Count, "tiers");
                    SdkSuites.AssertEqual(26, catalog.Tiers[0].RetentionHours, "minute retention");
                    SdkSuites.Assert(catalog.Tiers[2].OldestBucketUtc == null, "empty tier");
                    SdkSuites.AssertEqual(67108864L, catalog.MaxBytes, "max bytes");
                    SdkSuites.AssertEqual(48, catalog.Series, "series");
                    SdkSuites.Assert(catalog.Settings.CaptureKeys && catalog.Settings.CaptureClients, "capture defaults");
                    SdkSuites.AssertEqual("/v1.0/admin/analytics*", catalog.Settings.ExcludePaths[0], "exclude paths");

                    AnalyticsCatalog objects = JsonSerializer.Deserialize<AnalyticsCatalog>("{\"Containers\":[{\"Name\":\"a\"},{\"ContainerName\":\"b\"},\"c\"]}", Options())!;
                    SdkSuites.AssertEqual("a,b,c", String.Join(",", objects.Containers), "containers as objects or strings");

                    ServerSettings settings = Fixture<ServerSettings>("settings.json");
                    SdkSuites.AssertEqual(15, settings.Analytics.FlushIntervalSeconds, "flush interval");
                    SdkSuites.AssertEqual(67108864L, settings.Analytics.MemoryMaxBytes, "memory max");
                    SdkSuites.AssertEqual("Analytics.CaptureKeys", settings.AppliedLive[0], "applied live");
                    SdkSuites.AssertEqual("Analytics.RecorderStripes", settings.RestartRequired[0], "restart required");
                    ServerSettings older = JsonSerializer.Deserialize<ServerSettings>("{\"Mode\":\"Durable\"}", Options())!;
                    SdkSuites.Assert(older.Analytics.Enabled && older.Analytics.CaptureKeys && older.Analytics.MinuteRetentionHours == 26, "defaults when the block is absent");

                    SettingsUpdateRequest update = new SettingsUpdateRequest { AnalyticsCaptureKeys = false, AnalyticsSlowRequestThresholdMs = 250, AnalyticsExcludePaths = new List<string> { "/v1.0/api/health" } };
                    JsonObject wire = JsonNode.Parse(JsonSerializer.Serialize(update, Options()))!.AsObject();
                    SdkSuites.AssertEqual(3, wire.Count, "only set fields are sent");
                    SdkSuites.AssertEqual(false, wire["AnalyticsCaptureKeys"]!.GetValue<bool>(), "capture keys");
                    SdkSuites.AssertEqual(250, wire["AnalyticsSlowRequestThresholdMs"]!.GetValue<int>(), "threshold");
                    SdkSuites.AssertEqual("/v1.0/api/health", wire["AnalyticsExcludePaths"]![0]!.GetValue<string>(), "exclude paths");
                    return Task.CompletedTask;
                }),

                Unit(S, "LenientEnums", "Unknown or numeric enum values read as null instead of failing the response", () =>
                {
                    AnalyticsSeriesResponse series = JsonSerializer.Deserialize<AnalyticsSeriesResponse>(
                        "{\"Metric\":\"requests\",\"Resolution\":\"Fortnight\",\"Series\":[{\"Name\":\"x\",\"Protocol\":\"Gopher\",\"StatusClass\":2,\"Points\":[]}]}", Options())!;
                    SdkSuites.AssertEqual(AnalyticsMetricEnum.Requests, series.Metric, "lower-case name");
                    SdkSuites.Assert(series.Resolution == null, "unknown resolution");
                    SdkSuites.Assert(series.Series[0].Protocol == null, "unknown protocol");
                    SdkSuites.Assert(series.Series[0].StatusClass == null, "numeric status class");
                    return Task.CompletedTask;
                }),

                Unit(S, "WebsocketOperation", "The WebSocket client sends the Analytics operation and parses each view's result", async () =>
                {
                    using (FakeWebsocketServer server = new FakeWebsocketServer())
                    {
                        await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(server.Url))
                        {
                            await ws.ConnectAsync();
                            AnalyticsSeriesResponse series = await ws.AnalyticsSeriesAsync(AnalyticsMetricEnum.Throughput, new AnalyticsQuery(AnalyticsRangeEnum.Week) { Node = "node-a" });
                            JsonObject sent = server.LastRequest!;
                            SdkSuites.AssertEqual("Analytics", sent["Operation"]!.GetValue<string>(), "operation");
                            SdkSuites.AssertEqual("Series", sent["Body"]!["View"]!.GetValue<string>(), "view");
                            SdkSuites.AssertEqual("throughput", sent["Body"]!["Metric"]!.GetValue<string>(), "metric");
                            SdkSuites.AssertEqual("week", sent["Body"]!["Range"]!.GetValue<string>(), "range");
                            SdkSuites.AssertEqual("node-a", sent["Body"]!["Node"]!.GetValue<string>(), "node");
                            SdkSuites.AssertEqual(3, series.Series.Count, "series parsed");

                            SdkSuites.AssertEqual(2, (await ws.AnalyticsBreakdownAsync(AnalyticsGroupByEnum.Operation)).Rows.Count, "breakdown");
                            SdkSuites.AssertEqual("operation", server.LastRequest!["Body"]!["GroupBy"]!.GetValue<string>(), "group by");
                            SdkSuites.AssertEqual(4, (await ws.AnalyticsHistogramAsync(AnalyticsHistogramMeasureEnum.Ttfb)).Bins.Count, "histogram");
                            SdkSuites.AssertEqual(2, (await ws.AnalyticsGaugesAsync(new[] { AnalyticsGaugeEnum.Connections })).Series.Count, "gauges");
                            SdkSuites.AssertEqual("Connections", server.LastRequest!["Body"]!["Metric"]!.GetValue<string>(), "gauge metric");
                            SdkSuites.AssertEqual(2L, (await ws.AnalyticsLiveAsync(7)).MultipartUploadCount, "live");
                            SdkSuites.AssertEqual(7, server.LastRequest!["Body"]!["MaxUploads"]!.GetValue<int>(), "max uploads");
                            SdkSuites.AssertEqual(2, (await ws.AnalyticsSlowRequestsAsync()).Entries.Count, "slow");
                            SdkSuites.AssertEqual("ff00", Hex((await ws.AnalyticsTopKeysAsync()).Keys[1].KeyBytes!), "top keys");
                            SdkSuites.Assert((await ws.AnalyticsCatalogAsync()).Enabled, "catalog");
                            SdkSuites.AssertEqual("Catalog", server.LastRequest!["Body"]!["View"]!.GetValue<string>(), "catalog view");
                        }
                    }
                })
            });
        }

        /// <summary>
        /// Live tests against the node at <c>PEPPERX_URL</c>; they skip until the node serves the analytics routes.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            const string S = "SdkAnalytics";
            return new TestSuiteDescriptor(S, "SDK: analytics against a node (skips until the server supports M25)", new List<TestCaseDescriptor>
            {
                Live(S, "Series", "Series for each metric over each range answers with every bucket present", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        await client.HealthAsync(ct);
                        foreach (AnalyticsMetricEnum metric in Enum.GetValues<AnalyticsMetricEnum>())
                        {
                            AnalyticsSeriesResponse hour = await client.AnalyticsSeriesAsync(metric, new AnalyticsQuery(AnalyticsRangeEnum.Hour) { GroupBy = AnalyticsGroupByEnum.Protocol }, ct);
                            SdkSuites.AssertEqual(AnalyticsResolutionEnum.Minute, hour.Resolution, metric + " hour resolution");
                            SdkSuites.AssertEqual(1, hour.BucketMinutes, metric + " hour bucket");
                            foreach (AnalyticsSeries series in hour.Series) SdkSuites.Assert(series.Points.Count >= 60, metric + " every bucket present");
                        }
                        AnalyticsSeriesResponse month = await client.AnalyticsSeriesAsync(AnalyticsMetricEnum.Requests, new AnalyticsQuery(AnalyticsRangeEnum.Month), ct);
                        SdkSuites.AssertEqual(360, month.BucketMinutes, "month bucket");
                        // A reset discards the whole minute it happens in, so a count right after another suite's reset
                        // can be 0; check the filter instead (as the JS and Python suites do): only REST groups come back.
                        AnalyticsSeriesResponse rest = await client.AnalyticsSeriesAsync(AnalyticsMetricEnum.Requests, new AnalyticsQuery(AnalyticsRangeEnum.Hour) { Protocols = new List<AnalyticsProtocolEnum> { AnalyticsProtocolEnum.Rest }, GroupBy = AnalyticsGroupByEnum.Protocol }, ct);
                        foreach (AnalyticsSeries series in rest.Series) SdkSuites.AssertEqual(AnalyticsProtocolEnum.Rest, series.Protocol, "only REST groups");
                    }
                }),

                Live(S, "Breakdown", "Breakdown by operation and by status code", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        AnalyticsBreakdownResponse operations = await client.AnalyticsBreakdownAsync(AnalyticsGroupByEnum.Operation, new AnalyticsQuery(AnalyticsRangeEnum.Day), AnalyticsOrderByEnum.Count, 50, ct);
                        double share = 0;
                        foreach (AnalyticsBreakdownRow row in operations.Rows) share += row.SharePercent;
                        // limit caps the rows with no (other) row (clarification 2): 100 only when it cut none.
                        SdkSuites.Assert(share < 101, "shares at most 100");
                        SdkSuites.Assert(operations.Rows.Count == 0 || operations.Rows.Count >= 50 || Math.Abs(share - 100) < 1, "shares sum to 100");
                        AnalyticsBreakdownResponse slowest = await client.AnalyticsBreakdownAsync(AnalyticsGroupByEnum.Operation, new AnalyticsQuery(AnalyticsRangeEnum.Day), AnalyticsOrderByEnum.P99, 5, ct);
                        SdkSuites.Assert(slowest.Rows.Count <= 5, "orderBy p99 honors limit");
                        AnalyticsBreakdownResponse codes = await client.AnalyticsBreakdownAsync(AnalyticsGroupByEnum.StatusCode, new AnalyticsQuery(AnalyticsRangeEnum.Day), null, null, ct);
                        foreach (AnalyticsBreakdownRow row in codes.Rows) SdkSuites.Assert(!String.IsNullOrEmpty(row.Value), "status code rows have a value");
                        AnalyticsBreakdownResponse kinds = await client.AnalyticsBreakdownAsync(AnalyticsGroupByEnum.ErrorKind, new AnalyticsQuery(AnalyticsRangeEnum.Day), null, null, ct);
                        foreach (AnalyticsBreakdownRow row in kinds.Rows) SdkSuites.Assert(!String.IsNullOrEmpty(row.Value), "error kind rows have a value");
                        AnalyticsQuery without404 = new AnalyticsQuery(AnalyticsRangeEnum.Day) { ExcludeStatus = new List<int> { 404 } };
                        AnalyticsSeriesResponse all = await client.AnalyticsSeriesAsync(AnalyticsMetricEnum.Errors, new AnalyticsQuery(AnalyticsRangeEnum.Day), ct);
                        AnalyticsSeriesResponse rest = await client.AnalyticsSeriesAsync(AnalyticsMetricEnum.Errors, without404, ct);
                        SdkSuites.Assert(rest.Totals.Count <= all.Totals.Count, "excludeStatus leaves requests out");
                    }
                }),

                Live(S, "Histogram", "Histogram of total time has at most 120 bins", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        AnalyticsHistogramResponse histogram = await client.AnalyticsHistogramAsync(AnalyticsHistogramMeasureEnum.Total, new AnalyticsQuery(AnalyticsRangeEnum.Day), ct);
                        SdkSuites.AssertEqual("ms", histogram.Unit, "unit");
                        SdkSuites.Assert(histogram.Bins.Count <= 120, "at most 120 bins");
                        AnalyticsHistogramResponse sizes = await client.AnalyticsHistogramAsync(AnalyticsHistogramMeasureEnum.ResponseBytes, null, ct);
                        SdkSuites.AssertEqual("bytes", sizes.Unit, "byte unit");
                    }
                }),

                Live(S, "Gauges", "Connection and capacity gauges", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        AnalyticsGaugeResponse connections = await client.AnalyticsGaugesAsync(new[] { AnalyticsGaugeEnum.Connections }, new AnalyticsQuery(AnalyticsRangeEnum.Hour) { GroupBy = AnalyticsGroupByEnum.Protocol }, ct);
                        foreach (AnalyticsGaugeSeries series in connections.Series) SdkSuites.AssertEqual(AnalyticsGaugeEnum.Connections, series.Metric, "metric");
                        AnalyticsGaugeEnum capacity = (await client.ServerModeAsync(ct)) == ServerModeEnum.Memory ? AnalyticsGaugeEnum.MemoryUsedBytes : AnalyticsGaugeEnum.DatabaseBytes;
                        await client.AnalyticsGaugesAsync(new[] { capacity, AnalyticsGaugeEnum.ObjectCount }, new AnalyticsQuery(AnalyticsRangeEnum.Day), ct);
                    }
                }),

                Live(S, "Live", "Live state honors maxUploads and reports the capacity fields of the mode", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        AnalyticsLiveResponse live = await client.AnalyticsLiveAsync(10, ct);
                        SdkSuites.Assert(live.MultipartUploads.Count <= 10, "max uploads");
                        if (live.Mode == "Memory") SdkSuites.Assert(live.Capacity.MemoryLimitBytes > 0 && live.Capacity.DiskTotalBytes == null, "memory capacity");
                        else SdkSuites.Assert(live.Capacity.DatabaseBytes > 0, "durable capacity");
                    }
                }),

                Live(S, "SlowRequests", "Slow requests answer newest first", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        AnalyticsSlowRequestPage page = await client.AnalyticsSlowRequestsAsync(10, null, ct);
                        SdkSuites.Assert(page.Entries.Count <= 10, "limit");
                        for (int i = 1; i < page.Entries.Count; i++) SdkSuites.Assert(page.Entries[i - 1].CreatedUtc >= page.Entries[i].CreatedUtc, "newest first");
                    }
                }),

                Live(S, "TopKeys", "Top keys follow CaptureKeys", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        ServerSettings settings = await client.ReadSettingsAsync(ct);
                        AnalyticsTopKeysResponse top = await client.AnalyticsTopKeysAsync(null, 20, null, ct);
                        SdkSuites.AssertEqual(settings.Analytics.CaptureKeys, top.Applicable, "applicable follows CaptureKeys");
                        if (!top.Applicable) SdkSuites.AssertEqual(0, top.Keys.Count, "no keys while capture is off");
                        foreach (AnalyticsTopKey key in top.Keys) SdkSuites.Assert(key.KeyBytes != null, "key or KeyBase64 present");
                    }
                }),

                Live(S, "Catalog", "Catalog lists the tiers and the settings", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        AnalyticsCatalog catalog = await client.AnalyticsCatalogAsync(null, ct);
                        SdkSuites.AssertEqual(4, catalog.Tiers.Count, "four tiers");
                        SdkSuites.AssertEqual(1, catalog.Tiers[0].BucketMinutes, "minute tier first");
                        if (catalog.Mode == "Memory") SdkSuites.Assert(catalog.MaxBytes > 0, "memory bound");
                    }
                }),

                Live(S, "Websocket", "The WebSocket Analytics operation answers with the REST body", async ct =>
                {
                    await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                    {
                        await ws.ConnectAsync(ct);
                        AnalyticsSeriesResponse series = await ws.AnalyticsSeriesAsync(AnalyticsMetricEnum.Requests, new AnalyticsQuery(AnalyticsRangeEnum.Hour), ct);
                        SdkSuites.AssertEqual(1, series.BucketMinutes, "bucket");
                        AnalyticsCatalog catalog = await ws.AnalyticsCatalogAsync(null, ct);
                        SdkSuites.AssertEqual(4, catalog.Tiers.Count, "tiers");
                    }
                }),

                Live(S, "Errors", "Range with a window and an unconfirmed reset are refused with 400", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        await ExpectStatusAsync(400, () => client.AnalyticsSeriesAsync(AnalyticsMetricEnum.Requests,
                            new AnalyticsQuery(AnalyticsRangeEnum.Day) { FromUtc = DateTime.UtcNow.AddHours(-2), ToUtc = DateTime.UtcNow }, ct), "range with window");
                        await ExpectStatusAsync(400, () => client.ResetAnalyticsAsync(false, ct), "unconfirmed reset");
                    }
                }),

                Live(S, "SettingsRoundTrip", "Analytics settings round-trip through the settings API", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        ServerSettings before = await client.ReadSettingsAsync(ct);
                        int original = before.Analytics.SlowRequestThresholdMs;
                        try
                        {
                            ServerSettings updated = await client.UpdateSettingsAsync(new SettingsUpdateRequest { AnalyticsSlowRequestThresholdMs = original + 1 }, ct);
                            SdkSuites.AssertEqual(original + 1, updated.Analytics.SlowRequestThresholdMs, "updated");
                            SdkSuites.Assert(updated.AppliedLive.Contains("Analytics.SlowRequestThresholdMs"), "applied live");
                        }
                        finally
                        {
                            await client.UpdateSettingsAsync(new SettingsUpdateRequest { AnalyticsSlowRequestThresholdMs = original }, ct);
                        }
                    }
                }),

                Live(S, "Reset", "Reset with confirmation clears stored analytics (runs last)", async ct =>
                {
                    using (PepperXRestClient client = Rest())
                    {
                        AnalyticsResetResult reset = await client.ResetAnalyticsAsync(true, ct);
                        SdkSuites.Assert(reset.DeletedRows >= 0, "deleted rows");
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string suiteId, string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, _ => body());
        }

        private static TestCaseDescriptor Live(string suiteId, string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!SdkSuites.IsAvailable())
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: SdkSuites.SkipReason);
            }

            if (!IsSupported())
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: "The node at " + SdkSuites.RestUrl + " does not serve /v1.0/admin/analytics yet (M25)");
            }

            return new TestCaseDescriptor(suiteId, caseId, displayName, ct => body(ct));
        }

        private static bool IsSupported()
        {
            if (_Supported.HasValue) return _Supported.Value;
            try
            {
                using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(5)))
                {
                    client.AnalyticsCatalogAsync(null, CancellationToken.None).GetAwaiter().GetResult();
                    _Supported = true;
                }
            }
            catch (Exception)
            {
                _Supported = false;
            }
            return _Supported.Value;
        }

        private static PepperXRestClient Rest()
        {
            return SdkSuites.Rest(TimeSpan.FromSeconds(60));
        }

        private static async Task ExpectStatusAsync(int status, Func<Task> action, string what)
        {
            try
            {
                await action();
            }
            catch (PepperXException ex)
            {
                SdkSuites.AssertEqual(status, ex.StatusCode, what);
                return;
            }
            throw new Exception("Assertion failed: " + what + " did not raise");
        }

        private static JsonSerializerOptions Options()
        {
            JsonSerializerOptions options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
            options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
            return options;
        }

        private static T Fixture<T>(string name)
        {
            return JsonSerializer.Deserialize<T>(FixtureText(name), Options())!;
        }

        internal static string FixtureText(string name)
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "sdk", "fixtures", "analytics", name);
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
                candidate = Path.Combine(dir.FullName, "fixtures", "analytics", name);
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
                dir = dir.Parent;
            }
            throw new FileNotFoundException("Analytics fixture not found: " + name);
        }

        internal static string FixtureForPath(string pathAndQuery)
        {
            string path = pathAndQuery.Split('?')[0];
            if (path.EndsWith("/series", StringComparison.Ordinal)) return FixtureText("series-requests.json");
            if (path.EndsWith("/breakdown", StringComparison.Ordinal)) return FixtureText("breakdown-operation.json");
            if (path.EndsWith("/histogram", StringComparison.Ordinal)) return FixtureText("histogram.json");
            if (path.EndsWith("/gauges", StringComparison.Ordinal)) return FixtureText("gauges.json");
            if (path.EndsWith("/live", StringComparison.Ordinal)) return FixtureText("live.json");
            if (path.EndsWith("/slow-requests", StringComparison.Ordinal)) return FixtureText("slow-requests.json");
            if (path.EndsWith("/top-keys", StringComparison.Ordinal)) return FixtureText("top-keys.json");
            return FixtureText("catalog.json");
        }

        private static string FixtureForView(string view)
        {
            switch (view)
            {
                case "Series": return FixtureForPath("/series");
                case "Breakdown": return FixtureForPath("/breakdown");
                case "Histogram": return FixtureForPath("/histogram");
                case "Gauges": return FixtureForPath("/gauges");
                case "Live": return FixtureForPath("/live");
                case "SlowRequests": return FixtureForPath("/slow-requests");
                case "TopKeys": return FixtureForPath("/top-keys");
                default: return FixtureForPath("/catalog");
            }
        }

        private static string Hex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0 && i % 2 == 0) sb.Append(' ');
                sb.Append(bytes[i].ToString("x2"));
            }
            return sb.ToString();
        }

        #endregion

        #region Private-Types

        private sealed class FixtureHandler : HttpMessageHandler
        {
            internal string Last { get; private set; } = String.Empty;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string pathAndQuery = request.RequestUri!.PathAndQuery;
                Last = request.Method.Method + " http://test" + pathAndQuery;
                string body;
                HttpStatusCode status = HttpStatusCode.OK;
                if (request.Method == HttpMethod.Delete)
                {
                    bool confirmed = pathAndQuery.Contains("confirm=true", StringComparison.Ordinal);
                    body = FixtureText(confirmed ? "reset.json" : "error-confirmation-required.json");
                    status = confirmed ? HttpStatusCode.OK : HttpStatusCode.BadRequest;
                }
                else if (pathAndQuery.Contains("range=", StringComparison.Ordinal) && pathAndQuery.Contains("fromUtc=", StringComparison.Ordinal))
                {
                    body = FixtureText("error-range-and-window.json");
                    status = HttpStatusCode.BadRequest;
                }
                else
                {
                    body = FixtureForPath(pathAndQuery);
                }
                HttpResponseMessage response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                return Task.FromResult(response);
            }
        }

        private sealed class FakeWebsocketServer : IDisposable
        {
            private readonly HttpListener _Listener = new HttpListener();
            private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
            private readonly ConcurrentQueue<JsonObject> _Requests = new ConcurrentQueue<JsonObject>();

            internal string Url { get; }

            internal JsonObject? LastRequest { get; private set; }

            internal FakeWebsocketServer()
            {
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                _Listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                _Listener.Start();
                Url = "ws://127.0.0.1:" + port + "/";
                _ = Task.Run(AcceptAsync);
            }

            public void Dispose()
            {
                _Cts.Cancel();
                try { _Listener.Stop(); } catch (ObjectDisposedException) { }
                _Listener.Close();
                _Cts.Dispose();
            }

            private async Task AcceptAsync()
            {
                while (!_Cts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await _Listener.GetContextAsync();
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    if (!context.Request.IsWebSocketRequest)
                    {
                        context.Response.StatusCode = 400;
                        context.Response.Close();
                        continue;
                    }
                    HttpListenerWebSocketContext ws = await context.AcceptWebSocketAsync(null);
                    _ = Task.Run(() => ServeAsync(ws.WebSocket));
                }
            }

            private async Task ServeAsync(WebSocket socket)
            {
                byte[] buffer = new byte[65536];
                try
                {
                    while (socket.State == WebSocketState.Open && !_Cts.IsCancellationRequested)
                    {
                        using (MemoryStream ms = new MemoryStream())
                        {
                            WebSocketReceiveResult result;
                            do
                            {
                                result = await socket.ReceiveAsync(buffer, _Cts.Token);
                                if (result.MessageType == WebSocketMessageType.Close)
                                {
                                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                                    return;
                                }
                                ms.Write(buffer, 0, result.Count);
                            }
                            while (!result.EndOfMessage);

                            JsonObject request = JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray()))!.AsObject();
                            LastRequest = request;
                            _Requests.Enqueue(request);
                            string view = request["Body"]?["View"]?.GetValue<string>() ?? "Catalog";
                            JsonObject response = new JsonObject
                            {
                                ["RequestId"] = request["RequestId"]!.GetValue<string>(),
                                ["Operation"] = "Analytics",
                                ["Success"] = true,
                                ["StatusCode"] = 200,
                                ["Result"] = JsonNode.Parse(FixtureForView(view))
                            };
                            byte[] payload = Encoding.UTF8.GetBytes(response.ToJsonString());
                            await socket.SendAsync(payload, WebSocketMessageType.Text, true, _Cts.Token);
                        }
                    }
                }
                catch (Exception)
                {
                    // The client went away or the server is stopping.
                }
            }
        }

        #endregion
    }
}
