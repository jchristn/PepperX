namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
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
    /// P5 (archive/WARDEN_PLAN.md): every analytics view and the backup list restricted to a set of containers in one
    /// call. Analytics take <c>containers</c> (comma-separated, an array over WebSockets and MCP), backups take
    /// <c>containers</c> on <c>GET /v1.0/backups</c> and <c>Containers</c> on <c>POST /v1.0/backups/enumerate</c>,
    /// the WebSocket <c>BackupList</c> operation, and the MCP <c>pepperx_backup_list</c> tool. At most 1000 names;
    /// more is a 400. Without the filter every route answers as before.
    /// </summary>
    public static class ContainerScopedListsSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not apply on the Memory target (backups are Durable only).
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-CSL-20", "Backups are Durable only" },
            { "T-CSL-21", "Backups are Durable only" },
            { "T-CSL-22", "Backups are Durable only" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "ContainerScopedLists";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite for the Durable target.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? durable = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-CSL-01", "Series, breakdown, and histogram restricted to a set of containers", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    string set = Uri.EscapeDataString(t.A + "," + t.B + "," + t.A + "-missing");

                    JsonElement all = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container&limit=1000", ct);
                    long a = AnalyticsTestApi.RowCount(all, t.A);
                    long b = AnalyticsTestApi.RowCount(all, t.B);
                    long c = AnalyticsTestApi.RowCount(all, t.C);
                    Check.True(a > 0 && b > 0 && c > 0, "every container has traffic: " + a + "/" + b + "/" + c);

                    JsonElement filtered = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container&limit=1000&containers=" + set, ct);
                    Check.Equal(a, AnalyticsTestApi.RowCount(filtered, t.A), "row A unchanged");
                    Check.Equal(b, AnalyticsTestApi.RowCount(filtered, t.B), "row B unchanged");
                    Check.True(AnalyticsTestApi.Row(filtered, t.C) == null, "row C left out");
                    Check.Equal(2, filtered.GetProperty("Rows").GetArrayLength(), "two rows");
                    Check.Equal(a + b, filtered.GetProperty("TotalCount").GetInt64(), "TotalCount of the two");

                    JsonElement series = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&containers=" + set, ct);
                    Check.Equal(a + b, AnalyticsTestApi.TotalCount(series), "series totals of the two");
                    JsonElement single = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&container=" + t.A, ct);
                    Check.Equal(a, AnalyticsTestApi.TotalCount(single), "the single container filter still works");
                    JsonElement both = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&container=" + t.A + "&containers=" + set, ct);
                    Check.Equal(a, AnalyticsTestApi.TotalCount(both), "container and containers both apply");
                    JsonElement disjoint = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&container=" + t.C + "&containers=" + set, ct);
                    Check.Equal(0L, AnalyticsTestApi.TotalCount(disjoint), "container outside containers matches nothing");

                    JsonElement histogram = await AnalyticsTestApi.ViewAsync(server, "histogram?range=hour&containers=" + set, ct);
                    Check.Equal(a + b, histogram.GetProperty("Count").GetInt64(), "histogram counts the two");

                    JsonElement nothing = await AnalyticsTestApi.ViewAsync(server, "series?range=hour&containers=" + t.A + "-nope", ct);
                    Check.Equal(0L, AnalyticsTestApi.TotalCount(nothing), "unknown names match nothing");
                    JsonElement nothingRows = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container&containers=" + t.A + "-nope", ct);
                    Check.Equal(0, nothingRows.GetProperty("Rows").GetArrayLength(), "no rows for unknown names");
                }
            }));

            cases.Add(Case("T-CSL-02", "Gauges, top keys, slow requests, live uploads, and the catalog restricted to a set of containers", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    string set = Uri.EscapeDataString(t.A + "," + t.B);

                    // Gauges: per-container gauges only for the named containers.
                    JsonElement gauges = await AnalyticsTestApi.ViewAsync(server, "gauges?range=hour&metric=ContainerObjects&groupBy=container&containers=" + set, ct);
                    HashSet<string> gaugeContainers = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonElement s in gauges.GetProperty("Series").EnumerateArray())
                    {
                        JsonElement name;
                        if (s.TryGetProperty("ContainerName", out name) && name.ValueKind == JsonValueKind.String) gaugeContainers.Add(name.GetString()!);
                    }
                    Check.True(gaugeContainers.Contains(t.A) && gaugeContainers.Contains(t.B), "gauges of A and B: " + String.Join(",", gaugeContainers));
                    Check.False(gaugeContainers.Contains(t.C), "no gauge of C");

                    // Top keys.
                    JsonElement top = await AnalyticsTestApi.ViewAsync(server, "top-keys?range=hour&limit=1000&containers=" + set, ct);
                    HashSet<string> topContainers = Values(top.GetProperty("Keys"), "ContainerName");
                    Check.True(topContainers.Contains(t.A) && topContainers.Contains(t.B), "top keys of A and B: " + String.Join(",", topContainers));
                    Check.False(topContainers.Contains(t.C), "no top key of C");

                    // Slow requests: rows written to the store against each container.
                    IAnalyticsStore store = server.Server.Analytics!.Store;
                    string node = server.Server.Analytics.NodeId;
                    List<AnalyticsSlowRequest> slow = new List<AnalyticsSlowRequest>();
                    foreach (string name in new string[] { t.A, t.B, t.C, t.C, t.C })
                    {
                        slow.Add(Slow(node, await ContainerIdAsync(server, name, ct), name));
                    }
                    slow.Add(Slow(node, null, null));
                    await store.WriteSlowRequestsAsync(slow, ct);
                    JsonElement slowAll = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=1000", ct);
                    Check.True(slowAll.GetProperty("Entries").GetArrayLength() >= 6, "every slow request without a filter");
                    JsonElement slowSome = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=1000&containers=" + set, ct);
                    HashSet<string> slowContainers = Values(slowSome.GetProperty("Entries"), "ContainerName");
                    Check.Equal(2, slowSome.GetProperty("Entries").GetArrayLength(), "two slow requests: " + slowSome);
                    Check.True(slowContainers.Contains(t.A) && slowContainers.Contains(t.B), "slow requests of A and B");
                    JsonElement slowLimited = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=3&containers=" + Uri.EscapeDataString(t.C), ct);
                    Check.Equal(3, slowLimited.GetProperty("Entries").GetArrayLength(), "the limit counts only the named containers' rows");

                    // Live multipart uploads.
                    await InitiateUploadAsync(server, t.A, ct);
                    await InitiateUploadAsync(server, t.C, ct);
                    JsonElement live = await AnalyticsTestApi.ViewAsync(server, "live?containers=" + set, ct);
                    Check.Equal(1, live.GetProperty("MultipartUploadCount").GetInt32(), "one upload in A and B");
                    Check.Equal(t.A, live.GetProperty("MultipartUploads")[0].GetProperty("ContainerName").GetString(), "the upload of A");
                    JsonElement liveAll = await AnalyticsTestApi.ViewAsync(server, "live", ct);
                    Check.True(liveAll.GetProperty("MultipartUploadCount").GetInt32() >= 2, "both uploads without a filter");

                    // Catalog container list.
                    JsonElement catalog = await AnalyticsTestApi.ViewAsync(server, "catalog?range=hour&containers=" + Uri.EscapeDataString(t.A + "," + t.B + "," + t.A + "-missing"), ct);
                    HashSet<string> listed = Values(catalog.GetProperty("Containers"), "Name");
                    Check.Equal(2, listed.Count, "two containers listed");
                    Check.True(listed.Contains(t.A) && listed.Contains(t.B), "A and B listed");
                    JsonElement catalogAll = await AnalyticsTestApi.ViewAsync(server, "catalog?range=hour", ct);
                    Check.True(Values(catalogAll.GetProperty("Containers"), "Name").Contains(t.C), "every container without a filter");
                }
            }));

            cases.Add(Case("T-CSL-03", "Analytics containers: 1000 names in one GET, more is a 400, and incompatible filters are refused", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    List<string> names = new List<string>();
                    for (int i = 0; i < 998; i++) names.Add("tenant-container-" + i.ToString("D4") + "-of-a-realistic-length");
                    names.Add(t.A);
                    names.Add(t.B);
                    string thousand = String.Join(",", names);
                    JsonElement rows = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container&containers=" + thousand, ct);
                    Check.Equal(2, rows.GetProperty("Rows").GetArrayLength(), "1000 names in one call: the two that exist");

                    names.Add("one-too-many");
                    JsonElement tooMany = await AnalyticsTestApi.GetJsonAsync(server, AnalyticsTestApi.Prefix + "series?range=hour&containers=" + String.Join(",", names), 400, ct);
                    Check.Equal("BadRequest", tooMany.GetProperty("Error").GetString(), "too many names");
                    Check.True(tooMany.ToString().Contains("1000"), "the message names the limit: " + tooMany);

                    string[] bad = new string[]
                    {
                        "series?range=hour&containers=" + t.A + "&operation=GET",
                        "breakdown?range=hour&containers=" + t.A + "&groupBy=client",
                        "breakdown?range=hour&containers=" + t.A + "&groupBy=statusCode",
                        "series?range=hour&containers=" + t.A + "&excludeStatus=404",
                        "histogram?range=hour&containers=" + t.A + "&measure=ttfb"
                    };
                    foreach (string view in bad)
                    {
                        JsonElement e = await AnalyticsTestApi.GetJsonAsync(server, AnalyticsTestApi.Prefix + view, 400, ct);
                        Check.Equal("BadRequest", e.GetProperty("Error").GetString(), view);
                    }
                }
            }));

            cases.Add(Case("T-CSL-03b", "Analytics containers: a filter that matches no container answers empty for every grouping and measure; a dimension grouping is never narrowed silently", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    const string none = "no-such-container-anywhere";
                    string[] empty = new string[]
                    {
                        "series?range=hour&containers=" + none,
                        "series?range=hour&containers=" + none + "&groupBy=statusClass",
                        "series?range=hour&containers=" + none + "&groupBy=operation&operation=GET",
                        "series?range=hour&containers=" + none + "&excludeStatus=404",
                        "breakdown?range=hour&containers=" + none,
                        "breakdown?range=hour&containers=" + none + "&groupBy=operation",
                        "breakdown?range=hour&containers=" + none + "&groupBy=commandFamily",
                        "breakdown?range=hour&containers=" + none + "&groupBy=statusCode",
                        "breakdown?range=hour&containers=" + none + "&groupBy=client",
                        "breakdown?range=hour&containers=" + none + "&groupBy=errorKind",
                        "histogram?range=hour&containers=" + none + "&measure=ttfb",
                        "slow-requests?range=hour&containers=" + none,
                        "top-keys?range=hour&containers=" + none
                    };
                    foreach (string view in empty)
                    {
                        JsonElement e = await AnalyticsTestApi.ViewAsync(server, view, ct);
                        JsonElement value;
                        if (e.TryGetProperty("Totals", out value)) Check.Equal(0L, value.GetProperty("Count").GetInt64(), view + ": nothing counted");
                        if (e.TryGetProperty("TotalCount", out value)) Check.Equal(0L, value.GetInt64(), view + ": nothing counted");
                        if (e.TryGetProperty("Rows", out value)) Check.Equal(0, value.GetArrayLength(), view + ": no rows");
                        if (e.TryGetProperty("Entries", out value)) Check.Equal(0, value.GetArrayLength(), view + ": no entries");
                        if (e.TryGetProperty("Keys", out value)) Check.Equal(0, value.GetArrayLength(), view + ": no keys");
                    }

                    // The single container filter cannot narrow dimension counts either: refused, not answered node-wide.
                    foreach (string groupBy in new string[] { "statusCode", "client", "errorKind" })
                    {
                        JsonElement e = await AnalyticsTestApi.GetJsonAsync(server, AnalyticsTestApi.Prefix + "breakdown?range=hour&container=" + t.A + "&groupBy=" + groupBy, 400, ct);
                        Check.Equal("BadRequest", e.GetProperty("Error").GetString(), "container with groupBy=" + groupBy);
                    }
                }
            }));

            cases.Add(Case("T-CSL-04", "Analytics containers over WebSockets and MCP", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    JsonElement all = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=container&limit=1000", ct);
                    long a = AnalyticsTestApi.RowCount(all, t.A);
                    long b = AnalyticsTestApi.RowCount(all, t.B);

                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        JsonElement arr = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"c1\",\"Operation\":\"Analytics\",\"Body\":{\"View\":\"Series\",\"Range\":\"hour\",\"Containers\":[\"" + t.A + "\",\"" + t.B + "\"]}}", ct);
                        Check.Equal(200, arr.GetProperty("StatusCode").GetInt32(), "array form: " + arr);
                        Check.Equal(a + b, AnalyticsTestApi.TotalCount(arr.GetProperty("Result")), "array form totals");
                        JsonElement joined = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"c2\",\"Operation\":\"Analytics\",\"Body\":{\"View\":\"Series\",\"Range\":\"hour\",\"Containers\":\"" + t.A + "\"}}", ct);
                        Check.Equal(a, AnalyticsTestApi.TotalCount(joined.GetProperty("Result")), "string form totals");
                        List<string> many = new List<string>();
                        for (int i = 0; i < 1001; i++) many.Add("n" + i);
                        JsonElement big = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"c3\",\"Operation\":\"Analytics\",\"Body\":{\"View\":\"Series\",\"Range\":\"hour\",\"Containers\":" + JsonSerializer.Serialize(many) + "}}", ct);
                        Check.Equal(400, big.GetProperty("StatusCode").GetInt32(), "too many over WebSockets");
                    }

                    string raw = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_analytics", "{\"view\":\"breakdown\",\"range\":\"hour\",\"groupBy\":\"container\",\"containers\":[\"" + t.B + "\"]}", ct);
                    Check.False(raw.Contains("\"isError\":true"), "MCP succeeds: " + raw);
                    JsonElement mcp = AnalyticsTestApi.McpResult(raw);
                    Check.Equal(1, mcp.GetProperty("Rows").GetArrayLength(), "one row over MCP");
                    Check.Equal(b, AnalyticsTestApi.RowCount(mcp, t.B), "row B over MCP");
                }
            }));

            cases.Add(Case("T-CSL-20", "Every container backup records its container; GET and POST list backups of a set of containers", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    List<string> mine = new List<string>();
                    mine.Add(await BackupAsync(server, t.A, ct));
                    mine.Add(await BackupAsync(server, t.A, ct));
                    mine.Add(await BackupAsync(server, t.B, ct));
                    string other = await BackupAsync(server, t.C, ct);
                    string node = await BackupAsync(server, null, ct);

                    // P5.2: every container backup carries its container id and name.
                    JsonElement everything = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/backups?maxResults=1000", 200, ct);
                    int containerBackups = 0;
                    foreach (JsonElement backup in everything.GetProperty("Objects").EnumerateArray())
                    {
                        if (backup.GetProperty("Id").GetString() == node) continue;
                        containerBackups++;
                        Check.False(String.IsNullOrEmpty(backup.GetProperty("ContainerId").GetString()), "container id recorded");
                        Check.False(String.IsNullOrEmpty(backup.GetProperty("ContainerName").GetString()), "container name recorded");
                    }
                    Check.Equal(4, containerBackups, "four container backups");
                    Check.Equal(5L, everything.GetProperty("TotalRecords").GetInt64(), "no filter lists every backup");

                    JsonElement get = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/backups?containers=" + Uri.EscapeDataString(t.A + "," + t.B + ",nobody-here"), 200, ct);
                    HashSet<string> ids = Values(get.GetProperty("Objects"), "Id");
                    Check.Equal(3, ids.Count, "three backups of A and B");
                    foreach (string id in mine) Check.True(ids.Contains(id), "has " + id);
                    Check.False(ids.Contains(other), "not C's");
                    Check.False(ids.Contains(node), "not the node backup");
                    Check.Equal(3L, get.GetProperty("TotalRecords").GetInt64(), "TotalRecords");

                    JsonElement both = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/backups?container=" + t.A + "&containers=" + Uri.EscapeDataString(t.A + "," + t.B), 200, ct);
                    Check.Equal(2, both.GetProperty("Objects").GetArrayLength(), "container and containers both apply");

                    // POST form pages by token.
                    HashSet<string> paged = new HashSet<string>(StringComparer.Ordinal);
                    string? token = null;
                    int pages = 0;
                    do
                    {
                        string tokenJson = token == null ? "null" : "\"" + token + "\"";
                        JsonElement page = await PostJsonAsync(server, "/v1.0/backups/enumerate", "{\"MaxResults\":2,\"ContinuationToken\":" + tokenJson + ",\"Containers\":[\"" + t.A + "\",\"" + t.B + "\"]}", 200, ct);
                        foreach (string id in Values(page.GetProperty("Objects"), "Id")) Check.True(paged.Add(id), "no repeats");
                        token = page.GetProperty("EndOfResults").GetBoolean() ? null : page.GetProperty("ContinuationToken").GetString();
                        pages++;
                    }
                    while (token != null && pages < 10);
                    Check.Equal(2, pages, "two pages of two");
                    Check.Equal(3, paged.Count, "three backups across the pages");

                    JsonElement none = await PostJsonAsync(server, "/v1.0/backups/enumerate", "{\"Containers\":[\"nobody-here\"]}", 200, ct);
                    Check.Equal(0, none.GetProperty("Objects").GetArrayLength(), "unknown names match nothing");
                    JsonElement empty = await PostJsonAsync(server, "/v1.0/backups/enumerate", "{}", 200, ct);
                    Check.Equal(5L, empty.GetProperty("TotalRecords").GetInt64(), "an empty body lists every backup");
                }
            }));

            cases.Add(Case("T-CSL-21", "Backup list containers over WebSockets and MCP", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    string a = await BackupAsync(server, t.A, ct);
                    string b = await BackupAsync(server, t.B, ct);
                    await BackupAsync(server, t.C, ct);

                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        JsonElement env = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"b1\",\"Operation\":\"BackupList\",\"Body\":{\"Containers\":[\"" + t.A + "\",\"" + t.B + "\"]}}", ct);
                        Check.Equal(200, env.GetProperty("StatusCode").GetInt32(), "WebSocket status: " + env);
                        HashSet<string> ids = Values(env.GetProperty("Result").GetProperty("Objects"), "Id");
                        Check.Equal(2, ids.Count, "two over WebSockets");
                        Check.True(ids.Contains(a) && ids.Contains(b), "A and B over WebSockets");
                    }

                    string raw = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_backup_list", "{\"containers\":[\"" + t.B + "\"]}", ct);
                    Check.False(raw.Contains("\"isError\":true"), "MCP succeeds: " + raw);
                    HashSet<string> mcp = Values(AnalyticsTestApi.McpResult(raw).GetProperty("Objects"), "Id");
                    Check.Equal(1, mcp.Count, "one over MCP");
                    Check.True(mcp.Contains(b), "B over MCP");
                }
            }));

            cases.Add(Case("T-CSL-22", "Backup list: 1000 names in one call, more is a 400 on every surface", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    ContainerTrio t = await TrafficAsync(server, ct);
                    string a = await BackupAsync(server, t.A, ct);
                    List<string> names = new List<string>();
                    for (int i = 0; i < 999; i++) names.Add("tenant-container-" + i.ToString("D4") + "-of-a-realistic-length");
                    names.Add(t.A);
                    JsonElement ok = await PostJsonAsync(server, "/v1.0/backups/enumerate", "{\"Containers\":" + JsonSerializer.Serialize(names) + "}", 200, ct);
                    Check.Equal(1, ok.GetProperty("Objects").GetArrayLength(), "1000 names over POST");
                    Check.Equal(a, ok.GetProperty("Objects")[0].GetProperty("Id").GetString(), "the backup of A");
                    JsonElement okGet = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/backups?containers=" + String.Join(",", names), 200, ct);
                    Check.Equal(1, okGet.GetProperty("Objects").GetArrayLength(), "1000 names over GET");

                    names.Add("one-too-many");
                    string json = JsonSerializer.Serialize(names);
                    JsonElement post = await PostJsonAsync(server, "/v1.0/backups/enumerate", "{\"Containers\":" + json + "}", 400, ct);
                    Check.Equal("BadRequest", post.GetProperty("Error").GetString(), "POST too many");
                    Check.True(post.ToString().Contains("1000"), "the message names the limit: " + post);
                    JsonElement get = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/backups?containers=" + String.Join(",", names), 400, ct);
                    Check.Equal("BadRequest", get.GetProperty("Error").GetString(), "GET too many");
                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        JsonElement env = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"b2\",\"Operation\":\"BackupList\",\"Body\":{\"Containers\":" + json + "}}", ct);
                        Check.Equal(400, env.GetProperty("StatusCode").GetInt32(), "WebSocket too many");
                    }
                    string raw = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_backup_list", "{\"containers\":" + json + "}", ct);
                    Check.True(raw.Contains("\"isError\":true"), "MCP too many is an error");
                }
            }));

            cases.Add(Case("T-CSL-23", "Memory mode answers the backup list with containers as it does without: 409", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    int expected = TestTarget.Current == TestTargetEnum.Memory ? 409 : 200;
                    await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/backups", expected, ct);
                    await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/backups?containers=a-b-c", expected, ct);
                    await PostJsonAsync(server, "/v1.0/backups/enumerate", "{\"Containers\":[\"a-b-c\"]}", expected, ct);
                }
            }));

            return new TestSuiteDescriptor(SuiteId, "Container filters on analytics and backups (P5)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, body, skipReason: skip);
        }

        private static async Task<ContainerTrio> TrafficAsync(RestTestServer server, CancellationToken ct)
        {
            ContainerTrio t = new ContainerTrio(AnalyticsTestApi.NewName("csa"), AnalyticsTestApi.NewName("csb"), AnalyticsTestApi.NewName("csc"));
            int n = 2;
            foreach (string c in new string[] { t.A, t.B, t.C })
            {
                await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                for (int i = 0; i < n; i++) await AnalyticsTestApi.PutObjectAsync(server, c, "k" + i, new byte[50], ct);
                for (int i = 0; i < n; i++) await AnalyticsTestApi.GetObjectAsync(server, c, "k" + i, ct);
                n++;
            }
            await server.Server.Analytics!.SampleNowAsync(ct);
            // A query flushes the recorder first unless the last flush is under a second old.
            await Task.Delay(1100, ct);
            return t;
        }

        private static async Task<string> ContainerIdAsync(RestTestServer server, string name, CancellationToken ct)
        {
            JsonElement c = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/containers/" + name, 200, ct);
            return c.GetProperty("Id").GetString()!;
        }

        private static AnalyticsSlowRequest Slow(string node, string? containerId, string? containerName)
        {
            return new AnalyticsSlowRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                NodeId = node,
                CreatedUtc = DateTime.UtcNow.AddMinutes(-1),
                Protocol = AnalyticsProtocolEnum.Rest,
                Operation = "GET /v1.0/containers/{container}/object",
                ContainerId = containerId,
                ContainerName = containerName,
                StatusCode = 200,
                TtfbUs = 1000,
                TotalUs = 200000
            };
        }

        private static async Task InitiateUploadAsync(RestTestServer server, string container, CancellationToken ct)
        {
            KeyValuePair<int, string> reply = await AnalyticsTestApi.SendAsync(server, HttpMethod.Post, "/v1.0/containers/" + container + "/multipart-uploads?key=big", null, ct);
            Check.Equal(201, reply.Key, "upload initiated in " + container + ": " + reply.Value);
        }

        private static async Task<string> BackupAsync(RestTestServer server, string? container, CancellationToken ct)
        {
            string body = container == null ? "{}" : "{\"Container\":\"" + container + "\"}";
            JsonElement backup = await PostJsonAsync(server, "/v1.0/backups", body, 201, ct);
            return backup.GetProperty("Id").GetString()!;
        }

        private static async Task<JsonElement> PostJsonAsync(RestTestServer server, string path, string body, int status, CancellationToken ct)
        {
            using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await server.Client.PostAsync(path, content, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, "POST " + path + ": " + (text.Length > 400 ? text.Substring(0, 400) : text));
                using (JsonDocument doc = JsonDocument.Parse(text.Length == 0 ? "{}" : text))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        private static HashSet<string> Values(JsonElement array, string property)
        {
            HashSet<string> values = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement e in array.EnumerateArray())
            {
                JsonElement v;
                if (e.TryGetProperty(property, out v) && v.ValueKind == JsonValueKind.String) values.Add(v.GetString()!);
            }
            return values;
        }

        #endregion
    }
}
