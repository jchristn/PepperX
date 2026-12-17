namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Server;
    using Touchstone.Core;

    /// <summary>
    /// T-ANL-51 to T-ANL-72 (M25-16), per target: protocol instrumentation (TTFB against total, bytes, operation
    /// names, RESP pipelines, error kinds and blocking commands, WebSocket and MCP, connections, multipart, and
    /// agreement with the Prometheus instruments) and the sampled gauges.
    /// </summary>
    public static class AnalyticsProtocolSuite
    {
        #region Private-Members

        private const string SuiteId = "AnalyticsProtocol";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite for the Durable target.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return Build(TestTargetEnum.Durable);
        }

        /// <summary>
        /// Build the suite for a target (the Memory build is for <c>TestTarget.Retarget</c> with
        /// <see cref="MemorySkips"/>).
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            string? durable = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-ANL-51", "REST TTFB is at the headers and below total on a slowly read body", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("ttfb");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    await AnalyticsTestApi.PutObjectAsync(server, c, "big", new byte[16 * 1024 * 1024], ct);
                    await SlowReadAsync(server.Client, "/v1.0/containers/" + c + "/object?key=big", ct);
                    JsonElement row = await OperationRowAsync(server, "Rest", "GET /v1.0/containers/{container}/object", ct);
                    double ttfb = row.GetProperty("Ttfb").GetProperty("MaxMs").GetDouble();
                    double total = row.GetProperty("Total").GetProperty("MaxMs").GetDouble();
                    Check.True(total >= 300, "total includes the slow read: " + total);
                    Check.True(ttfb < total / 2, "TTFB " + ttfb + " well below total " + total);
                }
            }));

            cases.Add(Case("T-ANL-52", "REST bytes in and out", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("bytes");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[12345], ct);
                    await AnalyticsTestApi.GetObjectAsync(server, c, "k", ct);
                    await AnalyticsTestApi.GetObjectAsync(server, c, "k", ct);
                    JsonElement put = await OperationRowAsync(server, "Rest", "PUT /v1.0/containers/{container}/object", ct);
                    JsonElement get = await OperationRowAsync(server, "Rest", "GET /v1.0/containers/{container}/object", ct);
                    Check.Equal(12345L, put.GetProperty("BytesIn").GetInt64(), "PUT bytes in");
                    Check.Equal(2L, get.GetProperty("Count").GetInt64(), "two reads");
                    Check.Equal(2L * 12345, get.GetProperty("BytesOut").GetInt64(), "GET bytes out");
                    Check.Equal(12345.0, get.GetProperty("ResponseBytesAverage").GetDouble(), "average response size");
                }
            }));

            cases.Add(Case("T-ANL-53", "S3 GetObject of a large object has TTFB below total", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("s3big");
                    using (HttpClient s3 = S3Client(server))
                    {
                        await SendS3Async(s3, HttpMethod.Put, "/" + c, null, ct);
                        await SendS3Async(s3, HttpMethod.Put, "/" + c + "/big", new byte[16 * 1024 * 1024], ct);
                        await SlowReadAsync(s3, "/" + c + "/big", ct);
                    }
                    JsonElement row = await OperationRowAsync(server, "S3", "ObjectRead", ct);
                    double ttfb = row.GetProperty("Ttfb").GetProperty("MaxMs").GetDouble();
                    double total = row.GetProperty("Total").GetProperty("MaxMs").GetDouble();
                    Check.True(total >= 300, "total includes the slow read: " + total);
                    Check.True(ttfb < total / 2, "TTFB " + ttfb + " below total " + total);
                }
            }));

            cases.Add(Case("T-ANL-54", "S3 operation names", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("s3ops");
                    using (HttpClient s3 = S3Client(server))
                    {
                        await SendS3Async(s3, HttpMethod.Put, "/" + c, null, ct);
                        await SendS3Async(s3, HttpMethod.Put, "/" + c + "/a", new byte[10], ct);
                        await SendS3Async(s3, HttpMethod.Get, "/" + c + "/a", null, ct);
                        await SendS3Async(s3, HttpMethod.Head, "/" + c + "/a", null, ct);
                        await SendS3Async(s3, HttpMethod.Get, "/" + c, null, ct);
                        await SendS3Async(s3, HttpMethod.Get, "/", null, ct);
                        await SendS3Async(s3, HttpMethod.Delete, "/" + c + "/a", null, ct);
                        await SendS3Async(s3, HttpMethod.Delete, "/" + c + "/a", null, ct);
                        await SendS3Async(s3, HttpMethod.Get, "/" + c + "/missing", null, ct);
                    }
                    JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&limit=100", ct);
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "BucketWrite"), "BucketWrite");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "ObjectWrite"), "ObjectWrite");
                    Check.Equal(2L, AnalyticsTestApi.RowCount(b, "ObjectRead"), "ObjectRead (one a 404)");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "ObjectExists"), "ObjectExists");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "BucketRead"), "BucketRead");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "ListBuckets"), "ListBuckets");
                    Check.Equal(2L, AnalyticsTestApi.RowCount(b, "ObjectDelete"), "ObjectDelete (the second of a missing key)");
                    JsonElement codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=errorKind", ct);
                    Check.Equal(1L, AnalyticsTestApi.RowCount(codes, "NoSuchKey"), "S3 error code as error kind (the GetObject; a DeleteObject of a missing key is a success, S03)");
                }
            }));

            cases.Add(Case("T-ANL-55", "RESP per-command counts equal INFO commandstats calls", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        for (int i = 0; i < 7; i++) await resp.CommandAsync("SET", "k" + i, "v");
                        for (int i = 0; i < 11; i++) await resp.CommandAsync("GET", "k" + (i % 9));
                        for (int i = 0; i < 3; i++) await resp.CommandAsync("HSET", "h", "f" + i, "v");
                        await resp.CommandAsync("INCR", "n");
                        await resp.CommandAsync("DEL", "k1", "k2");
                        string info = await resp.CommandAsync("INFO", "commandstats");
                        JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=resp&limit=200", ct);
                        foreach (string command in new string[] { "set", "get", "hset", "incr", "del" })
                        {
                            long calls = CommandStatCalls(info, command);
                            Check.Equal(calls, AnalyticsTestApi.RowCount(b, command.ToUpperInvariant()), command + " calls");
                        }
                        Check.Equal(7L, AnalyticsTestApi.RowCount(b, "SET"), "SET count");
                    }
                }
            }));

            cases.Add(Case("T-ANL-56", "A RESP pipeline of 16 shares one flush end time", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s => s.Analytics.SlowRequestThresholdMs = 200, ct))
                {
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        // One write: a BLPOP that times out after 0.5 s, then 15 PINGs queued behind it.
                        List<byte[][]> pipeline = new List<byte[][]>();
                        pipeline.Add(Args("BLPOP", "nothing-" + Guid.NewGuid().ToString("N"), "0.5"));
                        for (int i = 0; i < 15; i++) pipeline.Add(Args("PING"));
                        await resp.SendPipelineAsync(pipeline);
                        for (int i = 0; i < 16; i++) await resp.ReadAsync();
                    }
                    await RecordedAsync(server, 16, ct);
                    JsonElement page = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=100", ct);
                    List<double> totals = new List<double>();
                    foreach (JsonElement e in page.GetProperty("Entries").EnumerateArray())
                    {
                        if (e.GetProperty("Protocol").GetString() == "Resp") totals.Add(e.GetProperty("TotalMs").GetDouble());
                    }
                    Check.Equal(16, totals.Count, "every command of the pipeline ended with the flush");
                    totals.Sort();
                    Check.True(totals[totals.Count - 1] - totals[0] < 50, "one shared end time: " + totals[0] + " to " + totals[totals.Count - 1]);
                    JsonElement ping = await OperationRowAsync(server, "Resp", "PING", ct);
                    Check.True(ping.GetProperty("Total").GetProperty("P50Ms").GetDouble() >= 400, "PINGs waited for the flush");
                    Check.True(ping.GetProperty("Ttfb").GetProperty("P50Ms").GetDouble() >= 400, "PING replies were ready after the BLPOP");
                }
            }));

            cases.Add(Case("T-ANL-57", "RESP error kinds, and blocking commands left out of percentiles", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        await resp.CommandAsync("HSET", "hash", "f", "v");
                        await resp.CommandAsync("GET", "hash");
                        await resp.CommandAsync("GET", "hash");
                        await resp.CommandAsync("NOSUCHCOMMAND");
                        await resp.CommandAsync("BLPOP", "empty-list", "1");
                        for (int i = 0; i < 20; i++) await resp.CommandAsync("PING");
                    }
                    await RecordedAsync(server, 25, ct);
                    JsonElement kinds = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=resp&groupBy=errorKind", ct);
                    Check.Equal(2L, AnalyticsTestApi.RowCount(kinds, "WRONGTYPE"), "WRONGTYPE");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(kinds, "ERR"), "ERR");
                    JsonElement excluded = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&protocol=resp&metric=latency", ct);
                    JsonElement included = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&protocol=resp&metric=latency&excludeBlocking=false", ct);
                    double maxExcluded = excluded.GetProperty("Totals").GetProperty("TotalMaxMs").GetDouble();
                    double maxIncluded = included.GetProperty("Totals").GetProperty("TotalMaxMs").GetDouble();
                    Check.True(maxIncluded >= 900, "BLPOP's second counted when included: " + maxIncluded);
                    Check.True(maxExcluded < 500, "BLPOP left out by default: " + maxExcluded);
                    Check.Equal(AnalyticsTestApi.TotalCount(excluded), AnalyticsTestApi.TotalCount(included), "counts unchanged by the exclusion");
                    JsonElement catalog = await AnalyticsTestApi.ViewAsync(server, "catalog?range=hour", ct);
                    bool blocking = false;
                    foreach (JsonElement op in catalog.GetProperty("Operations").EnumerateArray())
                    {
                        if (op.GetProperty("Operation").GetString() == "BLPOP") blocking = op.GetProperty("Blocking").GetBoolean();
                    }
                    Check.True(blocking, "BLPOP flagged blocking in the catalog");
                }
            }));

            cases.Add(Case("T-ANL-157", "A Lua script is one request, and its commands are counted apart", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        await resp.CommandAsync("EVAL", "for i = 1, 3 do redis.call('set', KEYS[1], i) end return redis.call('get', KEYS[1])", "1", "k");
                        await resp.CommandAsync("GET", "k");
                    }
                    await RecordedAsync(server, 2, ct);
                    Check.Equal(1L, (await OperationRowAsync(server, "Resp", "EVAL", ct)).GetProperty("Count").GetInt64(), "the script");
                    Check.Equal(1L, (await OperationRowAsync(server, "Resp", "GET", ct)).GetProperty("Count").GetInt64(), "only the direct GET is a request");
                    JsonElement inner = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=resp&groupBy=scriptCommand", ct);
                    Check.Equal(3L, AnalyticsTestApi.RowCount(inner, "set"), "SET in the script");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(inner, "get"), "GET in the script");
                }
            }));

            cases.Add(Case("T-ANL-58", "WebSocket TTFB, total, and sizes", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    long sent = 0;
                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            string request = "{\"RequestId\":\"r" + i + "\",\"Operation\":\"Health\"}";
                            sent += Encoding.UTF8.GetByteCount(request);
                            JsonElement r = await AnalyticsTestApi.WsCallAsync(ws, request, ct);
                            Check.True(r.GetProperty("Success").GetBoolean(), "health");
                        }
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct);
                    }
                    JsonElement row = await OperationRowAsync(server, "Websocket", "Health", ct);
                    Check.Equal(5L, row.GetProperty("Count").GetInt64(), "five operations");
                    Check.Equal(sent, row.GetProperty("BytesIn").GetInt64(), "bytes in are the request messages");
                    Check.True(row.GetProperty("BytesOut").GetInt64() > 5 * 20, "bytes out are the responses");
                    Check.True(row.GetProperty("Ttfb").GetProperty("MaxMs").GetDouble() <= row.GetProperty("Total").GetProperty("MaxMs").GetDouble(), "TTFB at most total");
                    Check.True(row.GetProperty("TotalMeasured").GetBoolean(), "total measured");
                }
            }));

            cases.Add(Case("T-ANL-59", "MCP over HTTP and TCP with TotalMeasured and BytesMeasured as documented", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    for (int i = 0; i < 3; i++) AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpHttpAsync(server, "pepperx_stats", "{}", ct));
                    for (int i = 0; i < 2; i++) AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_stats", "{}", ct));
                    JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=protocol", ct);
                    JsonElement? http = AnalyticsTestApi.Row(b, "McpHttp");
                    JsonElement? tcp = AnalyticsTestApi.Row(b, "McpTcp");
                    Check.True(http.HasValue && tcp.HasValue, "both MCP transports recorded");
                    Check.Equal(3L, http!.Value.GetProperty("Count").GetInt64(), "HTTP calls");
                    Check.Equal(2L, tcp!.Value.GetProperty("Count").GetInt64(), "TCP calls");
                    Check.False(http.Value.GetProperty("TotalMeasured").GetBoolean(), "MCP total is the handler time (TotalMeasured false)");
                    Check.False(tcp.Value.GetProperty("BytesMeasured").GetBoolean(), "MCP bytes are not measured (BytesMeasured false)");
                    JsonElement? rest = AnalyticsTestApi.Row(b, "Rest");
                    if (rest.HasValue) Check.True(rest.Value.GetProperty("TotalMeasured").GetBoolean(), "REST total measured");
                    JsonElement op = await OperationRowAsync(server, "McpHttp", "pepperx_stats", ct);
                    Check.Equal(3L, op.GetProperty("Count").GetInt64(), "tool name is the operation");
                }
            }));

            cases.Add(Case("T-ANL-60", "Connections opened, closed, and peak per protocol", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    RawResp a = await AnalyticsTestApi.RespAsync(server, ct);
                    RawResp b = await AnalyticsTestApi.RespAsync(server, ct);
                    RawResp c = await AnalyticsTestApi.RespAsync(server, ct);
                    ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct);
                    await a.CommandAsync("PING");
                    await b.CommandAsync("PING");
                    await c.CommandAsync("PING");
                    c.Dispose();
                    await TestWaitUntilAsync(async () => (await LiveCurrentAsync(server, "Resp", ct)) == 2, ct);
                    JsonElement live = await AnalyticsTestApi.ViewAsync(server, "live", ct);
                    Check.Equal(2L, Connection(live, "Resp", "Current"), "two RESP connections open");
                    Check.True(Connection(live, "Resp", "PeakLastHour") >= 3, "peak of three");
                    Check.Equal(1L, Connection(live, "Websocket", "Current"), "one WebSocket");
                    await server.Server.Analytics.SampleNowAsync(ct);
                    JsonElement gauges = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=ConnectionsOpened,ConnectionsClosed,ConnectionsPeak&groupBy=protocol", ct);
                    Check.Equal(3L, GaugeSum(gauges, "ConnectionsOpened", "Resp"), "three RESP opened");
                    Check.Equal(1L, GaugeSum(gauges, "ConnectionsClosed", "Resp"), "one RESP closed");
                    Check.True(GaugeMax(gauges, "ConnectionsPeak", "Resp") >= 3, "peak gauge");
                    Check.Equal(1L, GaugeSum(gauges, "ConnectionsOpened", "Websocket"), "one WebSocket opened");
                    a.Dispose();
                    b.Dispose();
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct);
                    ws.Dispose();
                }
            }));

            cases.Add(Case("T-ANL-61", "Multipart initiated, completed, aborted, and expired counts", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    string c = AnalyticsTestApi.NewName("mpu");
                    using (HttpClient s3 = S3Client(server))
                    {
                        await SendS3Async(s3, HttpMethod.Put, "/" + c, null, ct);
                        string u1 = await InitiateAsync(s3, c, "a", ct);
                        string u2 = await InitiateAsync(s3, c, "b", ct);
                        await InitiateAsync(s3, c, "c", ct);
                        string etag = await UploadPartAsync(s3, c, "a", u1, 1, new byte[1024], ct);
                        string complete = "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>" + etag + "</ETag></Part></CompleteMultipartUpload>";
                        await SendS3Async(s3, HttpMethod.Post, "/" + c + "/a?uploadId=" + u1, Encoding.UTF8.GetBytes(complete), ct);
                        await SendS3Async(s3, HttpMethod.Delete, "/" + c + "/b?uploadId=" + u2, null, ct);
                    }
                    await ExpireOneUploadAsync(server, ct);
                    await server.Server.Analytics.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=MultipartInitiated,MultipartCompleted,MultipartAborted,MultipartExpired", ct);
                    Check.Equal(3L, GaugeSum(g, "MultipartInitiated", null), "initiated through S3 (the expiring one was made in the database)");
                    Check.Equal(1L, GaugeSum(g, "MultipartCompleted", null), "completed");
                    Check.Equal(1L, GaugeSum(g, "MultipartAborted", null), "aborted");
                    Check.Equal(1L, GaugeSum(g, "MultipartExpired", null), "expired");
                }
            }));

            cases.Add(Case("T-ANL-62", "Counts agree with the Prometheus instruments through a MeterListener", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("prom");
                    using (TelemetryCapture capture = new TelemetryCapture())
                    {
                        await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                        for (int i = 0; i < 4; i++) await AnalyticsTestApi.PutObjectAsync(server, c, "k" + i, new byte[10], ct);
                        await AnalyticsTestApi.GetObjectAsync(server, c, "missing", ct);
                        using (HttpClient s3 = S3Client(server))
                        {
                            await SendS3Async(s3, HttpMethod.Get, "/" + c + "/k1", null, ct);
                            await SendS3Async(s3, HttpMethod.Get, "/" + c + "/none", null, ct);
                        }
                        using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                        {
                            for (int i = 0; i < 6; i++) await resp.CommandAsync("SET", "p" + i, "v");
                            await resp.CommandAsync("GET", "p1");
                        }
                        using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                        {
                            for (int i = 0; i < 3; i++) await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"x" + i + "\",\"Operation\":\"Health\"}", ct);
                        }
                        AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_stats", "{}", ct));
                        await Task.Delay(200, ct);
                        capture.Collect();
                        double rest = capture.Sum("pepperx.http.server.requests");
                        double s3Ops = capture.Sum("pepperx.s3.operations");
                        double respCmds = capture.Sum("pepperx.resp.commands");
                        double wsOps = capture.Sum("pepperx.ws.operations");
                        double mcp = capture.Sum("pepperx.mcp.tool.calls");
                        JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=protocol", ct);
                        Check.Equal((long)rest, AnalyticsTestApi.RowCount(b, "Rest"), "REST");
                        Check.Equal((long)s3Ops, AnalyticsTestApi.RowCount(b, "S3"), "S3");
                        Check.Equal((long)respCmds, AnalyticsTestApi.RowCount(b, "Resp"), "RESP");
                        Check.Equal((long)wsOps, AnalyticsTestApi.RowCount(b, "Websocket"), "WebSocket");
                        Check.Equal((long)mcp, AnalyticsTestApi.RowCount(b, "McpTcp") + AnalyticsTestApi.RowCount(b, "McpHttp"), "MCP");
                        double restErrors = capture.Sum("pepperx.http.server.requests", "http.response.status_code", "404");
                        JsonElement codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&groupBy=statusCode", ct);
                        Check.Equal((long)restErrors, AnalyticsTestApi.RowCount(codes, "404"), "same error split");
                    }
                }
            }));

            cases.Add(Case("T-ANL-63", "Durable disk, database, and per-container bytes", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("disk");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[50000], ct);
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=DiskTotalBytes,DiskFreeBytes,DatabaseBytes,ContainerBytes&groupBy=container", ct);
                    Check.True(GaugeLast(g, "DiskTotalBytes", null) > 0, "disk total");
                    Check.True(GaugeLast(g, "DiskFreeBytes", null) > 0, "disk free");
                    Check.True(GaugeLast(g, "DatabaseBytes", null) > 0, "database bytes");
                    Check.Equal(50000L, GaugeLastByContainer(g, "ContainerBytes", c), "container bytes");
                    Check.True(g.GetProperty("Projection").ValueKind == JsonValueKind.Object, "capacity projection present");
                }
            }));

            cases.Add(Case("T-ANL-64", "Memory used, limit, RSS, and per-container bytes", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("mem");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[50000], ct);
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=MemoryUsedBytes,MemoryLimitBytes,MemoryRssBytes,ContainerBytes&groupBy=container", ct);
                    Check.True(GaugeLast(g, "MemoryUsedBytes", null) >= 50000, "used");
                    Check.Equal(server.Settings!.Storage.Memory.MaxMemoryBytes, GaugeLast(g, "MemoryLimitBytes", null), "limit");
                    Check.True(GaugeLast(g, "MemoryRssBytes", null) > 0, "RSS");
                    Check.Equal(50000L, GaugeLastByContainer(g, "ContainerBytes", c), "container bytes");
                }
            }));

            cases.Add(Case("T-ANL-65", "Container and object counts", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c1 = AnalyticsTestApi.NewName("cnt");
                    string c2 = AnalyticsTestApi.NewName("cnt");
                    await AnalyticsTestApi.CreateContainerAsync(server, c1, ct);
                    await AnalyticsTestApi.CreateContainerAsync(server, c2, ct);
                    for (int i = 0; i < 3; i++) await AnalyticsTestApi.PutObjectAsync(server, c1, "k" + i, new byte[10], ct);
                    await AnalyticsTestApi.PutObjectAsync(server, c2, "k", new byte[10], ct);
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    JsonElement stats = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/stats", 200, ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=ContainerCount,ObjectCount,ContainerObjects&groupBy=container", ct);
                    Check.Equal(stats.GetProperty("ContainerCount").GetInt64(), GaugeLast(g, "ContainerCount", null), "container count");
                    Check.Equal(stats.GetProperty("ObjectCount").GetInt64(), GaugeLast(g, "ObjectCount", null), "object count");
                    Check.Equal(3L, GaugeLastByContainer(g, "ContainerObjects", c1), "objects of the first container");
                    Check.Equal(1L, GaugeLastByContainer(g, "ContainerObjects", c2), "objects of the second container");
                }
            }));

            cases.Add(Case("T-ANL-66", "Keyspace hits, misses, evictions, and expirations as deltas", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        await resp.CommandAsync("SET", "hit", "v");
                        for (int i = 0; i < 4; i++) await resp.CommandAsync("GET", "hit");
                        for (int i = 0; i < 3; i++) await resp.CommandAsync("GET", "miss" + i);
                        await resp.CommandAsync("SET", "gone", "v", "PX", "50");
                        await Task.Delay(200, ct);
                        await resp.CommandAsync("GET", "gone");
                    }
                    await server.Server.Analytics.SampleNowAsync(ct);
                    await server.Server.Analytics.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=KeyspaceHits,KeyspaceMisses,ExpiredKeys,EvictedKeys", ct);
                    Check.Equal(4L, GaugeSum(g, "KeyspaceHits", null), "hits as a delta");
                    Check.Equal(4L, GaugeSum(g, "KeyspaceMisses", null), "misses (three, and the expired key)");
                    Check.Equal(1L, GaugeSum(g, "ExpiredKeys", null), "expired");
                    Check.Equal(0L, GaugeSum(g, "EvictedKeys", null), "nothing evicted");
                }
            }));

            cases.Add(Case("T-ANL-67", "Per-container cache hits and misses", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("cache");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    KeyValuePair<int, string> enable = await AnalyticsTestApi.SendAsync(server, HttpMethod.Put, "/v1.0/containers/" + c + "/cache", Encoding.UTF8.GetBytes("{\"Enabled\":true}"), ct);
                    Check.True(enable.Key < 300, "cache enabled: " + enable.Key + " " + enable.Value);
                    await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[100], ct);
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    for (int i = 0; i < 5; i++) await AnalyticsTestApi.GetObjectAsync(server, c, "k", ct);
                    await server.Server.Analytics.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=CacheHits,CacheMisses&groupBy=container", ct);
                    long hits = GaugeSumByContainer(g, "CacheHits", c);
                    long misses = GaugeSumByContainer(g, "CacheMisses", c);
                    Check.Equal(5L, hits + misses, "every read counted as a hit or a miss");
                    Check.True(hits >= 4, "reads after the first hit the cache: " + hits);
                }
            }));

            cases.Add(Case("T-ANL-68", "Active multipart uploads and staged bytes", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("staged");
                    using (HttpClient s3 = S3Client(server))
                    {
                        await SendS3Async(s3, HttpMethod.Put, "/" + c, null, ct);
                        string u1 = await InitiateAsync(s3, c, "a", ct);
                        string u2 = await InitiateAsync(s3, c, "b", ct);
                        await UploadPartAsync(s3, c, "a", u1, 1, new byte[3000], ct);
                        await UploadPartAsync(s3, c, "a", u1, 2, new byte[2000], ct);
                        await UploadPartAsync(s3, c, "b", u2, 1, new byte[1000], ct);
                    }
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=MultipartUploadsActive,MultipartStagedBytes&groupBy=container", ct);
                    Check.Equal(2L, GaugeLastByContainer(g, "MultipartUploadsActive", c), "two open uploads");
                    Check.Equal(6000L, GaugeLastByContainer(g, "MultipartStagedBytes", c), "staged bytes");
                    JsonElement live = await AnalyticsTestApi.ViewAsync(server, "live?maxUploads=1", ct);
                    Check.Equal(2L, live.GetProperty("MultipartUploadCount").GetInt64(), "live upload count");
                    Check.Equal(1, live.GetProperty("MultipartUploads").GetArrayLength(), "maxUploads honored");
                    JsonElement upload = live.GetProperty("MultipartUploads")[0];
                    Check.Equal("a", upload.GetProperty("Key").GetString(), "oldest first, with its key");
                    Check.Equal(5000L, upload.GetProperty("StagedBytes").GetInt64(), "staged bytes of the upload");
                    Check.Equal(2L, upload.GetProperty("PartCount").GetInt64(), "parts");
                }
            }));

            cases.Add(Case("T-ANL-69", "The connections gauge has gaps where no sample exists", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=Connections", ct);
                    int sampled = 0;
                    int gaps = 0;
                    int points = 0;
                    foreach (JsonElement s in g.GetProperty("Series").EnumerateArray())
                    {
                        foreach (JsonElement p in s.GetProperty("Points").EnumerateArray())
                        {
                            points++;
                            if (p.GetProperty("SampleCount").GetInt64() > 0) sampled++;
                            else gaps++;
                        }
                    }
                    Check.True(points >= 60, "a point per bucket");
                    Check.True(sampled >= 1 && sampled <= 2, "samples only where taken: " + sampled);
                    Check.True(gaps >= 58, "the rest are gaps: " + gaps);
                }
            }));

            cases.Add(Case("T-ANL-70", "Capacity projection for growing, flat, and shrinking data", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    AnalyticsGaugeEnum used = target == TestTargetEnum.Memory ? AnalyticsGaugeEnum.MemoryUsedBytes : AnalyticsGaugeEnum.DiskFreeBytes;
                    string metric = used.ToString();
                    long[] growth = new long[] { 1000000, 0, -1000000 };
                    for (int run = 0; run < 3; run++)
                    {
                        await AnalyticsTestApi.ResetAsync(server, ct);
                        await WriteCapacityAsync(server, growth[run], ct);
                        JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=week&metric=" + metric, ct);
                        JsonElement p = g.GetProperty("Projection");
                        double rate = p.GetProperty("GrowthBytesPerDay").GetDouble();
                        if (run == 0)
                        {
                            Check.True(Math.Abs(rate - 24000000) < 100000, "growing: " + rate + " bytes a day");
                            Check.True(p.GetProperty("ProjectedFullUtc").ValueKind == JsonValueKind.String, "growing data projects a fill date");
                            Check.True(p.GetProperty("Confidence").GetDouble() > 0.99, "linear growth is confident");
                        }
                        else if (run == 1)
                        {
                            Check.True(Math.Abs(rate) < 1, "flat: " + rate);
                            Check.False(p.TryGetProperty("ProjectedFullUtc", out JsonElement f1) && f1.ValueKind == JsonValueKind.String, "flat data never fills");
                        }
                        else
                        {
                            Check.True(rate < -1000000, "shrinking: " + rate);
                            Check.False(p.TryGetProperty("ProjectedFullUtc", out JsonElement f2) && f2.ValueKind == JsonValueKind.String, "shrinking data never fills");
                        }
                    }
                }
            }));

            cases.Add(Case("T-ANL-71", "A deleted container still shows its rows, by id", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("gone");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    for (int i = 0; i < 3; i++) await AnalyticsTestApi.PutObjectAsync(server, c, "k" + i, new byte[10], ct);
                    JsonElement before = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container", ct);
                    JsonElement? row = AnalyticsTestApi.Row(before, c);
                    Check.True(row.HasValue, "the container's row, by name");
                    string id = row!.Value.GetProperty("ContainerId").GetString()!;
                    Check.Equal(c, row.Value.GetProperty("ContainerName").GetString(), "name");
                    KeyValuePair<int, string> deleted = await AnalyticsTestApi.SendAsync(server, HttpMethod.Delete, "/v1.0/containers/" + c + "?force=true", null, ct);
                    Check.True(deleted.Key < 300, "deleted");
                    JsonElement after = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container", ct);
                    JsonElement? kept = null;
                    foreach (JsonElement r in after.GetProperty("Rows").EnumerateArray())
                    {
                        if (r.GetProperty("ContainerId").GetString() == id) kept = r;
                    }
                    Check.True(kept.HasValue, "rows of a deleted container still count");
                    Check.True(kept!.Value.GetProperty("Count").GetInt64() >= 3, "its requests");
                }
            }));

            cases.Add(Case("T-ANL-72", "The container cap folds the rest into (other)", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s => s.Analytics.MaxContainers = 10, ct))
                {
                    for (int i = 0; i < 13; i++)
                    {
                        string c = AnalyticsTestApi.NewName("cap" + i);
                        await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                        await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[10], ct);
                    }
                    JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container&limit=100", ct);
                    Check.True(AnalyticsTestApi.RowCount(b, AnalyticsRecorder.OtherName) >= 3, "past the cap, (other): " + b.GetProperty("Rows").ToString());
                    long total = 0;
                    foreach (JsonElement r in b.GetProperty("Rows").EnumerateArray()) total += r.GetProperty("Count").GetInt64();
                    Check.Equal(13L, total, "every container request counted once");
                    await server.Server.Analytics!.SampleNowAsync(ct);
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=ContainerObjects&groupBy=container", ct);
                    Check.True(GaugeLastByContainer(g, "ContainerObjects", AnalyticsRecorder.OtherName) >= 3, "gauges fold the rest into (other)");
                }
            }));

            cases.Add(Case("T-ANL-95", "Versioning operations are named on S3, REST, WebSockets, and MCP", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("verops");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    using (HttpClient s3 = S3Client(server))
                    {
                        await SendS3Async(s3, HttpMethod.Get, "/" + c + "?versioning", null, ct);
                        await SendS3Async(s3, HttpMethod.Get, "/" + c + "?versions", null, ct);
                        byte[] lifecycle = Encoding.UTF8.GetBytes(
                            "<LifecycleConfiguration><Rule><ID>r</ID><Filter/><Status>Enabled</Status>"
                            + "<NoncurrentVersionExpiration><NoncurrentDays>30</NoncurrentDays></NoncurrentVersionExpiration>"
                            + "</Rule></LifecycleConfiguration>");
                        await SendS3Async(s3, HttpMethod.Put, "/" + c + "?lifecycle", lifecycle, ct);
                        await SendS3Async(s3, HttpMethod.Get, "/" + c + "?lifecycle", null, ct);
                        await SendS3Async(s3, HttpMethod.Delete, "/" + c + "?lifecycle", null, ct);
                    }
                    foreach (string op in new string[] { "GetBucketVersioning", "ListObjectVersions", "PutBucketLifecycleConfiguration", "GetBucketLifecycleConfiguration", "DeleteBucketLifecycle" })
                    {
                        Check.Equal(1L, (await OperationRowAsync(server, "S3", op, ct)).GetProperty("Count").GetInt64(), "S3 " + op);
                    }

                    await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/containers/" + c + "/versioning", 200, ct);
                    await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/containers/" + c + "/retention", 200, ct);
                    await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/containers/" + c + "/versions", 200, ct);
                    await AnalyticsTestApi.SendAsync(server, HttpMethod.Post, "/v1.0/containers/" + c + "/versions/enumerate", Encoding.UTF8.GetBytes("{}"), ct);
                    foreach (string op in new string[]
                    {
                        "GET /v1.0/containers/{container}/versioning", "GET /v1.0/containers/{container}/retention",
                        "GET /v1.0/containers/{container}/versions", "POST /v1.0/containers/{container}/versions/enumerate"
                    })
                    {
                        Check.Equal(1L, (await OperationRowAsync(server, "Rest", op, ct)).GetProperty("Count").GetInt64(), "REST " + op);
                    }

                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"v1\",\"Operation\":\"ContainerVersioningRead\",\"Container\":\"" + c + "\"}", ct);
                        await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"v2\",\"Operation\":\"ObjectVersionList\",\"Container\":\"" + c + "\"}", ct);
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", ct);
                    }
                    Check.Equal(1L, (await OperationRowAsync(server, "Websocket", "ContainerVersioningRead", ct)).GetProperty("Count").GetInt64(), "WS ContainerVersioningRead");
                    Check.Equal(1L, (await OperationRowAsync(server, "Websocket", "ObjectVersionList", ct)).GetProperty("Count").GetInt64(), "WS ObjectVersionList");

                    AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpHttpAsync(server, "pepperx_object_versions", "{\"container\":\"" + c + "\"}", ct));
                    Check.Equal(1L, (await OperationRowAsync(server, "McpHttp", "pepperx_object_versions", ct)).GetProperty("Count").GetInt64(), "MCP pepperx_object_versions");
                }
            }));

            cases.Add(Case("T-ANL-96", "Per-container noncurrent version, noncurrent byte, and delete marker gauges", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    PepperXServer px = server.Server;
                    IMetadataDatabaseDriver db = (IMetadataDatabaseDriver)typeof(PepperXServer).GetField("_Db", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(px)!;
                    string versioned = AnalyticsTestApi.NewName("vg");
                    string plain = AnalyticsTestApi.NewName("vg");
                    await AnalyticsTestApi.CreateContainerAsync(server, versioned, ct);
                    await AnalyticsTestApi.CreateContainerAsync(server, plain, ct);
                    Container? container = await db.Containers.ReadByNameAsync(versioned, ct);
                    Check.True(container != null, "container read");
                    await db.Containers.AdjustVersionCountersAsync(container!.Id, 3, 300, 2, ct);
                    await px.Analytics!.SampleNowAsync(ct);
                    string query = "gauges?range=hour&metric=ContainerNoncurrentVersions,ContainerNoncurrentBytes,ContainerDeleteMarkers&groupBy=container";
                    JsonElement g = await AnalyticsTestApi.ViewAsync(server, query, ct);
                    Check.Equal(3L, GaugeLastByContainer(g, "ContainerNoncurrentVersions", versioned), "noncurrent versions");
                    Check.Equal(300L, GaugeLastByContainer(g, "ContainerNoncurrentBytes", versioned), "noncurrent bytes");
                    Check.Equal(2L, GaugeLastByContainer(g, "ContainerDeleteMarkers", versioned), "delete markers");
                    Check.Equal(-1L, GaugeLastByContainer(g, "ContainerNoncurrentVersions", plain), "a container with no versions adds no rows");

                    JsonElement filtered = await AnalyticsTestApi.ViewAsync(server, query + "&container=" + versioned, ct);
                    Check.Equal(3L, GaugeLastByContainer(filtered, "ContainerNoncurrentVersions", versioned), "the container filter applies");
                }
            }));

            cases.Add(Case("T-ANL-97", "Versioning telemetry counters carry only the versioning state label", null, ct =>
            {
                Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.Ordinal);
                List<string> labels = new List<string>();
                object gate = new object();
                using (System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener())
                {
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (instrument.Meter.Name == PepperX.Core.Telemetry.PepperXTelemetry.SourceName && instrument.Name.StartsWith("pepperx.versioning.", StringComparison.Ordinal)) l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                    {
                        lock (gate)
                        {
                            long current;
                            totals.TryGetValue(instrument.Name, out current);
                            totals[instrument.Name] = current + value;
                            foreach (KeyValuePair<string, object?> tag in tags) labels.Add(tag.Key + "=" + tag.Value);
                        }
                    });
                    listener.Start();
                    PepperX.Core.Telemetry.PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionCreated, 2, ContainerVersioningStateEnum.Enabled);
                    PepperX.Core.Telemetry.PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.DeleteMarkerCreated, 1, ContainerVersioningStateEnum.Suspended);
                    PepperX.Core.Telemetry.PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionDeletedPermanently, 1, ContainerVersioningStateEnum.Enabled);
                    PepperX.Core.Telemetry.PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionRemovedByRetention, 5, ContainerVersioningStateEnum.Enabled);
                    PepperX.Core.Telemetry.PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionRemovedByRetention, 0, ContainerVersioningStateEnum.Enabled);
                }
                lock (gate)
                {
                    // Other tests may record concurrently, so the totals are lower bounds.
                    Check.True(totals.GetValueOrDefault("pepperx.versioning.versions_created") >= 2, "versions created");
                    Check.True(totals.GetValueOrDefault("pepperx.versioning.delete_markers_created") >= 1, "delete markers created");
                    Check.True(totals.GetValueOrDefault("pepperx.versioning.versions_deleted_permanently") >= 1, "versions deleted permanently");
                    Check.True(totals.GetValueOrDefault("pepperx.versioning.versions_removed_by_retention") >= 5, "versions removed by retention");
                    Check.True(labels.Contains("pepperx.versioning=enabled") && labels.Contains("pepperx.versioning=suspended"), "versioning state label");
                    foreach (string label in labels) Check.True(label.StartsWith("pepperx.versioning=", StringComparison.Ordinal), "only the versioning label: " + label);
                }
                return Task.CompletedTask;
            }));

            // S25: the S3 outcome labels, counters, error kinds, and span attributes.
            cases.AddRange(AnalyticsS3OutcomeCases.Build(durable));

            if (target == TestTargetEnum.Durable) ApplySkips(cases, DurableSkips);
            return new TestSuiteDescriptor(SuiteId, "Analytics protocol instrumentation and gauges (T-ANL-51 to 72, 95 to 97, 99 to 102)", cases);
        }

        /// <summary>
        /// Wait until analytics has recorded a number of RESP commands: a command is recorded just after its reply is
        /// flushed, so the client can have every reply before the last record is made.
        /// </summary>
        private static async Task RecordedAsync(RestTestServer server, long commands, CancellationToken ct)
        {
            long seen = 0;
            for (int i = 0; i < 100; i++)
            {
                seen = AnalyticsTestApi.TotalCount(await AnalyticsTestApi.ViewAsync(server, "series?range=hour&protocol=resp&metric=latency", ct));
                if (seen >= commands) return;
                await Task.Delay(50, ct);
            }

            throw new Exception("expected " + commands + " RESP commands recorded, got " + seen);
        }

        /// <summary>
        /// Cases that do not apply on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-ANL-63", "Durable only: disk and database gauges" },
            { "T-ANL-67", "Durable only: the container cache is a Durable-mode read cache" }
        };

        /// <summary>
        /// Cases that apply only on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> DurableSkips { get; } = new Dictionary<string, string>
        {
            { "T-ANL-64", "Memory only: memory gauges" },
            { "T-ANL-66", "Memory only: keyspace counters" }
        };

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, body, skipReason: skip);
        }

        private static void ApplySkips(List<TestCaseDescriptor> cases, IReadOnlyDictionary<string, string> skips)
        {
            for (int i = 0; i < cases.Count; i++)
            {
                string? reason;
                if (skips.TryGetValue(cases[i].CaseId, out reason)) cases[i] = new TestCaseDescriptor(SuiteId, cases[i].CaseId, cases[i].DisplayName, _ => Task.CompletedTask, skipReason: reason);
            }
        }

        private static async Task<JsonElement> OperationRowAsync(RestTestServer server, string protocol, string operation, CancellationToken ct)
        {
            // REST and S3 record a request after its last byte is sent, so a client that has just read the last
            // byte can query before the record lands: poll briefly instead of reading once.
            JsonElement? row = null;
            for (int attempt = 0; attempt < 50 && !row.HasValue; attempt++)
            {
                if (attempt > 0) await Task.Delay(100, ct);
                JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&limit=1000&protocol=" + protocol, ct);
                row = AnalyticsTestApi.Row(b, operation);
            }
            Check.True(row.HasValue, protocol + " " + operation + " recorded");
            return row!.Value;
        }

        private static async Task SlowReadAsync(HttpClient client, string path, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, path))
            using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                Check.Equal(200, (int)response.StatusCode, "large read");
                using (Stream stream = await response.Content.ReadAsStreamAsync(ct))
                {
                    byte[] buffer = new byte[256 * 1024];
                    int n;
                    while ((n = await stream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0) await Task.Delay(15, ct);
                }
            }
        }

        private static HttpClient S3Client(RestTestServer server)
        {
            return new HttpClient { BaseAddress = new Uri(server.S3ServiceUrl!), Timeout = TimeSpan.FromSeconds(60) };
        }

        private static async Task<string> SendS3Async(HttpClient s3, HttpMethod method, string path, byte[]? body, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null) request.Content = new ByteArrayContent(body);
                using (HttpResponseMessage response = await s3.SendAsync(request, ct))
                {
                    return await response.Content.ReadAsStringAsync(ct);
                }
            }
        }

        private static async Task<string> InitiateAsync(HttpClient s3, string bucket, string key, CancellationToken ct)
        {
            string xml = await SendS3Async(s3, HttpMethod.Post, "/" + bucket + "/" + key + "?uploads", null, ct);
            int start = xml.IndexOf("<UploadId>", StringComparison.Ordinal) + 10;
            int end = xml.IndexOf("</UploadId>", StringComparison.Ordinal);
            Check.True(start >= 10 && end > start, "upload initiated: " + xml);
            return xml.Substring(start, end - start);
        }

        private static async Task<string> UploadPartAsync(HttpClient s3, string bucket, string key, string uploadId, int part, byte[] data, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "/" + bucket + "/" + key + "?partNumber=" + part + "&uploadId=" + uploadId))
            {
                request.Content = new ByteArrayContent(data);
                using (HttpResponseMessage response = await s3.SendAsync(request, ct))
                {
                    Check.True(response.IsSuccessStatusCode, "part uploaded: " + (int)response.StatusCode);
                    IEnumerable<string>? etags;
                    return response.Headers.TryGetValues("ETag", out etags) ? String.Join(",", etags) : String.Empty;
                }
            }
        }

        private static async Task ExpireOneUploadAsync(RestTestServer server, CancellationToken ct)
        {
            // An upload already past its expiry, then one janitor pass: the janitor's expired count moves by one.
            PepperXServer px = server.Server;
            IMetadataDatabaseDriver db = (IMetadataDatabaseDriver)typeof(PepperXServer).GetField("_Db", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(px)!;
            JanitorService janitor = (JanitorService)typeof(PepperXServer).GetField("_Janitor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(px)!;
            string c = AnalyticsTestApi.NewName("exp");
            await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
            Container? container = await db.Containers.ReadByNameAsync(c, ct);
            MultipartUpload upload = new MultipartUpload
            {
                ContainerId = container!.Id,
                Key = "expiring",
                InitiatedUtc = DateTime.UtcNow.AddDays(-10),
                ExpiresUtc = DateTime.UtcNow.AddDays(-1)
            };
            await db.MultipartUploads.CreateUploadAsync(upload, ct);
            await janitor.RunOnceAsync(ct);
        }

        private static async Task WriteCapacityAsync(RestTestServer server, long perHour, CancellationToken ct)
        {
            // Hourly samples over the last two days of a week window: used bytes change by perHour each hour.
            IAnalyticsStore store = server.Server.Analytics!.Store;
            string node = server.Server.Analytics.NodeId;
            List<AnalyticsSampleRow> rows = new List<AnalyticsSampleRow>();
            DateTime end = AnalyticsTiers.Floor(DateTime.UtcNow, 60);
            const long total = 1000000000000L;
            const long start = 400000000000L;
            for (int h = 48; h >= 1; h--)
            {
                DateTime bucket = end.AddHours(-h);
                long usedBytes = start + perHour * (48 - h);
                rows.Add(Sample(bucket, node, AnalyticsGaugeEnum.DiskTotalBytes, total));
                rows.Add(Sample(bucket, node, AnalyticsGaugeEnum.DiskFreeBytes, total - usedBytes));
                rows.Add(Sample(bucket, node, AnalyticsGaugeEnum.MemoryLimitBytes, total));
                rows.Add(Sample(bucket, node, AnalyticsGaugeEnum.MemoryUsedBytes, usedBytes));
            }
            await store.WriteSamplesAsync(rows, ct);
        }

        private static AnalyticsSampleRow Sample(DateTime bucket, string node, AnalyticsGaugeEnum metric, long value)
        {
            return new AnalyticsSampleRow { Tier = 60, BucketUtc = bucket, ScopeNodeId = node, Metric = metric, Last = value, Min = value, Max = value, Sum = value, SampleCount = 1 };
        }

        private static byte[][] Args(params string[] args)
        {
            byte[][] result = new byte[args.Length][];
            for (int i = 0; i < args.Length; i++) result[i] = Encoding.UTF8.GetBytes(args[i]);
            return result;
        }

        private static long CommandStatCalls(string info, string command)
        {
            string marker = "cmdstat_" + command + ":calls=";
            int at = info.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0) return 0;
            int start = at + marker.Length;
            int end = start;
            while (end < info.Length && Char.IsDigit(info[end])) end++;
            return Int64.Parse(info.Substring(start, end - start));
        }

        private static async Task<long> LiveCurrentAsync(RestTestServer server, string protocol, CancellationToken ct)
        {
            return Connection(await AnalyticsTestApi.ViewAsync(server, "live", ct), protocol, "Current");
        }

        private static long Connection(JsonElement live, string protocol, string field)
        {
            foreach (JsonElement c in live.GetProperty("Connections").EnumerateArray())
            {
                if (c.GetProperty("Protocol").GetString() == protocol) return c.GetProperty(field).GetInt64();
            }
            return -1;
        }

        private static async Task TestWaitUntilAsync(Func<Task<bool>> condition, CancellationToken ct)
        {
            for (int i = 0; i < 100; i++)
            {
                if (await condition()) return;
                await Task.Delay(50, ct);
            }
        }

        private static IEnumerable<JsonElement> GaugeSeries(JsonElement g, string metric, string? dimension)
        {
            foreach (JsonElement s in g.GetProperty("Series").EnumerateArray())
            {
                if (!String.Equals(s.GetProperty("Metric").GetString(), metric, StringComparison.Ordinal)) continue;
                if (dimension != null)
                {
                    JsonElement d;
                    string? value = s.TryGetProperty("Dimension", out d) ? d.GetString() : null;
                    if (!String.Equals(value, dimension, StringComparison.Ordinal)) continue;
                }
                yield return s;
            }
        }

        private static long GaugeSum(JsonElement g, string metric, string? dimension)
        {
            long sum = 0;
            foreach (JsonElement s in GaugeSeries(g, metric, dimension))
            {
                foreach (JsonElement p in s.GetProperty("Points").EnumerateArray()) sum += p.GetProperty("Sum").GetInt64();
            }
            return sum;
        }

        private static long GaugeMax(JsonElement g, string metric, string? dimension)
        {
            long max = 0;
            foreach (JsonElement s in GaugeSeries(g, metric, dimension))
            {
                foreach (JsonElement p in s.GetProperty("Points").EnumerateArray())
                {
                    if (p.GetProperty("SampleCount").GetInt64() > 0) max = Math.Max(max, p.GetProperty("Max").GetInt64());
                }
            }
            return max;
        }

        private static long GaugeLast(JsonElement g, string metric, string? dimension)
        {
            long last = -1;
            foreach (JsonElement s in GaugeSeries(g, metric, dimension))
            {
                foreach (JsonElement p in s.GetProperty("Points").EnumerateArray())
                {
                    if (p.GetProperty("SampleCount").GetInt64() > 0) last = p.GetProperty("Last").GetInt64();
                }
            }
            return last;
        }

        private static IEnumerable<JsonElement> ContainerSeries(JsonElement g, string metric, string container)
        {
            foreach (JsonElement s in g.GetProperty("Series").EnumerateArray())
            {
                if (!String.Equals(s.GetProperty("Metric").GetString(), metric, StringComparison.Ordinal)) continue;
                JsonElement n;
                string? name = s.TryGetProperty("ContainerName", out n) ? n.GetString() : null;
                JsonElement d;
                string? dim = s.TryGetProperty("Dimension", out d) ? d.GetString() : null;
                if (String.Equals(name, container, StringComparison.Ordinal) || String.Equals(dim, container, StringComparison.Ordinal)) yield return s;
            }
        }

        private static long GaugeLastByContainer(JsonElement g, string metric, string container)
        {
            long last = -1;
            foreach (JsonElement s in ContainerSeries(g, metric, container))
            {
                foreach (JsonElement p in s.GetProperty("Points").EnumerateArray())
                {
                    if (p.GetProperty("SampleCount").GetInt64() > 0) last = p.GetProperty("Last").GetInt64();
                }
            }
            return last;
        }

        private static long GaugeSumByContainer(JsonElement g, string metric, string container)
        {
            long sum = 0;
            foreach (JsonElement s in ContainerSeries(g, metric, container))
            {
                foreach (JsonElement p in s.GetProperty("Points").EnumerateArray()) sum += p.GetProperty("Sum").GetInt64();
            }
            return sum;
        }

        #endregion
    }
}
