namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using Touchstone.Core;

    /// <summary>
    /// Every list of storage administration pages the same way (archive/STORAGE_BACKEND_PLAN.md, ST16.2): rows that were all created in
    /// the same instant, read by skip and by token, in each order, with GET and with POST.
    /// </summary>
    public static class StorageEnumerationSuite
    {
        private const string _Suite = "StorageEnumeration";
        private const string _Base = "/v1.0/admin/storage/";
        private const int _Rows = 7;

        private const string _Seed = @"
            INSERT INTO storage_nodes (id, hostname, address, backend, zone, rack, host, created_utc)
                SELECT 'stn_same' || i, 'same' || i, 'http://127.0.0.1:1', 'Disk', 'default', 'default', 'same' || i, @p0 FROM generate_series(1, 7) i;
            INSERT INTO storage_volumes (id, storage_node_id, path, total_bytes, free_bytes, created_utc)
                SELECT 'vol_same' || i, 'stn_same' || i, '/same' || i, 1000, 1000 - i, @p0 FROM generate_series(1, 7) i;
            INSERT INTO protection_policies (id, name, scheme, copies, min_write_shards, domain_level, chunk_bytes, created_utc)
                SELECT 'pol_same' || i, 'same' || i, 'Replication', 1, 1, 'Host', 1048576, @p0 FROM generate_series(1, 7) i;
            INSERT INTO storage_jobs (id, kind, reason, state, created_utc, completed_utc)
                SELECT 'job_same' || i, 'Drain', 'OperatorRequest', 'Completed', @p0, @p0 FROM generate_series(1, 7) i;
            INSERT INTO rebalance_plans (id, state, tolerance_percent, created_utc, completed_utc)
                SELECT 'rbp_same' || i, 'Completed', 5, @p0, @p0 FROM generate_series(1, 7) i;
            INSERT INTO rebalance_moves (id, plan_id, extent_id, shard_index, generation, source_volume_id, destination_volume_id, size_bytes, state, created_utc)
                SELECT 'rbm_same' || i, 'rbp_same1', 'ext_same' || i, 0, 1, 'vol_same1', 'vol_same2', 10, 'Completed', @p0 FROM generate_series(1, 7) i;
            INSERT INTO orphan_shards (storage_node_id, volume_id, extent_id, shard_index, generation, size_bytes, last_write_utc, found_utc)
                SELECT 'stn_same1', 'vol_same1', 'ext_same' || i, 0, 1, 10, @p0, @p0 FROM generate_series(1, 7) i;";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestSuiteDescriptor(_Suite, "Paging of storage administration (ST16.2)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(_Suite, "All", "Every list pages by skip and by token without a row lost or repeated, in every order", AllAsync, skipReason: skip)
            });
        }

        private static async Task AllAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, false, false, false, null, ct).ConfigureAwait(false))
            {
                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(server.Settings!.Database, null, ct).ConfigureAwait(false))
                    await DurableTestHelper.ExecAsync(db, _Seed, ct, DateTime.UtcNow.AddDays(-30)).ConfigureAwait(false);

                // The path, and whether its rows have names to order by.
                await ListAsync(server, "/v1.0/admin/cluster", true, ct).ConfigureAwait(false);
                await ListAsync(server, _Base + "nodes", true, ct).ConfigureAwait(false);
                await ListAsync(server, _Base + "volumes", false, ct).ConfigureAwait(false);
                await ListAsync(server, _Base + "policies", true, ct).ConfigureAwait(false);
                await ListAsync(server, _Base + "jobs", false, ct).ConfigureAwait(false);
                await ListAsync(server, _Base + "rebalance/plans", false, ct).ConfigureAwait(false);
                await ListAsync(server, _Base + "rebalance/plans/rbp_same1/moves", false, ct).ConfigureAwait(false);
                await ListAsync(server, _Base + "orphans", false, ct).ConfigureAwait(false);
            }
        }

        private static async Task ListAsync(RestTestServer server, string path, bool hasNames, CancellationToken ct)
        {
            JsonElement whole = await GetAsync(server, path + "?maxResults=5000", ct).ConfigureAwait(false);
            Check.Equal(1000, whole.GetProperty("MaxResults").GetInt32(), "at most 1000 of " + path);
            int total = whole.GetProperty("TotalRecords").GetInt32();
            Check.True(total >= _Rows, "rows of " + path + ": " + total);
            Check.Equal(total, Keys(whole).Count, "all of " + path);

            List<string> orders = new List<string> { "CreatedAscending", "CreatedDescending" };
            if (hasNames) orders.AddRange(new string[] { "KeyAscending", "KeyDescending" });
            Dictionary<string, List<string>> read = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string order in orders)
            {
                string query = path + "?ordering=" + order + "&maxResults=3";
                List<string> bySkip = new List<string>();
                for (int skip = 0; skip < total; skip += 3)
                {
                    JsonElement page = await GetAsync(server, query + "&skip=" + skip, ct).ConfigureAwait(false);
                    Check.Equal(total, page.GetProperty("TotalRecords").GetInt32(), "total of " + query);
                    Check.Equal(Math.Max(0, total - skip - 3), page.GetProperty("RecordsRemaining").GetInt32(), "remaining of " + query + " after " + skip);
                    Check.Equal(skip + 3 >= total, page.GetProperty("EndOfResults").GetBoolean(), "end of " + query + " after " + skip);
                    bySkip.AddRange(Keys(page));
                }
                Check.Equal(total, bySkip.Distinct().Count(), "different rows of " + query);
                Check.Equal(total, bySkip.Count, "rows of " + query);
                read[order] = bySkip;

                JsonElement first = await GetAsync(server, query, ct).ConfigureAwait(false);
                if (!order.StartsWith("Key", StringComparison.Ordinal))
                {
                    List<string> byToken = new List<string>();
                    JsonElement page = first;
                    while (true)
                    {
                        byToken.AddRange(Keys(page));
                        if (page.GetProperty("EndOfResults").GetBoolean()) break;
                        Check.True(byToken.Count < total, "tokens of " + query + " come to an end");
                        page = await GetAsync(server, query + "&continuationToken=" + Uri.EscapeDataString(page.GetProperty("ContinuationToken").GetString()!), ct).ConfigureAwait(false);
                    }
                    Check.Equal(String.Join(",", bySkip), String.Join(",", byToken), "tokens and skip agree on " + query);
                }
                JsonElement posted = await SendAsync(server, "POST", path + "/enumerate", "{\"Ordering\":\"" + order + "\",\"MaxResults\":3}", ct).ConfigureAwait(false);
                Check.Equal(String.Join(",", Keys(first)), String.Join(",", Keys(posted)), "GET and POST agree on " + query);
            }
            Check.Equal(String.Join(",", read["CreatedAscending"]), String.Join(",", Enumerable.Reverse(read["CreatedDescending"])), "one order is the other backwards for " + path);

            JsonElement beyond = await GetAsync(server, path + "?skip=100000", ct).ConfigureAwait(false);
            Check.True(Keys(beyond).Count == 0 && beyond.GetProperty("EndOfResults").GetBoolean() && beyond.GetProperty("RecordsRemaining").GetInt32() == 0, "an empty page of " + path);
            JsonElement none = await GetAsync(server, path + "?createdBeforeUtc=2001-01-01T00:00:00Z", ct).ConfigureAwait(false);
            Check.True(Keys(none).Count == 0 && none.GetProperty("TotalRecords").GetInt32() == 0 && none.GetProperty("EndOfResults").GetBoolean(), "nothing in " + path);
        }

        private static List<string> Keys(JsonElement page)
        {
            return page.GetProperty("Objects").EnumerateArray().Select(item => item.TryGetProperty("Id", out JsonElement id) ? id.GetString()! : item.GetProperty("StorageNodeId").GetString() + "/" + item.GetProperty("ExtentId").GetString()).ToList();
        }

        private static Task<JsonElement> GetAsync(RestTestServer server, string path, CancellationToken ct)
        {
            return SendAsync(server, "GET", path, null, ct);
        }

        private static async Task<JsonElement> SendAsync(RestTestServer server, string method, string path, string? body, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), path))
            {
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await server.Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)response.StatusCode, method + " " + path + " answered: " + text);
                    using (JsonDocument document = JsonDocument.Parse(text)) return document.RootElement.Clone();
                }
            }
        }
    }
}
