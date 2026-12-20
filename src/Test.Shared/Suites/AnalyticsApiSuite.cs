namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-ANL-73 to T-ANL-94 (M25-16), per target: the API contract of the eight read routes, the <c>400</c>
    /// cases, top keys and <c>Key</c>/<c>KeyBase64</c>, OpenAPI, the WebSocket and MCP surfaces, settings,
    /// <c>ExcludePaths</c>, and the extras (slow requests, top keys of a Zipf workload, command families,
    /// status code and error kind caps, client names).
    /// </summary>
    public static class AnalyticsApiSuite
    {
        #region Private-Members

        private const string SuiteId = "AnalyticsApi";

        private static readonly string[] _Views = new string[] { "series", "breakdown", "histogram", "gauges", "live", "slow-requests", "top-keys", "catalog" };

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

            cases.Add(SchemaCase("T-ANL-73", "series", "series?range=hour", new string[] { "Mode", "FromUtc", "ToUtc", "BucketSeconds", "Resolution", "Nodes", "Partial", "Metric", "Latency", "Totals", "Series" }, durable));
            cases.Add(SchemaCase("T-ANL-74", "breakdown", "breakdown?range=hour", new string[] { "Mode", "FromUtc", "ToUtc", "BucketSeconds", "Nodes", "Partial", "GroupBy", "OrderBy", "TotalCount", "Rows" }, durable));
            cases.Add(SchemaCase("T-ANL-75", "histogram", "histogram?range=hour", new string[] { "Mode", "FromUtc", "ToUtc", "Measure", "Unit", "Count", "Bins" }, durable));
            cases.Add(SchemaCase("T-ANL-76", "gauges", "gauges?range=hour&metric=Connections", new string[] { "Mode", "FromUtc", "ToUtc", "BucketSeconds", "Nodes", "Series", "Projection" }, durable));
            cases.Add(SchemaCase("T-ANL-77", "live", "live", new string[] { "Mode", "Nodes", "AsOfUtc", "Connections", "WebsocketSubscriptions", "RespClients", "MultipartUploads", "MultipartUploadCount", "Capacity", "AnalyticsBytes" }, durable));
            cases.Add(SchemaCase("T-ANL-78", "slow-requests", "slow-requests?range=hour", new string[] { "Mode", "FromUtc", "ToUtc", "ThresholdMs", "Entries" }, durable));
            cases.Add(SchemaCase("T-ANL-79", "top-keys", "top-keys?range=hour", new string[] { "Mode", "FromUtc", "ToUtc", "Applicable", "SampleRate", "Keys" }, durable));
            cases.Add(SchemaCase("T-ANL-80", "catalog", "catalog?range=hour", new string[] { "Enabled", "CaptureKeys", "Protocols", "Operations", "Containers", "Tiers", "StoredBytes", "SeriesCount", "OverflowedSeries", "Settings" }, durable));

            cases.Add(Case("T-ANL-81", "400 for bad windows, too many points, and unknown names", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string now = DateTime.UtcNow.ToString("o");
                    string earlier = DateTime.UtcNow.AddHours(-1).ToString("o");
                    string twoDays = DateTime.UtcNow.AddDays(-2).ToString("o");
                    string[] bad = new string[]
                    {
                        "series?range=hour&fromUtc=" + Uri.EscapeDataString(earlier),
                        "series?fromUtc=" + Uri.EscapeDataString(now) + "&toUtc=" + Uri.EscapeDataString(earlier),
                        "series?fromUtc=" + Uri.EscapeDataString(twoDays) + "&toUtc=" + Uri.EscapeDataString(now) + "&bucketMinutes=1",
                        "series?range=hour&metric=nosuchmetric",
                        "gauges?range=hour&metric=NoSuchGauge",
                        "breakdown?range=hour&groupBy=nosuchgroup",
                        "series?range=hour&protocol=gopher",
                        "series?range=year",
                        "gauges?range=hour&metric=Connections&protocol=rest"
                    };
                    foreach (string view in bad)
                    {
                        JsonElement e = await AnalyticsTestApi.GetJsonAsync(server, AnalyticsTestApi.Prefix + view, 400, ct);
                        Check.Equal("BadRequest", e.GetProperty("Error").GetString(), view);
                    }
                    KeyValuePair<int, string> reset = await AnalyticsTestApi.SendAsync(server, HttpMethod.Delete, "/v1.0/admin/analytics", null, ct);
                    Check.Equal(400, reset.Key, "reset without confirm");
                    Check.True(reset.Value.Contains("\"BadRequest\""), "reset without confirm is BadRequest: " + reset.Value);
                }
            }));

            cases.Add(Case("T-ANL-82", "Top keys are not applicable while CaptureKeys is off", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s => s.Analytics.CaptureKeys = false, ct))
                {
                    string c = AnalyticsTestApi.NewName("nokeys");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    for (int i = 0; i < 5; i++) await AnalyticsTestApi.PutObjectAsync(server, c, "secret", new byte[10], ct);
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        for (int i = 0; i < 5; i++) await resp.CommandAsync("SET", "secret", "v");
                    }
                    JsonElement top = await AnalyticsTestApi.ViewAsync(server, "top-keys?range=hour", ct);
                    Check.False(top.GetProperty("Applicable").GetBoolean(), "not applicable");
                    Check.Equal(0, top.GetProperty("Keys").GetArrayLength(), "no keys");
                    JsonElement catalog = await AnalyticsTestApi.ViewAsync(server, "catalog?range=hour", ct);
                    Check.False(catalog.GetProperty("CaptureKeys").GetBoolean(), "catalog says keys are off");
                    server.Server.Analytics!.Recorder.SlowRequestThresholdMs = 1;
                    JsonElement slow = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=1000", ct);
                    Check.False(slow.ToString().Contains("secret"), "no key anywhere in slow requests");
                }
            }));

            cases.Add(Case("T-ANL-83", "Keys in top keys and slow requests follow Key/KeyBase64 with binary and empty keys", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s => s.Analytics.SlowRequestThresholdMs = 50, ct))
                {
                    byte[] binary = new byte[] { 0xff, 0x00, 0xfe, (byte)'k' };
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            await SendRawAsync(resp, Bytes("SET"), binary, Bytes("v"));
                            await SendRawAsync(resp, Bytes("SET"), new byte[0], Bytes("v"));
                            await resp.CommandAsync("SET", "text-key", "v");
                        }
                        byte[] list = new byte[] { 0xff, 0x01, (byte)'q' };
                        await SendRawAsync(resp, Bytes("BLPOP"), list, Bytes("0.1"));
                    }
                    JsonElement top = await AnalyticsTestApi.ViewAsync(server, "top-keys?range=hour&limit=50", ct);
                    Check.True(top.GetProperty("Applicable").GetBoolean(), "applicable");
                    string b64 = Convert.ToBase64String(binary);
                    bool sawBinary = false;
                    bool sawEmpty = false;
                    bool sawText = false;
                    foreach (JsonElement k in top.GetProperty("Keys").EnumerateArray())
                    {
                        JsonElement kb;
                        bool hasB64 = k.TryGetProperty("KeyBase64", out kb) && kb.ValueKind == JsonValueKind.String;
                        if (hasB64 && kb.GetString() == b64) sawBinary = true;
                        string? key = k.GetProperty("Key").GetString();
                        if (key == String.Empty && !hasB64) sawEmpty = true;
                        if (key == "text-key" && !hasB64) sawText = true;
                    }
                    Check.True(sawBinary, "binary key as KeyBase64: " + top.GetProperty("Keys").ToString());
                    Check.True(sawEmpty, "empty key as an empty Key without KeyBase64");
                    Check.True(sawText, "text key as Key without KeyBase64");
                    JsonElement slow = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=100", ct);
                    bool slowBinary = false;
                    foreach (JsonElement e in slow.GetProperty("Entries").EnumerateArray())
                    {
                        JsonElement kb;
                        if (e.TryGetProperty("KeyBase64", out kb) && kb.GetString() == Convert.ToBase64String(new byte[] { 0xff, 0x01, (byte)'q' })) slowBinary = true;
                    }
                    Check.True(slowBinary, "the slow BLPOP carries the binary key as KeyBase64: " + slow.GetProperty("Entries").ToString());
                }
            }));

            cases.Add(Case("T-ANL-84", "OpenAPI lists every analytics route with examples", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    JsonElement doc = await AnalyticsTestApi.GetJsonAsync(server, "/openapi.json", 200, ct);
                    JsonElement paths = doc.GetProperty("paths");
                    foreach (string view in _Views)
                    {
                        JsonElement path;
                        Check.True(paths.TryGetProperty("/v1.0/admin/analytics/" + view, out path), view + " listed");
                        JsonElement get = path.GetProperty("get");
                        Check.True(get.GetProperty("tags").ToString().Contains("Analytics"), view + " tagged Analytics");
                        string schema = get.GetProperty("responses").GetProperty("200").ToString();
                        Check.True(schema.Contains("example") || ReferencedHasExample(doc, schema), view + " has an example");
                    }
                    JsonElement root;
                    Check.True(paths.TryGetProperty("/v1.0/admin/analytics", out root) && root.TryGetProperty("delete", out _), "reset listed");
                }
            }));

            cases.Add(Case("T-ANL-85", "The WebSocket Analytics operation answers with the REST body for each view", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    await TrafficAsync(server, ct);
                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        int n = 0;
                        foreach (string view in _Views)
                        {
                            string query = ViewQuery(view);
                            JsonElement rest = await AnalyticsTestApi.ViewAsync(server, view + "?" + query, ct);
                            string body = "{\"View\":\"" + view + "\"" + QueryAsJson(query) + "}";
                            JsonElement env = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"a" + (n++) + "\",\"Operation\":\"Analytics\",\"Body\":" + body + "}", ct);
                            Check.True(env.GetProperty("Success").GetBoolean(), view + " over WebSocket: " + env.ToString());
                            SameBody(view, rest, env.GetProperty("Result"));
                        }
                        JsonElement bad = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"bad\",\"Operation\":\"Analytics\",\"Body\":{\"View\":\"series\",\"range\":\"year\"}}", ct);
                        Check.False(bad.GetProperty("Success").GetBoolean(), "bad range fails");
                        Check.Equal(400, bad.GetProperty("StatusCode").GetInt32(), "400 over WebSocket");
                    }
                }
            }));

            cases.Add(Case("T-ANL-86", "MCP pepperx_analytics answers with the REST body over HTTP and TCP", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    await TrafficAsync(server, ct);
                    foreach (string view in _Views)
                    {
                        string query = ViewQuery(view);
                        string camel = view == "slow-requests" ? "slowRequests" : view == "top-keys" ? "topKeys" : view;
                        string args = "{\"view\":\"" + camel + "\"" + QueryAsJson(query) + "}";
                        JsonElement rest = await AnalyticsTestApi.ViewAsync(server, view + "?" + query, ct);
                        string raw = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_analytics", args, ct);
                        Check.False(raw.Contains("\"isError\":true"), view + " over MCP: " + raw);
                        JsonElement http = AnalyticsTestApi.McpResult(raw);
                        SameBody(view + " (MCP HTTP)", rest, http);
                        JsonElement tcp = AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_analytics", args, ct));
                        SameBody(view + " (MCP TCP)", rest, tcp);
                    }
                }
            }));

            cases.Add(Case("T-ANL-87", "Settings GET and PUT of every Analytics field with AppliedLive and RestartRequired", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string body = "{\"AnalyticsEnabled\":true,\"AnalyticsFlushIntervalSeconds\":20,\"AnalyticsSampleIntervalSeconds\":30,"
                        + "\"AnalyticsMinuteRetentionHours\":25,\"AnalyticsQuarterHourRetentionDays\":7,\"AnalyticsHourRetentionDays\":30,"
                        + "\"AnalyticsSixHourRetentionDays\":80,\"AnalyticsMemoryMaxBytes\":2097152,\"AnalyticsMaxSeries\":1500,"
                        + "\"AnalyticsMaxContainers\":400,\"AnalyticsRecorderStripes\":4,\"AnalyticsExcludePaths\":[\"/v1.0/admin/analytics*\",\"/health*\"],"
                        + "\"AnalyticsSlowRequestThresholdMs\":150,\"AnalyticsSlowRequestMaxPerMinute\":50,\"AnalyticsSlowRequestRetentionDays\":5,"
                        + "\"AnalyticsCaptureKeys\":true,\"AnalyticsKeySampleRate\":10,\"AnalyticsTopKeysPerContainer\":16,\"AnalyticsCaptureClients\":false}";
                    KeyValuePair<int, string> put = await AnalyticsTestApi.SendAsync(server, HttpMethod.Put, "/v1.0/admin/settings", Encoding.UTF8.GetBytes(body), ct);
                    Check.Equal(200, put.Key, "PUT settings: " + put.Value);
                    using (JsonDocument doc = JsonDocument.Parse(put.Value))
                    {
                        string live = doc.RootElement.GetProperty("AppliedLive").ToString();
                        string restart = doc.RootElement.GetProperty("RestartRequired").ToString();
                        foreach (string f in new string[] { "Enabled", "FlushIntervalSeconds", "SampleIntervalSeconds", "MinuteRetentionHours", "QuarterHourRetentionDays", "HourRetentionDays", "SixHourRetentionDays", "MemoryMaxBytes", "MaxSeries", "MaxContainers", "ExcludePaths", "SlowRequestThresholdMs", "SlowRequestMaxPerMinute", "SlowRequestRetentionDays", "CaptureKeys", "KeySampleRate", "TopKeysPerContainer", "CaptureClients" })
                        {
                            Check.True(live.Contains("\"Analytics." + f + "\""), f + " applied live");
                        }
                        Check.True(restart.Contains("\"Analytics.RecorderStripes\""), "RecorderStripes waits for a restart");
                    }
                    JsonElement get = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/settings", 200, ct);
                    JsonElement a = get.GetProperty("Analytics");
                    Check.Equal(20, a.GetProperty("FlushIntervalSeconds").GetInt32(), "flush");
                    Check.Equal(30, a.GetProperty("SampleIntervalSeconds").GetInt32(), "sample");
                    Check.Equal(25, a.GetProperty("MinuteRetentionHours").GetInt32(), "minute retention");
                    Check.Equal(7, a.GetProperty("QuarterHourRetentionDays").GetInt32(), "quarter-hour retention");
                    Check.Equal(30, a.GetProperty("HourRetentionDays").GetInt32(), "hour retention");
                    Check.Equal(80, a.GetProperty("SixHourRetentionDays").GetInt32(), "six-hour retention");
                    Check.Equal(2097152L, a.GetProperty("MemoryMaxBytes").GetInt64(), "memory bound");
                    Check.Equal(1500, a.GetProperty("MaxSeries").GetInt32(), "series cap");
                    Check.Equal(400, a.GetProperty("MaxContainers").GetInt32(), "container cap");
                    Check.Equal(4, a.GetProperty("RecorderStripes").GetInt32(), "stripes stored");
                    Check.Equal(2, a.GetProperty("ExcludePaths").GetArrayLength(), "exclude paths");
                    Check.Equal(150, a.GetProperty("SlowRequestThresholdMs").GetInt32(), "threshold");
                    Check.Equal(50, a.GetProperty("SlowRequestMaxPerMinute").GetInt32(), "per minute");
                    Check.Equal(5, a.GetProperty("SlowRequestRetentionDays").GetInt32(), "slow retention");
                    Check.Equal(10, a.GetProperty("KeySampleRate").GetInt32(), "sample rate");
                    Check.Equal(16, a.GetProperty("TopKeysPerContainer").GetInt32(), "top keys");
                    Check.False(a.GetProperty("CaptureClients").GetBoolean(), "clients off");
                    AnalyticsRecorder recorder = server.Server.Analytics!.Recorder;
                    Check.Equal(150, recorder.SlowRequestThresholdMs, "threshold applied to the recorder");
                    Check.False(recorder.CaptureClients, "clients off in the recorder");
                    KeyValuePair<int, string> invalid = await AnalyticsTestApi.SendAsync(server, HttpMethod.Put, "/v1.0/admin/settings", Encoding.UTF8.GetBytes("{\"AnalyticsFlushIntervalSeconds\":1}"), ct);
                    Check.Equal(400, invalid.Key, "out-of-range value refused");
                }
            }));

            cases.Add(Case("T-ANL-88", "ExcludePaths keeps the analytics routes out of the data", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    for (int i = 0; i < 5; i++) await AnalyticsTestApi.ViewAsync(server, "catalog?range=hour", ct);
                    for (int i = 0; i < 3; i++) await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/stats", 200, ct);
                    await SettleAsync(ct);
                    JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&limit=1000", ct);
                    foreach (JsonElement r in b.GetProperty("Rows").EnumerateArray())
                    {
                        Check.False((r.GetProperty("Value").GetString() ?? String.Empty).Contains("/v1.0/admin/analytics"), "analytics routes left out by default");
                    }
                    Check.Equal(3L, AnalyticsTestApi.RowCount(b, "GET /v1.0/admin/stats"), "other admin routes counted: " + b.GetProperty("Rows").ToString());
                    KeyValuePair<int, string> put = await AnalyticsTestApi.SendAsync(server, HttpMethod.Put, "/v1.0/admin/settings", Encoding.UTF8.GetBytes("{\"AnalyticsExcludePaths\":[\"/v1.0/admin/stats\"]}"), ct);
                    Check.Equal(200, put.Key, "exclude stats instead");
                    for (int i = 0; i < 4; i++) await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/stats", 200, ct);
                    await AnalyticsTestApi.ViewAsync(server, "catalog?range=hour", ct);
                    await SettleAsync(ct);
                    JsonElement after = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&limit=1000", ct);
                    Check.Equal(3L, AnalyticsTestApi.RowCount(after, "GET /v1.0/admin/stats"), "stats now left out");
                    Check.True(AnalyticsTestApi.RowCount(after, "GET /v1.0/admin/analytics/catalog") >= 1, "analytics routes now counted");
                }
            }));

            cases.Add(Case("T-ANL-89", "Slow requests honor the threshold and the per-minute limit", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s =>
                {
                    s.Analytics.SlowRequestThresholdMs = 150;
                    s.Analytics.SlowRequestMaxPerMinute = 3;
                }, ct))
                {
                    long droppedBefore = server.Server.Analytics!.Recorder.DroppedSlowRequests;
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        for (int i = 0; i < 10; i++) await resp.CommandAsync("PING");
                        await resp.CommandAsync("BLPOP", "q", "0.05");
                        for (int i = 0; i < 5; i++) await resp.CommandAsync("BLPOP", "q", "0.2");
                    }
                    // RESP records a command after its reply is flushed, so the last replies can reach the client before
                    // their records land: poll until all five slow commands are kept or counted as dropped.
                    JsonElement page = default;
                    JsonElement entries = default;
                    for (int attempt = 0; attempt < 50; attempt++)
                    {
                        if (attempt > 0) await Task.Delay(100, ct);
                        page = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=100", ct);
                        entries = page.GetProperty("Entries");
                        if (entries.GetArrayLength() + server.Server.Analytics.Recorder.DroppedSlowRequests - droppedBefore >= 5) break;
                    }
                    Check.Equal(150, page.GetProperty("ThresholdMs").GetInt32(), "threshold reported");
                    bool sameMinute = true;
                    foreach (JsonElement e in entries.EnumerateArray())
                    {
                        Check.True(e.GetProperty("TotalMs").GetDouble() >= 150, "every entry at or above the threshold");
                        Check.Equal("BLPOP", e.GetProperty("Operation").GetString(), "only the slow command");
                    }
                    long dropped = server.Server.Analytics.Recorder.DroppedSlowRequests - droppedBefore;
                    Check.Equal(5L, entries.GetArrayLength() + dropped, "every slow request kept or counted as dropped");
                    Check.True(entries.GetArrayLength() <= 3 || !sameMinute, "at most three a minute: " + entries.GetArrayLength());
                    Check.True(entries.GetArrayLength() >= 3, "the first three kept");
                    JsonElement limited = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=1", ct);
                    Check.Equal(1, limited.GetProperty("Entries").GetArrayLength(), "limit honored");
                }
            }));

            cases.Add(Case("T-ANL-90", target == TestTargetEnum.Memory ? "The Memory slow-request ring keeps the newest" : "Durable slow requests are pruned after their retention", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    IAnalyticsStore store = server.Server.Analytics!.Store;
                    string node = server.Server.Analytics.NodeId;
                    if (store is MemoryAnalyticsStore memory)
                    {
                        List<AnalyticsSlowRequest> many = new List<AnalyticsSlowRequest>();
                        for (int i = 0; i < memory.MaxSlowRequests + 25; i++) many.Add(Slow(node, "op" + i, DateTime.UtcNow.AddSeconds(-2000 + i)));
                        await store.WriteSlowRequestsAsync(many, ct);
                        JsonElement page = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=1000", ct);
                        Check.Equal(Math.Min(1000, memory.MaxSlowRequests), page.GetProperty("Entries").GetArrayLength(), "the ring holds its size");
                        string newest = page.GetProperty("Entries")[0].GetProperty("Operation").GetString()!;
                        Check.Equal("op" + (memory.MaxSlowRequests + 24), newest, "newest first, oldest dropped");
                    }
                    else
                    {
                        List<AnalyticsSlowRequest> rows = new List<AnalyticsSlowRequest>();
                        rows.Add(Slow(node, "old", DateTime.UtcNow.AddDays(-10)));
                        rows.Add(Slow(node, "new", DateTime.UtcNow.AddMinutes(-5)));
                        await store.WriteSlowRequestsAsync(rows, ct);
                        List<AnalyticsSlowRequest> before = await store.ReadSlowRequestsAsync(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow, 100, ct);
                        Check.Equal(2, before.Count, "both stored");
                        await server.Server.Analytics.PruneAsync(ct);
                        List<AnalyticsSlowRequest> after = await store.ReadSlowRequestsAsync(DateTime.UtcNow.AddDays(-30), DateTime.UtcNow, 100, ct);
                        Check.Equal(1, after.Count, "the row past SlowRequestRetentionDays pruned");
                        Check.Equal("new", after[0].Operation, "recent row kept");
                    }
                }
            }));

            cases.Add(Case("T-ANL-91", "Top keys find the hot keys of a Zipf workload on a 1-in-100 sample", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s => s.Analytics.KeySampleRate = 100, ct))
                {
                    const int keys = 200;
                    const int ops = 40000;
                    double[] cumulative = new double[keys];
                    double h = 0;
                    for (int k = 0; k < keys; k++)
                    {
                        h += 1.0 / (k + 1);
                        cumulative[k] = h;
                    }
                    Random random = new Random(12345);
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        List<byte[][]> batch = new List<byte[][]>();
                        for (int i = 0; i < ops; i++)
                        {
                            double u = random.NextDouble() * h;
                            int k = Array.BinarySearch(cumulative, u);
                            if (k < 0) k = ~k;
                            batch.Add(new byte[][] { Bytes("GET"), Bytes("zipf:" + k) });
                            if (batch.Count == 500)
                            {
                                await resp.SendPipelineAsync(batch);
                                for (int j = 0; j < batch.Count; j++) await resp.ReadAsync();
                                batch.Clear();
                            }
                        }
                    }
                    JsonElement top = await AnalyticsTestApi.ViewAsync(server, "top-keys?range=hour&limit=10", ct);
                    Check.Equal(100, top.GetProperty("SampleRate").GetInt32(), "sample rate reported");
                    HashSet<string> found = new HashSet<string>();
                    long first = -1;
                    foreach (JsonElement k in top.GetProperty("Keys").EnumerateArray())
                    {
                        found.Add(k.GetProperty("Key").GetString()!);
                        if (first < 0) first = k.GetProperty("EstimatedCount").GetInt64();
                    }
                    // Every 100th request on a thread is sampled, so the sample of 400 is a matter of chance:
                    // with this seed zipf:4 can be sampled 5 times where 14 are expected. The three hottest keys
                    // are expected 23 to 68 times, far above the tenth place, and cannot drop out by chance.
                    for (int k = 0; k < 3; k++) Check.True(found.Contains("zipf:" + k), "hot key zipf:" + k + " found: " + String.Join(",", found));
                    double expected = ops / h;
                    Check.True(first > expected * 0.5 && first < expected * 1.6, "the hottest key's estimate is scaled by the sample rate: " + first + " against " + expected);
                }
            }));

            cases.Add(Case("T-ANL-92", "RESP command families", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        for (int i = 0; i < 3; i++) await resp.CommandAsync("SET", "s" + i, "v");
                        await resp.CommandAsync("GET", "s1");
                        for (int i = 0; i < 2; i++) await resp.CommandAsync("HSET", "h", "f" + i, "v");
                        await resp.CommandAsync("LPUSH", "l", "a");
                        await resp.CommandAsync("SADD", "set", "a");
                        await resp.CommandAsync("ZADD", "z", "1", "a");
                        await resp.CommandAsync("PING");
                    }
                    JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=resp&groupBy=commandFamily", ct);
                    Check.Equal(4L, AnalyticsTestApi.RowCount(b, "@string"), "string family");
                    Check.Equal(2L, AnalyticsTestApi.RowCount(b, "@hash"), "hash family");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "@list"), "list family");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "@set"), "set family");
                    Check.Equal(1L, AnalyticsTestApi.RowCount(b, "@sortedset"), "sorted set family");
                    JsonElement s = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&protocol=resp&groupBy=commandFamily", ct);
                    Check.True(s.GetProperty("Series").GetArrayLength() >= 5, "a series per family");
                }
            }));

            cases.Add(Case("T-ANL-93", "Status code and RESP error kind distributions with their caps", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    string c = AnalyticsTestApi.NewName("codes");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[5], ct);
                    for (int i = 0; i < 3; i++) await AnalyticsTestApi.GetObjectAsync(server, c, "k", ct);
                    for (int i = 0; i < 2; i++) await AnalyticsTestApi.GetObjectAsync(server, c, "missing", ct);
                    JsonElement codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&groupBy=statusCode", ct);
                    Check.True(AnalyticsTestApi.RowCount(codes, "200") >= 3, "200s");
                    Check.Equal(2L, AnalyticsTestApi.RowCount(codes, "404"), "404s");
                    AnalyticsRecorder recorder = server.Server.Analytics!.Recorder;
                    int cap = AnalyticsRecorder.GetDimensionCap(AnalyticsDimensionKindEnum.RespErrorKind);
                    for (int i = 0; i < cap + 6; i++) recorder.RecordDimension(AnalyticsDimensionKindEnum.RespErrorKind, AnalyticsProtocolEnum.Resp, "KIND" + i);
                    await SettleAsync(ct);
                    JsonElement kinds = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=resp&groupBy=errorKind&limit=1000", ct);
                    Check.Equal(6L, AnalyticsTestApi.RowCount(kinds, AnalyticsRecorder.OtherName), "past the cap, (other): " + kinds.ToString());
                    int named = 0;
                    foreach (JsonElement r in kinds.GetProperty("Rows").EnumerateArray())
                    {
                        if ((r.GetProperty("Value").GetString() ?? String.Empty).StartsWith("KIND", StringComparison.Ordinal)) named++;
                    }
                    Check.Equal(cap, named, "named kinds up to the cap");
                }
            }));

            cases.Add(Case("T-ANL-94", "Client names from lib-name, User-Agent, and MCP, with the cap and CaptureClients off", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        await resp.CommandAsync("CLIENT", "SETINFO", "LIB-NAME", "mylib");
                        for (int i = 0; i < 3; i++) await resp.CommandAsync("PING");
                    }
                    for (int i = 0; i < 2; i++) await AnalyticsTestApi.SendAsync(server, HttpMethod.Get, "/v1.0/admin/stats", null, ct, "curl/8.4.0");
                    AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpHttpAsync(server, "pepperx_stats", "{}", ct));
                    AnalyticsTestApi.McpResult(await AnalyticsTestApi.McpTcpAsync(server, "pepperx_stats", "{}", ct));
                    JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=client&limit=1000", ct);
                    Check.True(AnalyticsTestApi.RowCount(b, "mylib") >= 3, "RESP lib-name: " + b.GetProperty("Rows").ToString());
                    Check.Equal(2L, AnalyticsTestApi.RowCount(b, "curl"), "User-Agent product token");
                    Check.Equal(2L, AnalyticsTestApi.RowCount(b, "touchstone"), "MCP client names (HTTP _meta, TCP initialize): " + b.GetProperty("Rows").ToString());
                    JsonElement tcpClients = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=mcptcp&groupBy=client", ct);
                    Check.Equal(1, tcpClients.GetProperty("Rows").GetArrayLength(), "one MCP TCP client: " + tcpClients.GetProperty("Rows").ToString());
                    Check.False(AnalyticsTestApi.RowCount(tcpClients, "unknown") > 0, "MCP TCP client name from initialize");
                    for (int i = 0; i < 40; i++) await AnalyticsTestApi.SendAsync(server, HttpMethod.Get, "/v1.0/admin/stats", null, ct, "agent" + i + "/1.0");
                    await SettleAsync(ct);
                    JsonElement capped = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&groupBy=client&limit=1000", ct);
                    Check.True(AnalyticsTestApi.RowCount(capped, AnalyticsRecorder.OtherName) == 41 - AnalyticsRecorder.GetDimensionCap(AnalyticsDimensionKindEnum.Client), "past the cap, (other): 41 names, the rest folded");
                    Check.True(capped.GetProperty("Rows").GetArrayLength() <= AnalyticsRecorder.GetDimensionCap(AnalyticsDimensionKindEnum.Client) + 1, "at most the cap and (other)");
                }
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s => s.Analytics.CaptureClients = false, ct))
                {
                    for (int i = 0; i < 2; i++) await AnalyticsTestApi.SendAsync(server, HttpMethod.Get, "/v1.0/admin/stats", null, ct, "curl/8.4.0");
                    JsonElement off = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=client", ct);
                    Check.Equal(0, off.GetProperty("Rows").GetArrayLength(), "no client names while CaptureClients is off");
                }
            }));

            if (target == TestTargetEnum.Durable) ApplySkips(cases, DurableSkips);
            return new TestSuiteDescriptor(SuiteId, "Analytics API contract and extras (T-ANL-73 to 94)", cases);
        }

        /// <summary>
        /// Cases that do not apply on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>();

        /// <summary>
        /// Cases that apply only on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> DurableSkips { get; } = new Dictionary<string, string>();

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, body, skipReason: skip);
        }

        private static TestCaseDescriptor SchemaCase(string id, string view, string query, string[] fields, string? skip)
        {
            return Case(id, "The " + view + " route returns its documented schema", skip, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    await TrafficAsync(server, ct);
                    JsonElement body = await AnalyticsTestApi.ViewAsync(server, query, ct);
                    foreach (string field in fields)
                    {
                        JsonElement value;
                        Check.True(body.TryGetProperty(field, out value), view + " has " + field + ": " + Trim(body.ToString()));
                    }
                    switch (view)
                    {
                        case "series":
                            JsonElement first = body.GetProperty("Series")[0];
                            Check.Equal(60, first.GetProperty("Points").GetArrayLength(), "60 points an hour");
                            JsonElement point = first.GetProperty("Points")[0];
                            Check.True(point.TryGetProperty("Count", out _), "point fields: " + point.ToString());
                            Check.True(first.TryGetProperty("TotalMeasured", out _) && first.TryGetProperty("BytesMeasured", out _), "measured flags on series groups");
                            break;
                        case "breakdown":
                            JsonElement row = body.GetProperty("Rows")[0];
                            foreach (string f in new string[] { "Value", "Count", "SuccessCount", "ClientErrorCount", "ServerErrorCount", "ErrorRate", "Ttfb", "Total", "BytesIn", "BytesOut", "TotalMeasured", "BytesMeasured" })
                            {
                                Check.True(row.TryGetProperty(f, out _), "row has " + f + ": " + row.ToString());
                            }
                            break;
                        case "histogram":
                            Check.True(body.GetProperty("Count").GetInt64() > 0, "samples");
                            JsonElement bin = body.GetProperty("Bins")[0];
                            Check.True(bin.TryGetProperty("LowerBound", out _) && bin.TryGetProperty("UpperBound", out _) && bin.TryGetProperty("Count", out _), "bin bounds: " + bin.ToString());
                            break;
                        case "live":
                            Check.True(body.GetProperty("Connections").GetArrayLength() >= 1, "connections");
                            break;
                        case "catalog":
                            Check.True(body.GetProperty("Operations").GetArrayLength() >= 1, "operations");
                            Check.Equal(4, body.GetProperty("Tiers").GetArrayLength(), "four tiers");
                            JsonElement container = body.GetProperty("Containers")[0];
                            Check.True(container.TryGetProperty("Id", out _) && container.TryGetProperty("Name", out _), "containers as {Id, Name}");
                            break;
                        case "top-keys":
                            Check.True(body.GetProperty("Keys").GetArrayLength() >= 1, "keys");
                            JsonElement key = body.GetProperty("Keys")[0];
                            foreach (string f in new string[] { "ContainerId", "ContainerName", "Key", "EstimatedCount", "ErrorBound" })
                            {
                                Check.True(key.TryGetProperty(f, out _), "key has " + f);
                            }
                            break;
                    }
                }
            });
        }

        private static async Task TrafficAsync(RestTestServer server, CancellationToken ct)
        {
            string c = AnalyticsTestApi.NewName("api");
            await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
            for (int i = 0; i < 3; i++) await AnalyticsTestApi.PutObjectAsync(server, c, "k" + i, new byte[100], ct);
            for (int i = 0; i < 3; i++) await AnalyticsTestApi.GetObjectAsync(server, c, "k" + i, ct);
            await AnalyticsTestApi.GetObjectAsync(server, c, "missing", ct);
            using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
            {
                for (int i = 0; i < 5; i++) await resp.CommandAsync("SET", "r" + i, "v");
                await resp.CommandAsync("GET", "r1");
            }
            await server.Server.Analytics!.SampleNowAsync(ct);
        }

        private static string ViewQuery(string view)
        {
            switch (view)
            {
                case "series": return "range=hour&protocol=rest";
                case "breakdown": return "range=hour&protocol=rest";
                case "histogram": return "range=hour&protocol=rest";
                case "gauges": return "range=hour&metric=ContainerCount";
                case "slow-requests": return "range=hour";
                case "top-keys": return "range=hour";
                case "catalog": return "range=hour";
                default: return "maxUploads=10";
            }
        }

        private static string QueryAsJson(string query)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                string value = pair.Substring(eq + 1);
                long number;
                bool numeric = Int64.TryParse(value, out number);
                sb.Append(",\"").Append(pair.Substring(0, eq)).Append("\":");
                if (numeric) sb.Append(value);
                else sb.Append('"').Append(value).Append('"');
            }
            return sb.ToString();
        }

        private static void SameBody(string label, JsonElement rest, JsonElement other)
        {
            // The same property set, and the same counts where the view reports them. Times move between calls,
            // so the window and AsOf fields are compared by presence only.
            string[] a = rest.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            string[] b = other.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Check.Equal(String.Join(",", a), String.Join(",", b), label + ": same fields");
            foreach (string field in new string[] { "TotalCount", "Count", "Applicable", "SampleRate", "Metric", "GroupBy", "Mode", "BucketSeconds", "ThresholdMs", "CaptureKeys" })
            {
                JsonElement x;
                JsonElement y;
                if (rest.TryGetProperty(field, out x) && other.TryGetProperty(field, out y)) Check.Equal(x.ToString(), y.ToString(), label + ": " + field);
            }
            foreach (string array in new string[] { "Series", "Rows", "Bins", "Keys", "Entries", "Connections", "Operations", "Containers", "Tiers" })
            {
                JsonElement x;
                JsonElement y;
                if (rest.TryGetProperty(array, out x) && other.TryGetProperty(array, out y) && x.ValueKind == JsonValueKind.Array && y.ValueKind == JsonValueKind.Array)
                {
                    Check.Equal(x.GetArrayLength(), y.GetArrayLength(), label + ": " + array + " length");
                }
            }
            JsonElement totals;
            JsonElement otherTotals;
            if (rest.TryGetProperty("Totals", out totals) && other.TryGetProperty("Totals", out otherTotals))
            {
                Check.Equal(totals.GetProperty("Count").GetInt64(), otherTotals.GetProperty("Count").GetInt64(), label + ": totals");
            }
        }

        private static bool ReferencedHasExample(JsonElement doc, string response)
        {
            int at = response.IndexOf("#/components/schemas/", StringComparison.Ordinal);
            if (at < 0) return false;
            int start = at + "#/components/schemas/".Length;
            int end = response.IndexOf('"', start);
            string name = response.Substring(start, end - start);
            JsonElement schema;
            if (!doc.GetProperty("components").GetProperty("schemas").TryGetProperty(name, out schema)) return false;
            return schema.ToString().Contains("example");
        }

        private static void ApplySkips(List<TestCaseDescriptor> cases, IReadOnlyDictionary<string, string> skips)
        {
            for (int i = 0; i < cases.Count; i++)
            {
                string? reason;
                if (skips.TryGetValue(cases[i].CaseId, out reason)) cases[i] = new TestCaseDescriptor(SuiteId, cases[i].CaseId, cases[i].DisplayName, _ => Task.CompletedTask, skipReason: reason);
            }
        }

        private static AnalyticsSlowRequest Slow(string node, string operation, DateTime created)
        {
            return new AnalyticsSlowRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                NodeId = node,
                CreatedUtc = created,
                Protocol = AnalyticsProtocolEnum.Rest,
                Operation = operation,
                StatusCode = 200,
                TtfbUs = 1000,
                TotalUs = 200000
            };
        }

        private static Task SettleAsync(CancellationToken ct)
        {
            // A query flushes the recorder first unless the last flush is under a second old.
            return Task.Delay(1100, ct);
        }

        private static byte[] Bytes(string s)
        {
            return Encoding.UTF8.GetBytes(s);
        }

        private static async Task<string> SendRawAsync(RawResp resp, params byte[][] args)
        {
            await resp.SendPipelineAsync(new List<byte[][]> { args });
            return await resp.ReadAsync();
        }

        private static string Trim(string s)
        {
            return s.Length > 600 ? s.Substring(0, 600) + "..." : s;
        }

        #endregion
    }
}
