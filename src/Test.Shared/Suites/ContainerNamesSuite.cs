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
    using Touchstone.Core;

    /// <summary>
    /// P2 (archive/WARDEN_PLAN.md): container enumeration by a list of names on <c>POST /v1.0/containers/enumerate</c>,
    /// <c>GET /v1.0/containers?names=</c>, the WebSocket <c>ContainerEnumerate</c> operation, and the MCP
    /// <c>pepperx_container_enumerate</c> tool: exact matches only, unknown names skipped, paging and ordering
    /// as for any filter, at most 1000 names (more is a 400), and a page of 1000 named containers in one call.
    /// </summary>
    public static class ContainerNamesSuite
    {
        #region Private-Members

        private const string SuiteId = "ContainerNames";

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

            cases.Add(Case("T-CNF-01", "Names returns exactly the named containers and skips unknown names", durable, async ct =>
            {
                await using (RestTestServer server = await StartAsync(ct))
                {
                    string stem = AnalyticsTestApi.NewName("cnf");
                    List<string> created = await CreateManyAsync(server, stem, 5, ct);
                    string other = stem + "-other";
                    await AnalyticsTestApi.CreateContainerAsync(server, other, ct);

                    string body = "{\"Names\":[\"" + created[0] + "\",\"" + created[2] + "\",\"" + created[4] + "\",\"" + stem + "-missing\",\"" + created[2] + "\"],\"Ordering\":\"KeyAscending\"}";
                    JsonElement page = await PostEnumerateAsync(server, body, 200, ct);
                    List<string> names = Names(page);
                    Check.Equal(3, names.Count, "three containers come back");
                    Check.Equal(created[0], names[0], "first in name order");
                    Check.Equal(created[2], names[1], "second in name order");
                    Check.Equal(created[4], names[2], "third in name order");
                    Check.Equal(3L, page.GetProperty("TotalRecords").GetInt64(), "TotalRecords counts the existing named containers");
                    Check.True(page.GetProperty("EndOfResults").GetBoolean(), "one page");

                    JsonElement prefixed = await PostEnumerateAsync(server, "{\"Names\":[\"" + created[1] + "\",\"" + other + "\"],\"Prefix\":\"" + stem + "-0\"}", 200, ct);
                    List<string> both = Names(prefixed);
                    Check.Equal(1, both.Count, "Names and Prefix combine");
                    Check.Equal(created[1], both[0], "the prefixed name");

                    JsonElement none = await PostEnumerateAsync(server, "{\"Names\":[\"" + stem + "-nope\"]}", 200, ct);
                    Check.Equal(0, none.GetProperty("Objects").GetArrayLength(), "an unknown name alone matches nothing");
                    Check.Equal(0L, none.GetProperty("TotalRecords").GetInt64(), "TotalRecords is zero");

                    JsonElement all = await PostEnumerateAsync(server, "{\"Names\":[],\"MaxResults\":1000}", 200, ct);
                    Check.True(Names(all).Contains(other), "an empty Names list does not filter");
                }
            }));

            cases.Add(Case("T-CNF-02", "Names pages by skip and by token, in every ordering", durable, async ct =>
            {
                await using (RestTestServer server = await StartAsync(ct))
                {
                    string stem = AnalyticsTestApi.NewName("cnp");
                    List<string> created = await CreateManyAsync(server, stem, 7, ct);
                    await AnalyticsTestApi.CreateContainerAsync(server, stem + "-zzz", ct);
                    string namesJson = JsonSerializer.Serialize(created);

                    List<string> ascending = new List<string>(created);
                    ascending.Sort(StringComparer.Ordinal);
                    List<string> descending = new List<string>(ascending);
                    descending.Reverse();

                    // By skip, name order.
                    List<string> bySkip = new List<string>();
                    for (int skip = 0; skip < 9; skip += 3)
                    {
                        JsonElement page = await PostEnumerateAsync(server, "{\"Names\":" + namesJson + ",\"MaxResults\":3,\"Skip\":" + skip + ",\"Ordering\":\"KeyAscending\"}", 200, ct);
                        Check.Equal(7L, page.GetProperty("TotalRecords").GetInt64(), "TotalRecords at skip " + skip);
                        bySkip.AddRange(Names(page));
                    }
                    Check.Equal(String.Join(",", ascending), String.Join(",", bySkip), "skip pages cover the names in order");

                    JsonElement desc = await PostEnumerateAsync(server, "{\"Names\":" + namesJson + ",\"MaxResults\":1000,\"Ordering\":\"KeyDescending\"}", 200, ct);
                    Check.Equal(String.Join(",", descending), String.Join(",", Names(desc)), "KeyDescending");

                    // By token, creation order both ways.
                    foreach (string ordering in new string[] { "CreatedAscending", "CreatedDescending" })
                    {
                        List<string> byToken = new List<string>();
                        string? token = null;
                        int pages = 0;
                        do
                        {
                            string tokenJson = token == null ? "null" : "\"" + token + "\"";
                            JsonElement page = await PostEnumerateAsync(server, "{\"Names\":" + namesJson + ",\"MaxResults\":3,\"Ordering\":\"" + ordering + "\",\"ContinuationToken\":" + tokenJson + "}", 200, ct);
                            byToken.AddRange(Names(page));
                            token = page.GetProperty("EndOfResults").GetBoolean() ? null : page.GetProperty("ContinuationToken").GetString();
                            pages++;
                        }
                        while (token != null && pages < 10);
                        Check.Equal(3, pages, ordering + ": three pages");
                        Check.Equal(7, byToken.Count, ordering + ": every named container once");
                        HashSet<string> distinct = new HashSet<string>(byToken, StringComparer.Ordinal);
                        Check.Equal(7, distinct.Count, ordering + ": no repeats");
                        foreach (string name in created) Check.True(distinct.Contains(name), ordering + ": has " + name);
                    }
                }
            }));

            cases.Add(Case("T-CNF-03", "GET names= equals POST Names", durable, async ct =>
            {
                await using (RestTestServer server = await StartAsync(ct))
                {
                    string stem = AnalyticsTestApi.NewName("cng");
                    List<string> created = await CreateManyAsync(server, stem, 4, ct);
                    await AnalyticsTestApi.CreateContainerAsync(server, stem + "-other", ct);
                    string list = created[0] + "," + created[1] + ", " + created[3];
                    JsonElement get = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/containers?names=" + Uri.EscapeDataString(list) + "&order=KeyAscending", 200, ct);
                    JsonElement post = await PostEnumerateAsync(server, "{\"Names\":[\"" + created[0] + "\",\"" + created[1] + "\",\"" + created[3] + "\"],\"Ordering\":\"KeyAscending\"}", 200, ct);
                    Check.Equal(String.Join(",", Names(post)), String.Join(",", Names(get)), "same containers in the same order");
                    Check.Equal(3, Names(get).Count, "three containers");
                }
            }));

            cases.Add(Case("T-CNF-04", "More than 1000 names is a 400 on REST, WebSocket, and MCP", durable, async ct =>
            {
                await using (RestTestServer server = await StartAsync(ct))
                {
                    List<string> names = new List<string>();
                    for (int i = 0; i < 1001; i++) names.Add("n" + i.ToString("D4"));
                    string namesJson = JsonSerializer.Serialize(names);

                    JsonElement post = await PostEnumerateAsync(server, "{\"Names\":" + namesJson + "}", 400, ct);
                    Check.Equal("BadRequest", post.GetProperty("Error").GetString(), "POST error code");
                    Check.True(post.ToString().Contains("1000"), "the message names the limit: " + post);

                    JsonElement get = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/containers?names=" + String.Join(",", names), 400, ct);
                    Check.Equal("BadRequest", get.GetProperty("Error").GetString(), "GET error code");

                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        JsonElement env = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"big\",\"Operation\":\"ContainerEnumerate\",\"Body\":{\"Names\":" + namesJson + "}}", ct);
                        Check.Equal(400, env.GetProperty("StatusCode").GetInt32(), "WebSocket status: " + env);
                    }

                    string raw = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_container_enumerate", "{\"names\":" + namesJson + "}", ct);
                    Check.True(raw.Contains("\"isError\":true"), "MCP is an error: " + Trim(raw));
                    Check.True(raw.Contains("1000"), "MCP names the limit: " + Trim(raw));

                    List<string> exactly = new List<string>(names);
                    exactly.RemoveAt(0);
                    JsonElement ok = await PostEnumerateAsync(server, "{\"Names\":" + JsonSerializer.Serialize(exactly) + "}", 200, ct);
                    Check.Equal(0, ok.GetProperty("Objects").GetArrayLength(), "exactly 1000 names is accepted");
                }
            }));

            cases.Add(Case("T-CNF-05", "One call returns a page of 1000 named containers", durable, async ct =>
            {
                await using (RestTestServer server = await StartAsync(ct))
                {
                    string stem = AnalyticsTestApi.NewName("cnk");
                    List<string> created = await CreateManyAsync(server, stem, 1000, ct);
                    await AnalyticsTestApi.CreateContainerAsync(server, stem + "-other", ct);
                    JsonElement page = await PostEnumerateAsync(server, "{\"Names\":" + JsonSerializer.Serialize(created) + ",\"MaxResults\":1000}", 200, ct);
                    List<string> names = Names(page);
                    Check.Equal(1000, names.Count, "1000 containers in one page");
                    Check.True(page.GetProperty("EndOfResults").GetBoolean(), "no more pages");
                    Check.Equal(1000L, page.GetProperty("TotalRecords").GetInt64(), "TotalRecords");
                    HashSet<string> distinct = new HashSet<string>(names, StringComparer.Ordinal);
                    foreach (string name in created) Check.True(distinct.Contains(name), "has " + name);
                    Check.False(distinct.Contains(stem + "-other"), "the unnamed container is left out");
                }
            }));

            cases.Add(Case("T-CNF-06", "WebSocket ContainerEnumerate and MCP pepperx_container_enumerate take names", durable, async ct =>
            {
                await using (RestTestServer server = await StartAsync(ct))
                {
                    string stem = AnalyticsTestApi.NewName("cnw");
                    List<string> created = await CreateManyAsync(server, stem, 3, ct);
                    await AnalyticsTestApi.CreateContainerAsync(server, stem + "-other", ct);
                    string namesJson = "[\"" + created[0] + "\",\"" + created[2] + "\"]";

                    using (ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct))
                    {
                        JsonElement env = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"n1\",\"Operation\":\"ContainerEnumerate\",\"Body\":{\"Names\":" + namesJson + ",\"Ordering\":\"KeyAscending\"}}", ct);
                        Check.Equal(200, env.GetProperty("StatusCode").GetInt32(), "WebSocket status: " + env);
                        List<string> names = Names(env.GetProperty("Result"));
                        Check.Equal(created[0] + "," + created[2], String.Join(",", names), "WebSocket returns the named containers");
                    }

                    string raw = await AnalyticsTestApi.McpHttpAsync(server, "pepperx_container_enumerate", "{\"names\":" + namesJson + ",\"maxResults\":10}", ct);
                    Check.False(raw.Contains("\"isError\":true"), "MCP succeeds: " + Trim(raw));
                    List<string> mcp = Names(AnalyticsTestApi.McpResult(raw));
                    mcp.Sort(StringComparer.Ordinal);
                    Check.Equal(created[0] + "," + created[2], String.Join(",", mcp), "MCP returns the named containers");
                }
            }));

            return new TestSuiteDescriptor(SuiteId, "Container enumeration by name list (P2)", cases);
        }

        /// <summary>
        /// Build the suite for a target (the Memory build is for <c>TestTarget.Retarget</c>).
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            return TestTarget.Retarget(Build(), target);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, body, skipReason: skip);
        }

        private static Task<RestTestServer> StartAsync(CancellationToken ct)
        {
            return RestTestServer.StartAsync(TestTarget.Current, false, false, true, true, null, ct);
        }

        private static async Task<List<string>> CreateManyAsync(RestTestServer server, string stem, int count, CancellationToken ct)
        {
            List<string> names = new List<string>();
            for (int i = 0; i < count; i++) names.Add(stem + "-" + i.ToString("D4"));
            int next = 0;
            List<Task> workers = new List<Task>();
            for (int w = 0; w < 8; w++)
            {
                workers.Add(Task.Run(async () =>
                {
                    while (true)
                    {
                        int index = Interlocked.Increment(ref next) - 1;
                        if (index >= names.Count) return;
                        await AnalyticsTestApi.CreateContainerAsync(server, names[index], ct).ConfigureAwait(false);
                    }
                }, ct));
            }
            await Task.WhenAll(workers).ConfigureAwait(false);
            return names;
        }

        private static async Task<JsonElement> PostEnumerateAsync(RestTestServer server, string body, int status, CancellationToken ct)
        {
            using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await server.Client.PostAsync("/v1.0/containers/enumerate", content, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, "POST /v1.0/containers/enumerate: " + Trim(text));
                using (JsonDocument doc = JsonDocument.Parse(text.Length == 0 ? "{}" : text))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        private static List<string> Names(JsonElement page)
        {
            List<string> names = new List<string>();
            foreach (JsonElement c in page.GetProperty("Objects").EnumerateArray()) names.Add(c.GetProperty("Name").GetString() ?? String.Empty);
            return names;
        }

        private static string Trim(string text)
        {
            return text.Length > 400 ? text.Substring(0, 400) : text;
        }

        #endregion
    }
}
