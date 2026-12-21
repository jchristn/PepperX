namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using Touchstone.Core;

    /// <summary>
    /// T-SNE: paging of the snapshot collections over REST (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN11.2): a container's snapshots, every
    /// container's snapshots, a snapshot's objects, and a container's schedules. Each is read by skip and by token, which must
    /// agree; a page holds at most 1000 records; a page past the end is empty; bad paging is refused with 400. Snapshot rows
    /// are seeded with one shared timestamp, so the order cannot lean on time.
    /// </summary>
    public static class SnapshotEnumerationSuite
    {
        private const string SuiteId = "SnapshotEnumeration";
        private const int Rows = 7;
        private const int PageSize = 3;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(SuiteId, "Paging of snapshots, snapshot objects, and schedules (SN11.2)", new List<TestCaseDescriptor>
            {
                ServerCase("T-SNE-01", "A container's snapshots page by skip and by token, newest first, with rows that share a timestamp", ContainerSnapshotsAsync),
                ServerCase("T-SNE-02", "Every container's snapshots page by skip and by token, filtered by container, containers, and kind", NodeSnapshotsAsync),
                ServerCase("T-SNE-03", "A snapshot's objects page by skip and by token in key order, with prefix and with versions", SnapshotObjectsAsync),
                ServerCase("T-SNE-04", "A container's schedules page by skip and by token in name order", SchedulesAsync),
                ServerCase("T-SNE-05", "A page holds at most 1000 records: 1000 are returned with one remaining, and maxResults 1001 is read as 1000", ClampAsync),
                ServerCase("T-SNE-06", "A page past the end, and a collection with nothing in it, are empty and final", EmptyAsync),
                ServerCase("T-SNE-07", "Bad maxResults, skip, kind, and continuation tokens are refused with 400", InvalidAsync),
                ServerCase("T-SNE-08", "OpenAPI documents every snapshot route, and every schema it names exists", OpenApiAsync),
                ServerCase("T-SNE-09", "POST .../enumerate returns the same pages as GET for every snapshot collection", EnumerateAgreesAsync),
                ServerCase("T-SNE-10", "A schedule name is at most 64 characters", ScheduleNameAsync)
            });
        }

        #region Cases

        private static async Task ContainerSnapshotsAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            (string name, string id) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            await using (IMetadataDatabaseDriver db = await OpenDbAsync(server, ct).ConfigureAwait(false))
            {
                string prefix = await SeedSnapshotsAsync(db, id, name, Rows, ct).ConfigureAwait(false);
                try
                {
                    string path = "/v1.0/containers/" + name + "/snapshots";
                    List<string> all = await PagesAgreeAsync(server, path, Rows, "Id", ct).ConfigureAwait(false);
                    List<string> expected = Enumerable.Range(1, Rows).Reverse().Select(i => prefix + i.ToString("D5")).ToList();
                    Check.Equal(String.Join(",", expected), String.Join(",", all), "newest first: identifier descending");

                    // Odd rows are Manual: 1, 3, 5, 7.
                    List<string> manual = await PagesAgreeAsync(server, path + "?kind=Manual", 4, "Id", ct).ConfigureAwait(false);
                    Check.Equal(prefix + "00007," + prefix + "00005," + prefix + "00003," + prefix + "00001", String.Join(",", manual), "kind filter kept on every page");
                }
                finally
                {
                    await DeleteSeededAsync(db, prefix, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task NodeSnapshotsAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            (string a, string aId) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            (string b, string bId) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            await using (IMetadataDatabaseDriver db = await OpenDbAsync(server, ct).ConfigureAwait(false))
            {
                string pa = await SeedSnapshotsAsync(db, aId, a, 4, ct).ConfigureAwait(false);
                string pb = await SeedSnapshotsAsync(db, bId, b, 3, ct).ConfigureAwait(false);
                try
                {
                    List<string> both = await PagesAgreeAsync(server, "/v1.0/snapshots?containers=" + Uri.EscapeDataString(a + "," + b), Rows, "Id", ct).ConfigureAwait(false);
                    Check.Equal(Rows, both.Count(i => i.StartsWith(pa, StringComparison.Ordinal) || i.StartsWith(pb, StringComparison.Ordinal)), "only the two containers'");
                    List<string> sorted = new List<string>(both);
                    sorted.Sort(StringComparer.Ordinal);
                    sorted.Reverse();
                    Check.Equal(String.Join(",", sorted), String.Join(",", both), "identifier descending across containers");

                    List<string> one = await PagesAgreeAsync(server, "/v1.0/snapshots?container=" + a, 4, "Id", ct).ConfigureAwait(false);
                    Check.True(one.All(i => i.StartsWith(pa, StringComparison.Ordinal)), "container filter");
                    List<string> scheduled = await PagesAgreeAsync(server, "/v1.0/snapshots?kind=Scheduled&containers=" + Uri.EscapeDataString(a + "," + b), 3, "Id", ct).ConfigureAwait(false);
                    Check.Equal(3, scheduled.Count, "two of a's four and one of b's three are Scheduled");
                }
                finally
                {
                    await DeleteSeededAsync(db, pa, ct).ConfigureAwait(false);
                    await DeleteSeededAsync(db, pb, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task SnapshotObjectsAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            HttpClient client = server.Client;
            (string name, string _) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            await SendAsync(client, HttpMethod.Put, "/v1.0/containers/" + name + "/versioning", "{\"State\":\"Enabled\"}", 200, ct).ConfigureAwait(false);
            for (int i = Rows; i >= 1; i--) await PutObjectAsync(client, name, (i % 2 == 0 ? "even/" : "odd/") + "k" + i, "v" + i, ct).ConfigureAwait(false);
            await PutObjectAsync(client, name, "odd/k1", "second", ct).ConfigureAwait(false);
            await SendAsync(client, HttpMethod.Post, "/v1.0/containers/" + name + "/snapshots", "{\"Name\":\"paged\"}", 201, ct).ConfigureAwait(false);

            string path = "/v1.0/containers/" + name + "/snapshots/paged/objects";
            List<string> keys = await PagesAgreeAsync(server, path, Rows, "Key", ct).ConfigureAwait(false);
            List<string> sorted = new List<string>(keys);
            sorted.Sort(StringComparer.Ordinal);
            Check.Equal(String.Join(",", sorted), String.Join(",", keys), "key order");
            Check.Equal("even/k2,even/k4,even/k6", String.Join(",", await PagesAgreeAsync(server, path + "?prefix=even%2F", 3, "Key", ct).ConfigureAwait(false)), "prefix kept on every page");
            List<string> versions = await PagesAgreeAsync(server, path + "?includeVersions=true", Rows + 1, "Key", ct).ConfigureAwait(false);
            Check.Equal(2, versions.Count(k => k == "odd/k1"), "both versions of odd/k1, adjacent in key order");
            Check.Equal(versions.IndexOf("odd/k1") + 1, versions.LastIndexOf("odd/k1"), "versions of a key are adjacent");
            await client.DeleteAsync("/v1.0/containers/" + name + "/snapshots/paged", ct).ConfigureAwait(false);
        }

        private static async Task SchedulesAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            HttpClient client = server.Client;
            (string name, string _) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            // Created out of name order, all disabled so none runs.
            foreach (int i in new int[] { 4, 1, 7, 2, 6, 3, 5 })
                await SendAsync(client, HttpMethod.Put, "/v1.0/containers/" + name + "/snapshot-schedules/s" + i, "{\"Cron\":\"@daily\",\"Enabled\":false}", 201, ct).ConfigureAwait(false);

            List<string> names = await PagesAgreeAsync(server, "/v1.0/containers/" + name + "/snapshot-schedules", Rows, "Name", ct).ConfigureAwait(false);
            Check.Equal("s1,s2,s3,s4,s5,s6,s7", String.Join(",", names), "name order");
            for (int i = 1; i <= Rows; i++) await client.DeleteAsync("/v1.0/containers/" + name + "/snapshot-schedules/s" + i, ct).ConfigureAwait(false);
        }

        private static async Task ClampAsync(CancellationToken ct)
        {
            const int many = 1001;
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            (string name, string id) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            await using (IMetadataDatabaseDriver db = await OpenDbAsync(server, ct).ConfigureAwait(false))
            {
                string prefix = await SeedSnapshotsAsync(db, id, name, many, ct).ConfigureAwait(false);
                string holder = prefix + "00001";
                await DurableTestHelper.ExecAsync(db,
                    "INSERT INTO snapshot_entries (snapshot_id, object_key, version_seq, state, value_type, size_bytes, record) " +
                    "SELECT @p0, convert_to('k' || lpad(i::text, 5, '0'), 'UTF8'), 1, 'Active', 0, 1, " +
                    "jsonb_build_object('ContainerId', @p1, 'ContainerName', @p2, 'Key', 'k' || lpad(i::text, 5, '0'), 'ExtentId', 'ext_none', 'SizeBytes', 1, 'Version', 1, 'VersionSequence', 1) " +
                    "FROM generate_series(1, @p3) i;", ct, holder, id, name, many).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(db,
                    "INSERT INTO snapshot_schedules (id, container_id, container_name, name, cron, enabled) " +
                    "SELECT @p0 || lpad(i::text, 5, '0'), @p1, @p2, 'sched' || lpad(i::text, 5, '0'), '@daily', false FROM generate_series(1, @p3) i;", ct,
                    "sch_" + prefix.Substring(4), id, name, many).ConfigureAwait(false);
                try
                {
                    foreach ((string path, string field) in new (string, string)[]
                    {
                        ("/v1.0/containers/" + name + "/snapshots", "Id"),
                        ("/v1.0/snapshots?container=" + name, "Id"),
                        ("/v1.0/containers/" + name + "/snapshots/" + holder + "/objects", "Key"),
                        ("/v1.0/containers/" + name + "/snapshot-schedules", "Name")
                    })
                    {
                        string join = path.Contains('?') ? "&" : "?";
                        JsonElement full = await GetAsync(server.Client, path + join + "maxResults=1000", ct).ConfigureAwait(false);
                        Check.Equal(1000, full.GetProperty("MaxResults").GetInt32(), "MaxResults of " + path);
                        Check.Equal(1000, Values(full, field).Count, "1000 of " + path);
                        Check.Equal((long)many, full.GetProperty("TotalRecords").GetInt64(), "total of " + path);
                        Check.Equal(1L, full.GetProperty("RecordsRemaining").GetInt64(), "one remaining of " + path);
                        Check.True(!full.GetProperty("EndOfResults").GetBoolean(), "not the end of " + path);
                        JsonElement rest = await GetAsync(server.Client, path + join + "maxResults=1000&continuationToken=" + Uri.EscapeDataString(full.GetProperty("ContinuationToken").GetString()!), ct).ConfigureAwait(false);
                        Check.Equal(1, Values(rest, field).Count, "the last one of " + path);
                        Check.True(rest.GetProperty("EndOfResults").GetBoolean(), "the end of " + path);
                        Check.True(!Values(full, field).Contains(Values(rest, field)[0]), "not repeated in " + path);
                        JsonElement byDefault = await GetAsync(server.Client, path, ct).ConfigureAwait(false);
                        Check.Equal(100, Values(byDefault, field).Count, "100 by default from " + path);
                        JsonElement clamped = await GetAsync(server.Client, path + join + "maxResults=1001", ct).ConfigureAwait(false);
                        Check.Equal(1000, clamped.GetProperty("MaxResults").GetInt32(), "1001 is read as 1000 by " + path);
                        Check.Equal(1000, Values(clamped, field).Count, "1000 records from " + path + " with maxResults 1001");
                    }
                }
                finally
                {
                    await DurableTestHelper.ExecAsync(db, "DELETE FROM snapshot_schedules WHERE container_id = @p0;", ct, id).ConfigureAwait(false);
                    await DeleteSeededAsync(db, prefix, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task EmptyAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            HttpClient client = server.Client;
            (string name, string id) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            (string empty, string _) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            await SendAsync(client, HttpMethod.Post, "/v1.0/containers/" + empty + "/snapshots", "{\"Name\":\"nothing\"}", 201, ct).ConfigureAwait(false);
            string none = DbTest.NewContainerName();
            foreach (string path in new string[]
            {
                "/v1.0/containers/" + name + "/snapshots",
                "/v1.0/snapshots?container=" + name,
                "/v1.0/snapshots?containers=" + name + "," + none,
                "/v1.0/containers/" + name + "/snapshot-schedules",
                "/v1.0/containers/" + empty + "/snapshots/nothing/objects",
                "/v1.0/containers/" + empty + "/snapshots/nothing/objects?includeVersions=true"
            })
            {
                JsonElement page = await GetAsync(client, path, ct).ConfigureAwait(false);
                Check.Equal(0, page.GetProperty("Objects").GetArrayLength(), "nothing in " + path);
                Check.Equal(0L, page.GetProperty("TotalRecords").GetInt64(), "total of " + path);
                Check.True(page.GetProperty("EndOfResults").GetBoolean(), "end of " + path);
                Check.True(NoToken(page), "no token from " + path);
            }

            await using (IMetadataDatabaseDriver db = await OpenDbAsync(server, ct).ConfigureAwait(false))
            {
                string prefix = await SeedSnapshotsAsync(db, id, name, Rows, ct).ConfigureAwait(false);
                try
                {
                    foreach (string path in new string[] { "/v1.0/containers/" + name + "/snapshots?skip=" + Rows, "/v1.0/snapshots?container=" + name + "&skip=100000" })
                    {
                        JsonElement beyond = await GetAsync(client, path, ct).ConfigureAwait(false);
                        Check.Equal(0, beyond.GetProperty("Objects").GetArrayLength(), "an empty page of " + path);
                        Check.Equal((long)Rows, beyond.GetProperty("TotalRecords").GetInt64(), "the total still counted for " + path);
                        Check.Equal(0L, beyond.GetProperty("RecordsRemaining").GetInt64(), "nothing remaining of " + path);
                        Check.True(beyond.GetProperty("EndOfResults").GetBoolean(), "end of " + path);
                    }
                }
                finally
                {
                    await DeleteSeededAsync(db, prefix, ct).ConfigureAwait(false);
                }
            }
            await client.DeleteAsync("/v1.0/containers/" + empty + "/snapshots/nothing", ct).ConfigureAwait(false);
        }

        private static async Task InvalidAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            HttpClient client = server.Client;
            (string name, string _) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            await PutObjectAsync(client, name, "k", "v", ct).ConfigureAwait(false);
            await SendAsync(client, HttpMethod.Post, "/v1.0/containers/" + name + "/snapshots", "{\"Name\":\"bad-paging\"}", 201, ct).ConfigureAwait(false);
            string[] paths = new string[]
            {
                "/v1.0/containers/" + name + "/snapshots",
                "/v1.0/snapshots",
                "/v1.0/containers/" + name + "/snapshots/bad-paging/objects",
                "/v1.0/containers/" + name + "/snapshot-schedules"
            };
            foreach (string path in paths)
            {
                foreach (string query in new string[] { "maxResults=0", "maxResults=-1", "maxResults=ten", "skip=-1", "skip=x", "continuationToken=not-a-token" })
                {
                    // A schedule token is a schedule name, and not-a-token is a valid one; a bad name is checked below.
                    if (path == paths[3] && query.StartsWith("continuationToken", StringComparison.Ordinal)) continue;
                    await ExpectStatusAsync(client, path + "?" + query, 400, ct).ConfigureAwait(false);
                }
            }
            await ExpectStatusAsync(client, paths[0] + "?kind=Weekly", 400, ct).ConfigureAwait(false);
            await ExpectStatusAsync(client, paths[1] + "?kind=Weekly", 400, ct).ConfigureAwait(false);
            await ExpectStatusAsync(client, paths[3] + "?continuationToken=" + Uri.EscapeDataString("not a name!"), 400, ct).ConfigureAwait(false);
            await ExpectStatusAsync(client, paths[1] + "?containers=" + String.Join(",", Enumerable.Range(0, 1001).Select(i => "c" + i)), 400, ct).ConfigureAwait(false);
            await client.DeleteAsync(paths[0] + "/bad-paging", ct).ConfigureAwait(false);
        }

        private static async Task OpenApiAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            using (JsonDocument document = JsonDocument.Parse(await server.Client.GetStringAsync("/openapi.json", ct).ConfigureAwait(false)))
            {
                JsonElement paths = document.RootElement.GetProperty("paths");
                JsonElement schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
                (string Method, string Path)[] routes = new (string, string)[]
                {
                    ("post", "/v1.0/containers/{container}/snapshots"),
                    ("get", "/v1.0/containers/{container}/snapshots"),
                    ("get", "/v1.0/containers/{container}/snapshots/{snapshot}"),
                    ("delete", "/v1.0/containers/{container}/snapshots/{snapshot}"),
                    ("get", "/v1.0/containers/{container}/snapshots/{snapshot}/objects"),
                    ("get", "/v1.0/containers/{container}/snapshots/{snapshot}/object"),
                    ("get", "/v1.0/containers/{container}/snapshots/{snapshot}/object/metadata"),
                    ("post", "/v1.0/containers/{container}/snapshots/{snapshot}/rollback"),
                    ("post", "/v1.0/containers/{container}/snapshots/{snapshot}/restore"),
                    ("post", "/v1.0/containers/{container}/snapshots/{snapshot}/clone"),
                    ("post", "/v1.0/containers/{container}/clone"),
                    ("get", "/v1.0/containers/{container}/clone"),
                    ("get", "/v1.0/containers/{container}/snapshot-space"),
                    ("get", "/v1.0/containers/{container}/lineage"),
                    ("get", "/v1.0/containers/{container}/snapshot-schedules"),
                    ("put", "/v1.0/containers/{container}/snapshot-schedules/{schedule}"),
                    ("get", "/v1.0/containers/{container}/snapshot-schedules/{schedule}"),
                    ("delete", "/v1.0/containers/{container}/snapshot-schedules/{schedule}"),
                    ("post", "/v1.0/containers/{container}/snapshots/enumerate"),
                    ("post", "/v1.0/containers/{container}/snapshots/{snapshot}/objects/enumerate"),
                    ("post", "/v1.0/containers/{container}/snapshot-schedules/enumerate"),
                    ("post", "/v1.0/snapshots/enumerate"),
                    ("get", "/v1.0/snapshots"),
                    ("get", "/v1.0/snapshots/{id}"),
                    ("delete", "/v1.0/snapshots/{id}")
                };
                List<string> missing = new List<string>();
                foreach ((string method, string path) in routes)
                {
                    if (!paths.TryGetProperty(path, out JsonElement item) || !item.TryGetProperty(method, out JsonElement operation))
                    {
                        missing.Add(method.ToUpperInvariant() + " " + path);
                        continue;
                    }
                    Check.True(operation.TryGetProperty("tags", out JsonElement tags) && tags.EnumerateArray().Any(t => t.GetString() == "Snapshots"), "tagged Snapshots: " + method + " " + path);
                    foreach (string reference in References(operation))
                    {
                        string schema = reference.Substring(reference.LastIndexOf('/') + 1);
                        if (!schemas.TryGetProperty(schema, out JsonElement _)) missing.Add(method.ToUpperInvariant() + " " + path + " names schema " + schema);
                    }
                }
                Check.True(missing.Count == 0, "OpenAPI is missing: " + String.Join("; ", missing));
            }
        }

        private static async Task EnumerateAgreesAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            HttpClient client = server.Client;
            (string name, string id) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            for (int i = 1; i <= Rows; i++) await PutObjectAsync(client, name, "k" + i, "v" + i, ct).ConfigureAwait(false);
            await SendAsync(client, HttpMethod.Post, "/v1.0/containers/" + name + "/snapshots", "{\"Name\":\"holder\"}", 201, ct).ConfigureAwait(false);
            foreach (int i in new int[] { 3, 1, 2 })
                await SendAsync(client, HttpMethod.Put, "/v1.0/containers/" + name + "/snapshot-schedules/s" + i, "{\"Cron\":\"@daily\",\"Enabled\":false}", 201, ct).ConfigureAwait(false);
            await using (IMetadataDatabaseDriver db = await OpenDbAsync(server, ct).ConfigureAwait(false))
            {
                string prefix = await SeedSnapshotsAsync(db, id, name, Rows, ct).ConfigureAwait(false);
                try
                {
                    foreach ((string get, string post, string body, int total, string field) in new (string, string, string, int, string)[]
                    {
                        ("/v1.0/containers/" + name + "/snapshots?kind=Manual", "/v1.0/containers/" + name + "/snapshots/enumerate", "\"Kind\":\"Manual\"", 5, "Id"),
                        ("/v1.0/snapshots?containers=" + name, "/v1.0/snapshots/enumerate", "\"Containers\":[\"" + name + "\"]", Rows + 1, "Id"),
                        ("/v1.0/snapshots?container=" + name, "/v1.0/snapshots/enumerate", "\"Container\":\"" + name + "\"", Rows + 1, "Id"),
                        ("/v1.0/containers/" + name + "/snapshots/holder/objects", "/v1.0/containers/" + name + "/snapshots/holder/objects/enumerate", "\"Prefix\":\"k\"", Rows, "Key"),
                        ("/v1.0/containers/" + name + "/snapshot-schedules", "/v1.0/containers/" + name + "/snapshot-schedules/enumerate", null!, 3, "Name")
                    })
                    {
                        List<string> byGet = await PagesAgreeAsync(server, get, total, field, ct).ConfigureAwait(false);
                        List<string> byPost = new List<string>();
                        string? token = null;
                        int skipped = 0;
                        while (true)
                        {
                            string json = "{\"MaxResults\":" + PageSize + (body != null ? "," + body : "") + (token != null ? ",\"ContinuationToken\":\"" + token + "\"" : "") + "}";
                            JsonElement page = await SendAsync(client, HttpMethod.Post, post, json, 200, ct).ConfigureAwait(false);
                            Check.Equal((long)total, page.GetProperty("TotalRecords").GetInt64(), "total of " + post);
                            byPost.AddRange(Values(page, field));
                            if (page.GetProperty("EndOfResults").GetBoolean()) break;
                            token = page.GetProperty("ContinuationToken").GetString();
                            Check.True(++skipped < 10, "POST pages of " + post + " come to an end");
                        }
                        Check.Equal(String.Join(",", byGet), String.Join(",", byPost), "GET and POST agree on " + post);
                        JsonElement skippedPage = await SendAsync(client, HttpMethod.Post, post, "{\"MaxResults\":2,\"Skip\":1" + (body != null ? "," + body : "") + "}", 200, ct).ConfigureAwait(false);
                        Check.Equal(String.Join(",", byGet.Skip(1).Take(2)), String.Join(",", Values(skippedPage, field)), "Skip in the body of " + post);
                        JsonElement clamped = await SendAsync(client, HttpMethod.Post, post, "{\"MaxResults\":5000" + (body != null ? "," + body : "") + "}", 200, ct).ConfigureAwait(false);
                        Check.Equal(1000, clamped.GetProperty("MaxResults").GetInt32(), "5000 in the body of " + post + " is read as 1000");
                        await SendAsync(client, HttpMethod.Post, post, "{\"MaxResults\":0}", 400, ct).ConfigureAwait(false);
                        await SendAsync(client, HttpMethod.Post, post, "{\"Skip\":-1}", 400, ct).ConfigureAwait(false);
                    }
                    await SendAsync(client, HttpMethod.Post, "/v1.0/snapshots/enumerate", "{\"Containers\":[" + String.Join(",", Enumerable.Range(0, 1001).Select(i => "\"c" + i + "\"")) + "]}", 400, ct).ConfigureAwait(false);
                }
                finally
                {
                    await DeleteSeededAsync(db, prefix, ct).ConfigureAwait(false);
                }
            }
            await client.DeleteAsync("/v1.0/containers/" + name + "/snapshots/holder", ct).ConfigureAwait(false);
            for (int i = 1; i <= 3; i++) await client.DeleteAsync("/v1.0/containers/" + name + "/snapshot-schedules/s" + i, ct).ConfigureAwait(false);
        }

        private static async Task ScheduleNameAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            HttpClient client = server.Client;
            (string name, string _) = await NewContainerAsync(server, ct).ConfigureAwait(false);
            string longest = new string('s', 64);
            await SendAsync(client, HttpMethod.Put, "/v1.0/containers/" + name + "/snapshot-schedules/" + longest, "{\"Cron\":\"@daily\",\"Enabled\":false}", 201, ct).ConfigureAwait(false);
            JsonElement refused = await SendAsync(client, HttpMethod.Put, "/v1.0/containers/" + name + "/snapshot-schedules/" + longest + "s", "{\"Cron\":\"@daily\",\"Enabled\":false}", 400, ct).ConfigureAwait(false);
            Check.True(refused.ToString().Contains("1 to 64 letters", StringComparison.Ordinal), "the reason quotes the schedule limit: " + refused);
            await client.DeleteAsync("/v1.0/containers/" + name + "/snapshot-schedules/" + longest, ct).ConfigureAwait(false);
        }

        #endregion

        #region Plumbing

        private static TestCaseDescriptor ServerCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, body);
        }

        /// <summary>
        /// Read a listing whole by skip and again by token, check the totals and remaining counts of every page, and return the
        /// field of each record in listing order.
        /// </summary>
        private static async Task<List<string>> PagesAgreeAsync(RestTestServer server, string path, int total, string field, CancellationToken ct)
        {
            string query = path + (path.Contains('?') ? "&" : "?") + "maxResults=" + PageSize;
            List<string> bySkip = new List<string>();
            int pages = 0;
            for (int skip = 0; skip < total; skip += PageSize)
            {
                JsonElement page = await GetAsync(server.Client, query + "&skip=" + skip, ct).ConfigureAwait(false);
                pages++;
                Check.Equal((long)total, page.GetProperty("TotalRecords").GetInt64(), "total of " + query);
                Check.Equal(PageSize, page.GetProperty("MaxResults").GetInt32(), "page size of " + query);
                Check.Equal((long)Math.Max(0, total - skip - PageSize), page.GetProperty("RecordsRemaining").GetInt64(), "remaining of " + query + " after " + skip);
                Check.Equal(skip + PageSize >= total, page.GetProperty("EndOfResults").GetBoolean(), "end of " + query + " after " + skip);
                bySkip.AddRange(Values(page, field));
            }
            Check.Equal((total + PageSize - 1) / PageSize, pages, "pages of " + query);
            Check.Equal(total, bySkip.Count, "records of " + query);
            if (field != "Key") Check.Equal(total, bySkip.Distinct().Count(), "different records of " + query);

            List<string> byToken = new List<string>();
            JsonElement current = await GetAsync(server.Client, query, ct).ConfigureAwait(false);
            int tokenPages = 1;
            while (true)
            {
                byToken.AddRange(Values(current, field));
                if (current.GetProperty("EndOfResults").GetBoolean())
                {
                    Check.True(NoToken(current), "no token on the last page of " + query);
                    break;
                }
                Check.True(byToken.Count < total, "tokens of " + query + " come to an end");
                Check.Equal((long)(total - byToken.Count), current.GetProperty("RecordsRemaining").GetInt64(), "remaining by token of " + query);
                current = await GetAsync(server.Client, query + "&continuationToken=" + Uri.EscapeDataString(current.GetProperty("ContinuationToken").GetString()!), ct).ConfigureAwait(false);
                tokenPages++;
            }
            Check.Equal(pages, tokenPages, "as many pages by token as by skip for " + query);
            Check.Equal(String.Join(",", bySkip), String.Join(",", byToken), "skip and token agree on " + query);
            return bySkip;
        }

        private static bool NoToken(JsonElement page)
        {
            return !page.TryGetProperty("ContinuationToken", out JsonElement token) || token.ValueKind == JsonValueKind.Null;
        }

        private static List<string> Values(JsonElement page, string field)
        {
            return page.GetProperty("Objects").EnumerateArray().Select(o => o.GetProperty(field).GetString()!).ToList();
        }

        private static IEnumerable<string> References(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.Name == "$ref" && property.Value.ValueKind == JsonValueKind.String) yield return property.Value.GetString()!;
                    else foreach (string inner in References(property.Value)) yield return inner;
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray()) foreach (string inner in References(item)) yield return inner;
            }
        }

        private static async Task<(string Name, string Id)> NewContainerAsync(RestTestServer server, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            JsonElement created = await SendAsync(server.Client, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"" + name + "\"}", 201, ct).ConfigureAwait(false);
            return (name, created.GetProperty("Id").GetString()!);
        }

        private static Task<IMetadataDatabaseDriver> OpenDbAsync(RestTestServer server, CancellationToken ct)
        {
            return MetadataDatabaseDriverFactory.CreateAndInitializeAsync(server.Settings!.Database, null, ct);
        }

        /// <summary>
        /// Insert ready snapshots of a container, all with one timestamp. Identifiers are the returned prefix and 00001 upward;
        /// odd rows are Manual, even rows Scheduled.
        /// </summary>
        private static async Task<string> SeedSnapshotsAsync(IMetadataDatabaseDriver db, string containerId, string containerName, int count, CancellationToken ct)
        {
            string prefix = "snp_sne" + Guid.NewGuid().ToString("N").Substring(0, 12) + "_";
            await DurableTestHelper.ExecAsync(db,
                "INSERT INTO snapshots (id, container_id, container_name, name, state, kind, as_of_utc, completed_utc, created_utc, last_update_utc) " +
                "SELECT @p0 || lpad(i::text, 5, '0'), @p1, @p2, 'seed' || lpad(i::text, 5, '0'), 'Ready', CASE WHEN i % 2 = 1 THEN 'Manual' ELSE 'Scheduled' END, @p3, @p3, @p3, @p3 " +
                "FROM generate_series(1, @p4) i;", ct, prefix, containerId, containerName, DateTime.UtcNow.AddMinutes(-5), count).ConfigureAwait(false);
            return prefix;
        }

        private static Task<int> DeleteSeededAsync(IMetadataDatabaseDriver db, string prefix, CancellationToken ct)
        {
            return DurableTestHelper.ExecAsync(db, "DELETE FROM snapshots WHERE id LIKE @p0;", ct, prefix + "%");
        }

        private static async Task PutObjectAsync(HttpClient client, string container, string key, string text, CancellationToken ct)
        {
            using (HttpResponseMessage response = await client.PutAsync("/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), new ByteArrayContent(Encoding.UTF8.GetBytes(text)), ct).ConfigureAwait(false))
            {
                Check.True(response.IsSuccessStatusCode, "write " + key + ": " + (int)response.StatusCode);
            }
        }

        private static Task<JsonElement> GetAsync(HttpClient client, string path, CancellationToken ct)
        {
            return SendAsync(client, HttpMethod.Get, path, null, 200, ct);
        }

        private static async Task ExpectStatusAsync(HttpClient client, string path, int status, CancellationToken ct)
        {
            using (HttpResponseMessage response = await client.GetAsync(path, ct).ConfigureAwait(false))
            {
                Check.Equal(status, (int)response.StatusCode, "GET " + path + " answered " + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }

        private static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string path, string? body, int status, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(status, (int)response.StatusCode, method + " " + path + " answered: " + text);
                    if (String.IsNullOrEmpty(text)) return default;
                    using (JsonDocument document = JsonDocument.Parse(text)) return document.RootElement.Clone();
                }
            }
        }

        #endregion
    }
}
