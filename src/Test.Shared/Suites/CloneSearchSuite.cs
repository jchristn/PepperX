namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-CSR: search indexes and vector sets in clones and restores (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN10). The gate:
    /// <c>FT.SEARCH</c> and <c>VSIM</c> on a clone return what they returned on the source at the snapshot's instant, because a
    /// snapshot keeps the container's index definitions, aliases, synonyms, and dictionaries and a clone recreates them over
    /// the copied objects. Rollback and restore into an existing container leave its definitions as they are.
    /// </summary>
    public static class CloneSearchSuite
    {
        private const string BaseId = "CloneSearch";

        // The queries whose replies a clone must reproduce, RESP2, with a deterministic order.
        private static readonly string[][] _Queries = new string[][]
        {
            new string[] { "FT.SEARCH", "idx", "*", "NOCONTENT", "SORTBY", "n" },
            new string[] { "FT.SEARCH", "idx", "@title:hello", "SORTBY", "n", "RETURN", "1", "title" },
            new string[] { "FT.SEARCH", "idx", "@color:{red}", "NOCONTENT", "SORTBY", "n" },
            new string[] { "FT.SEARCH", "books", "fast", "NOCONTENT", "SORTBY", "n" },
            new string[] { "FT.SEARCH", "jidx", "widget", "NOCONTENT" },
            new string[] { "FT._LIST" },
            new string[] { "FT.ALIASLIST", "idx" },
            new string[] { "FT.SYNDUMP", "idx" },
            new string[] { "FT.DICTDUMP", "words" }
        };

        /// <summary>
        /// Build the suite for a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            string suite = TestTarget.SuiteId(BaseId, target);
            string? skip = target == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable() ? "PostgreSQL test database unavailable" : null;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            void Add(string id, string name, Func<RestTestServer, CancellationToken, Task> body)
            {
                cases.Add(new TestCaseDescriptor(suite, id, id + ": " + name, async ct =>
                {
                    await TestTarget.RunAsAsync(target, async () =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(target, ct).ConfigureAwait(false);
                        await body(server, ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }, skipReason: skip));
            }

            Add("T-CSR-01", "A clone of a snapshot answers FT.SEARCH, FT._LIST, FT.ALIASLIST, FT.SYNDUMP, and FT.DICTDUMP as the source did when the snapshot was taken", CloneOfSnapshotAsync);
            Add("T-CSR-02", "A clone of live data recreates the source's indexes, aliases, synonyms, and dictionaries", CloneOfLiveAsync);
            Add("T-CSR-03", "Restore into a container the restore creates recreates the definitions; restore into an existing container leaves its own", RestoreAsync);
            Add("T-CSR-04", "Rollback keeps the container's definitions and FT.SEARCH reflects the rolled-back objects", RollbackAsync);
            Add("T-CSR-05", "VSIM on a clone of a vector set returns what it returned on the source at the snapshot's instant", VectorCloneAsync);
            Add("T-CSR-06", "A definition that cannot be recreated is skipped with a warning; the others are recreated", ImportWarningsAsync);
            Add("T-CSR-07", "A manifest carries the catalog, and a snapshot of a container with no indexes keeps none", ManifestAsync);
            return new TestSuiteDescriptor(suite, TestTarget.DisplayName("Search indexes and vector sets in clones and restores", target), cases);
        }

        #region Cases

        private static async Task CloneOfSnapshotAsync(RestTestServer server, CancellationToken ct)
        {
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                await SetUpAsync(r, name);
                Dictionary<string, string> expected = await QueryAllAsync(r, name);
                Check.True(expected[Key(_Queries[3])].Contains("doc:2", StringComparison.Ordinal), "the synonym matches on the source: " + expected[Key(_Queries[3])]);
                Check.True(expected[Key(_Queries[2])].StartsWith("*3\r\n:2\r\n", StringComparison.Ordinal), "the altered TAG field is indexed: " + expected[Key(_Queries[2])]);

                await SnapshotAsync(client, name, "base", ct);
                await ChangeEverythingAsync(r, name);
                Dictionary<string, string> moved = await QueryAllAsync(r, name);
                Check.True(moved[Key(_Queries[0])] != expected[Key(_Queries[0])], "the source moved on: " + moved[Key(_Queries[0])]);
                Check.True(moved[Key(_Queries[5])] != expected[Key(_Queries[5])], "the source's index list moved on: " + moved[Key(_Queries[5])]);

                string clone = NewName();
                await CloneAsync(client, "/v1.0/containers/" + name + "/snapshots/base/clone", clone, ct);
                await ExpectSameAsync(r, clone, expected, "clone of the snapshot");
            }
        }

        private static async Task CloneOfLiveAsync(RestTestServer server, CancellationToken ct)
        {
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                await SetUpAsync(r, name);
                Dictionary<string, string> expected = await QueryAllAsync(r, name);
                string clone = NewName();
                await CloneAsync(client, "/v1.0/containers/" + name + "/clone", clone, ct);
                await ExpectSameAsync(r, clone, expected, "clone of live data");

                // The clone's indexes are its own: a write to the clone shows in its index and not in the source's.
                await Expect(r, "HSET", "doc:9", "title", "hello clone", "n", "9", "color", "red");
                Check.True((await r.CommandAsync("FT.SEARCH", "idx", "@title:clone", "NOCONTENT")).StartsWith("*2\r\n:1\r\n", StringComparison.Ordinal), "the clone indexes its own writes");
                await Select(r, name);
                Check.Equal("*1\r\n:0\r\n", await r.CommandAsync("FT.SEARCH", "idx", "@title:clone", "NOCONTENT"), "the source does not see them");
            }
        }

        private static async Task RestoreAsync(RestTestServer server, CancellationToken ct)
        {
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                await SetUpAsync(r, name);
                Dictionary<string, string> expected = await QueryAllAsync(r, name);
                await SnapshotAsync(client, name, "base", ct);
                await ChangeEverythingAsync(r, name);

                string created = NewName();
                JsonNode result = await RestoreIntoAsync(client, name, "base", created, ct);
                Check.Equal(0, result["Warnings"]!.AsArray().Count, "no warnings: " + result.ToJsonString());
                await ExpectSameAsync(r, created, expected, "restore into a new container");

                string existing = await NewContainerAsync(client, ct);
                JsonNode into = await RestoreIntoAsync(client, name, "base", existing, ct);
                Check.True((long)into["KeysRestored"]! > 0, "objects restored into the existing container");
                await Select(r, existing);
                Check.Equal("*0\r\n", await r.CommandAsync("FT._LIST"), "an existing container keeps its own (empty) catalog");
                Check.Equal("*0\r\n", await r.CommandAsync("FT.DICTDUMP", "words"), "and no dictionary is added");
            }
        }

        private static async Task RollbackAsync(RestTestServer server, CancellationToken ct)
        {
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                await SetUpAsync(r, name);
                Dictionary<string, string> expected = await QueryAllAsync(r, name);
                await SnapshotAsync(client, name, "base", ct);

                // Objects change; one definition is added after the snapshot.
                await Expect(r, "HSET", "doc:4", "title", "hello again", "n", "4", "color", "red");
                await Expect(r, "HSET", "doc:1", "title", "goodbye");
                await Expect(r, "DEL", "doc:3");
                await Expect(r, "JSON.SET", "j:2", "$", "{\"name\":\"widget two\"}");
                Check.Equal("+OK\r\n", await r.CommandAsync("FT.CREATE", "later", "ON", "HASH", "PREFIX", "1", "x:", "SCHEMA", "a", "TEXT"), "index made after the snapshot");
                Check.True((await r.CommandAsync(_Queries[0])) != expected[Key(_Queries[0])], "the source moved on");

                HttpResponseMessage rolled = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/base/rollback", Json("{\"PreserveCurrent\":false}"), ct);
                string body = await rolled.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.OK, rolled.StatusCode, "rollback: " + body);
                Check.Equal(0L, (long)JsonNode.Parse(body)!["Failed"]!, "nothing failed: " + body);

                await Select(r, name);
                for (int i = 0; i < 5; i++)
                {
                    Check.Equal(expected[Key(_Queries[i])], await r.CommandAsync(_Queries[i]), "rolled back: " + Key(_Queries[i]));
                }
                List<string> indexes = Elements(await r.CommandAsync("FT._LIST"));
                Check.True(indexes.Contains("later") && indexes.Contains("idx") && indexes.Contains("jidx"), "definitions are left as they are: " + String.Join(",", indexes));
            }
        }

        private static async Task VectorCloneAsync(RestTestServer server, CancellationToken ct)
        {
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            string[] query = new string[] { "VSIM", "vs", "VALUES", "3", "1", "0", "0", "WITHSCORES", "COUNT", "10", "TRUTH" };
            string[] byElement = new string[] { "VSIM", "vs", "ELE", "m2", "WITHSCORES", "COUNT", "10", "TRUTH" };
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                await Select(r, name);
                string[][] seed = new string[][]
                {
                    new string[] { "1", "0", "0", "m1" }, new string[] { "0.9", "0.1", "0", "m2" }, new string[] { "0", "1", "0", "m3" },
                    new string[] { "0.5", "0.5", "0.1", "m4" }, new string[] { "0", "0", "1", "m5" }
                };
                foreach (string[] e in seed) Check.Equal(":1\r\n", await r.CommandAsync("VADD", "vs", "VALUES", "3", e[0], e[1], e[2], e[3]), "VADD " + e[3]);
                string expected = await r.CommandAsync(query);
                string expectedElement = await r.CommandAsync(byElement);
                Check.True(expected.StartsWith("*10\r\n$2\r\nm1\r\n", StringComparison.Ordinal), "nearest first: " + expected);
                await SnapshotAsync(client, name, "vec", ct);

                Check.Equal(":1\r\n", await r.CommandAsync("VADD", "vs", "VALUES", "3", "0.99", "0.01", "0", "m6"), "VADD after the snapshot");
                Check.Equal(":1\r\n", await r.CommandAsync("VREM", "vs", "m4"), "VREM after the snapshot");
                Check.True(await r.CommandAsync(query) != expected, "the source moved on");

                string clone = NewName();
                await CloneAsync(client, "/v1.0/containers/" + name + "/snapshots/vec/clone", clone, ct);
                await Select(r, clone);
                Check.Equal(":5\r\n", await r.CommandAsync("VCARD", "vs"), "VCARD as of the snapshot");
                Check.Equal(expected, await r.CommandAsync(query), "VSIM VALUES as of the snapshot");
                Check.Equal(expectedElement, await r.CommandAsync(byElement), "VSIM ELE as of the snapshot");

                // The clone's graph is its own: a change to it is seen there and not in the source.
                Check.Equal(":1\r\n", await r.CommandAsync("VADD", "vs", "VALUES", "3", "1", "0", "0.001", "c1"), "VADD in the clone");
                Check.True((await r.CommandAsync(query)).Contains("c1", StringComparison.Ordinal), "the clone's VSIM sees its own element");
                await Select(r, name);
                Check.True(!(await r.CommandAsync(query)).Contains("c1", StringComparison.Ordinal), "the source's does not");

                string live = NewName();
                string source = await r.CommandAsync(query);
                await CloneAsync(client, "/v1.0/containers/" + name + "/clone", live, ct);
                await Select(r, live);
                Check.Equal(source, await r.CommandAsync(query), "a clone of live data answers VSIM as the source does now");
            }
        }

        private static async Task ImportWarningsAsync(RestTestServer server, CancellationToken ct)
        {
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            JsonNode container = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name, ct))!;
            string id = (string)container["Id"]!;
            IDataTypeEngine engine = server.Server.DataTypes!;

            SearchCatalogExport catalog = new SearchCatalogExport();
            catalog.Indexes.Add(new SearchCatalogIndex { Name = "broken", CreateArguments = B64("FT.CREATE", "broken", "ON", "HASH", "SCHEMA", "f", "NOSUCHTYPE") });
            catalog.Indexes.Add(new SearchCatalogIndex { Name = "garbled", CreateArguments = new List<string> { "not base64!" } });
            SearchCatalogIndex good = new SearchCatalogIndex
            {
                Name = "good",
                CreateArguments = B64("FT.CREATE", "good", "ON", "HASH", "PREFIX", "1", "g:", "SKIPINITIALSCAN", "SCHEMA", "t", "TEXT"),
                Aliases = new List<string> { "good-alias" }
            };
            good.AlterArguments.Add(B64("FT.ALTER", "good", "SCHEMA", "ADD", "t", "TEXT"));
            good.SynonymGroups["g1"] = new List<string> { "car", "auto" };
            catalog.Indexes.Add(good);
            catalog.Dictionaries["d"] = new List<string> { "one", "two" };

            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                await Select(r, name);
                await Expect(r, "HSET", "g:1", "t", "an auto");

                List<string> warnings = await SearchCatalogTransfer.ImportAsync(engine, id, name, catalog, ct);
                Check.Equal(3, warnings.Count, "the broken index, the garbled one, and the duplicate ALTER field: " + String.Join(" | ", warnings));
                Check.True(warnings[0].Contains("'broken'", StringComparison.Ordinal), "names the index: " + warnings[0]);
                Check.True(warnings[1].Contains("base64", StringComparison.Ordinal), "says why: " + warnings[1]);
                Check.True(warnings[2].StartsWith("FT.ALTER of index 'good'", StringComparison.Ordinal), "the ALTER: " + warnings[2]);

                Check.Equal("*1\r\n$4\r\ngood\r\n", await r.CommandAsync("FT._LIST"), "only the good index");
                Check.Equal("*1\r\n$10\r\ngood-alias\r\n", await r.CommandAsync("FT.ALIASLIST", "good"), "its alias");
                Check.Equal("*2\r\n$3\r\none\r\n$3\r\ntwo\r\n", await r.CommandAsync("FT.DICTDUMP", "d"), "the dictionary");
                // SKIPINITIALSCAN is left out: the object that was there before the index is indexed, and found by its synonym.
                Check.Equal("*2\r\n:1\r\n$3\r\ng:1\r\n", await r.CommandAsync("FT.SEARCH", "good-alias", "car", "NOCONTENT"), "the existing object is indexed, with synonyms");
            }
        }

        private static async Task ManifestAsync(RestTestServer server, CancellationToken ct)
        {
            HttpClient client = server.Client;
            string name = await NewContainerAsync(client, ct);
            JsonNode container = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name, ct))!;
            string id = (string)container["Id"]!;
            IDataTypeEngine engine = server.Server.DataTypes!;

            SearchCatalogExport empty = await SearchCatalogTransfer.ExportAsync(engine, id, name, ct);
            Check.True(empty.IsEmpty, "a container with no indexes or dictionaries has an empty catalog");
            using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
            {
                await Select(r, name);
                await Expect(r, "HSET", "doc:1", "title", "hello", "n", "1");
                string clone = NewName();
                await SnapshotAsync(client, name, "plain", ct);
                await CloneAsync(client, "/v1.0/containers/" + name + "/snapshots/plain/clone", clone, ct);
                await Select(r, clone);
                Check.Equal("*0\r\n", await r.CommandAsync("FT._LIST"), "a clone of a snapshot with no catalog has no indexes");
                Check.Equal("$5\r\nhello\r\n", await r.CommandAsync("HGET", "doc:1", "title"), "but has the objects");

                await Select(r, name);
                await SetUpAsync(r, name, false);
            }

            // The manifest a rebuild registers from carries the catalog as the writer writes it.
            SearchCatalogExport catalog = await SearchCatalogTransfer.ExportAsync(engine, id, name, ct);
            Check.Equal("idx,jidx", String.Join(",", catalog.Indexes.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal)), "both indexes exported");
            SearchCatalogIndex idx = catalog.Indexes.First(i => i.Name == "idx");
            Check.Equal(1, idx.AlterArguments.Count, "the ALTER");
            Check.Equal("books", String.Join(",", idx.Aliases), "the alias");
            Check.Equal("fast,quick", String.Join(",", idx.SynonymGroups["g1"]), "the synonym group");
            Check.Equal("alpha,beta", String.Join(",", catalog.Dictionaries["words"]), "the dictionary");

            PepperXSerializer serializer = new PepperXSerializer();
            string manifest = "{\"FormatVersion\":1,\"Snapshot\":{\"Id\":\"snp_test\",\"Name\":\"m\"},\"SearchCatalog\":" + serializer.SerializeJson(catalog) + ",\"Objects\":[]}";
            SnapshotManifest parsed = serializer.DeserializeJson<SnapshotManifest>(manifest);
            Check.NotNull(parsed.SearchCatalog, "the catalog is read back");
            Check.Equal(2, parsed.SearchCatalog!.Indexes.Count, "with its indexes");
            Check.Equal(idx.CreateArguments.Count, parsed.SearchCatalog.Indexes.First(i => i.Name == "idx").CreateArguments.Count, "and their definitions");
            SnapshotManifest old = serializer.DeserializeJson<SnapshotManifest>("{\"FormatVersion\":1,\"Snapshot\":{\"Id\":\"snp_old\",\"Name\":\"m\"},\"Objects\":[]}");
            Check.True(old.SearchCatalog == null, "a manifest written before SN10 has none");
        }

        #endregion

        #region Helpers

        // Two indexes (hash with an ALTER, synonyms, and an alias; JSON), a dictionary, and documents.
        private static async Task SetUpAsync(RawResp r, string name, bool documents = true)
        {
            await Select(r, name);
            if (documents)
            {
                await Expect(r, "HSET", "doc:1", "title", "hello world", "n", "1", "color", "red");
                await Expect(r, "HSET", "doc:2", "title", "quick fox", "n", "2", "color", "blue");
                await Expect(r, "HSET", "doc:3", "title", "hello fast", "n", "3", "color", "red");
                await Expect(r, "JSON.SET", "j:1", "$", "{\"name\":\"widget\"}");
            }
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.CREATE", "idx", "ON", "HASH", "PREFIX", "1", "doc:", "SCHEMA", "title", "TEXT", "n", "NUMERIC", "SORTABLE"), "FT.CREATE idx");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.ALTER", "idx", "SCHEMA", "ADD", "color", "TAG"), "FT.ALTER idx");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.SYNUPDATE", "idx", "g1", "fast", "quick"), "FT.SYNUPDATE");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.ALIASADD", "books", "idx"), "FT.ALIASADD");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.CREATE", "jidx", "ON", "JSON", "PREFIX", "1", "j:", "SCHEMA", "$.name", "AS", "name", "TEXT"), "FT.CREATE jidx");
            Check.Equal(":2\r\n", await r.CommandAsync("FT.DICTADD", "words", "alpha", "beta"), "FT.DICTADD");
        }

        // Objects and every kind of definition change after the snapshot.
        private static async Task ChangeEverythingAsync(RawResp r, string name)
        {
            await Select(r, name);
            await Expect(r, "HSET", "doc:4", "title", "hello again", "n", "4", "color", "red");
            await Expect(r, "HSET", "doc:1", "title", "goodbye");
            await Expect(r, "DEL", "doc:3");
            await Expect(r, "JSON.SET", "j:2", "$", "{\"name\":\"widget two\"}");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.ALTER", "idx", "SCHEMA", "ADD", "extra", "TEXT"), "a later ALTER");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.ALIASADD", "more-books", "idx"), "a later alias");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.SYNUPDATE", "idx", "g2", "hello", "hi"), "a later synonym group");
            Check.Equal(":1\r\n", await r.CommandAsync("FT.DICTADD", "words", "gamma"), "a later dictionary term");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.CREATE", "later", "ON", "HASH", "PREFIX", "1", "x:", "SCHEMA", "a", "TEXT"), "a later index");
            Check.Equal("+OK\r\n", await r.CommandAsync("FT.DROPINDEX", "jidx"), "a dropped index");
        }

        private static async Task<Dictionary<string, string>> QueryAllAsync(RawResp r, string name)
        {
            await Select(r, name);
            Dictionary<string, string> replies = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string[] q in _Queries)
            {
                string reply = await r.CommandAsync(q);
                if (q[0] == "FT._LIST") reply = String.Join(",", Elements(reply).OrderBy(e => e, StringComparer.Ordinal));
                replies[Key(q)] = reply;
            }
            return replies;
        }

        private static async Task ExpectSameAsync(RawResp r, string container, Dictionary<string, string> expected, string what)
        {
            Dictionary<string, string> actual = await QueryAllAsync(r, container);
            foreach (KeyValuePair<string, string> kv in expected)
            {
                Check.Equal(kv.Value, actual[kv.Key], what + ": " + kv.Key);
            }
        }

        private static string Key(string[] query)
        {
            return String.Join(" ", query);
        }

        // The bulk strings of a flat RESP2 array.
        private static List<string> Elements(string reply)
        {
            List<string> items = new List<string>();
            string[] lines = reply.Split("\r\n");
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("$", StringComparison.Ordinal) && i + 1 < lines.Length)
                {
                    items.Add(lines[i + 1]);
                    i++;
                }
            }
            return items;
        }

        private static async Task Select(RawResp r, string container)
        {
            Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SELECT", container), "select " + container);
        }

        private static async Task Expect(RawResp r, params string[] args)
        {
            string reply = await r.CommandAsync(args);
            Check.True(!reply.StartsWith("-", StringComparison.Ordinal), String.Join(" ", args) + ": " + reply);
        }

        private static List<string> B64(params string[] args)
        {
            return args.Select(a => Convert.ToBase64String(Encoding.UTF8.GetBytes(a))).ToList();
        }

        private static StringContent Json(string body)
        {
            return new StringContent(body, Encoding.UTF8, "application/json");
        }

        private static string NewName()
        {
            return "csr-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        private static async Task<string> NewContainerAsync(HttpClient client, CancellationToken ct)
        {
            string name = NewName();
            HttpResponseMessage created = await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
            Check.True(created.IsSuccessStatusCode, "container: " + await created.Content.ReadAsStringAsync(ct));
            return name;
        }

        private static async Task SnapshotAsync(HttpClient client, string container, string snapshot, CancellationToken ct)
        {
            HttpResponseMessage created = await client.PostAsync("/v1.0/containers/" + container + "/snapshots", Json("{\"Name\":\"" + snapshot + "\"}"), ct);
            Check.Equal(HttpStatusCode.Created, created.StatusCode, "snapshot " + snapshot + ": " + await created.Content.ReadAsStringAsync(ct));
        }

        private static async Task CloneAsync(HttpClient client, string route, string clone, CancellationToken ct)
        {
            HttpResponseMessage started = await client.PostAsync(route, Json("{\"Name\":\"" + clone + "\",\"Wait\":true}"), ct);
            Check.Equal(HttpStatusCode.Created, started.StatusCode, "clone: " + await started.Content.ReadAsStringAsync(ct));
            JsonNode record = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + clone + "/clone", ct))!;
            Check.Equal("Ready", (string)record["State"]!, "clone ready: " + record.ToJsonString());
        }

        private static async Task<JsonNode> RestoreIntoAsync(HttpClient client, string container, string snapshot, string target, CancellationToken ct)
        {
            HttpResponseMessage restored = await client.PostAsync("/v1.0/containers/" + container + "/snapshots/" + snapshot + "/restore", Json("{\"TargetContainer\":\"" + target + "\",\"All\":true}"), ct);
            string body = await restored.Content.ReadAsStringAsync(ct);
            Check.Equal(HttpStatusCode.OK, restored.StatusCode, "restore into " + target + ": " + body);
            return JsonNode.Parse(body)!;
        }

        #endregion
    }
}
