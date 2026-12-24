namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Storage.Distributed;
    using Touchstone.Core;

    /// <summary>
    /// T-BIN-61 to T-BIN-74 (V020_PLAN.md Appendix A, M24-04 to M24-06): binary keys in durable storage. The
    /// <c>bytea</c> key columns and their indexes, the upgrade of text keys, SCAN and prefix listing over bytes,
    /// byte-order listing in both modes, <c>Storage.MaxKeyBytes</c>, keyspace notifications and blocking wake-ups
    /// with exact key bytes (one node and two), rehydration, time series snapshots, and backups.
    /// </summary>
    public static class BinaryKeyStorageSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public static string SuiteId => _SuiteId;

        #endregion

        #region Private-Members

        private static readonly string _SuiteId = "BinaryKeyStorage";
        private static readonly string _NoPostgres = "PostgreSQL test database unavailable";
        private const int _PartBytes = 200;
        private static readonly string _UpgradeRespKey = "r\u00e9sum\u00e9:\u4e2d\U0001F600";

        // Keys whose UTF-16 ordinal order differs from their byte order (U+FF21 and U+E000 sort after the
        // surrogate pair of U+1F600 in UTF-16, before it in UTF-8), plus invalid bytes and a C0 control (NUL cannot be in a key since 0.7.0, F15).
        private static readonly byte[][] _OrderKeys = new byte[][]
        {
            new byte[] { 0x61 },
            new byte[] { 0x61, 0x01 },
            new byte[] { 0x61, 0x01, 0x62 },
            new byte[] { 0xC3, 0xA9 },
            new byte[] { 0xEE, 0x80, 0x80 },
            new byte[] { 0xEF, 0xBC, 0xA1 },
            new byte[] { 0xF0, 0x9F, 0x98, 0x80 },
            new byte[] { 0x80 },
            new byte[] { 0xFE },
            new byte[] { 0xFF },
            new byte[] { 0xFF, 0x01 },
            new byte[] { 0xFF, 0xFF },
            new byte[] { 0xFF, 0xFF, 0x01 },
            new byte[] { 0xFF, 0xFF, 0xFF }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable; T-BIN-65 and T-BIN-66 compare with Memory inside the case).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.Add(Case("T-BIN-61", "The key columns are bytea, both extents key indexes are rebuilt over bytes, and no pattern_ops index remains", SchemaAsync));
            cases.Add(Case("T-BIN-62", "A v0.1.4 database with accented, CJK, and emoji keys upgrades with every key's bytes unchanged", UpgradeAsync));
            cases.Add(Case("T-BIN-63", "SCAN over 300 binary keys returns each exactly once and completes", ScanCoverageAsync));
            cases.Add(Case("T-BIN-64", "Prefix listing is a byte range: an all-0xFF prefix, a NUL prefix, an invalid byte, and an empty result", PrefixListingAsync));
            cases.Add(Case("T-BIN-65", "Key-ordered listing is byte order, identical in Durable and Memory, ascending and descending", ByteOrderAsync));
            cases.Add(Case("T-BIN-66", "Storage.MaxKeyBytes counts codec bytes on SET, HSET, RENAME, and COPY in Durable; Memory accepts the same keys", KeyLengthAsync));
            cases.Add(Case("T-BIN-67", "Keyspace notifications carry a binary key's exact bytes in channel and message (set, del)", NotificationsSetDelAsync));
            cases.Add(Case("T-BIN-68", "Keyspace notifications for rename and hset between binary keys carry exact bytes", NotificationsRenameAsync));
            cases.Add(Case("T-BIN-69", "2N: a write of a binary key on node A notifies a subscriber on node B with the exact bytes", TwoNodeNotificationAsync));
            cases.Add(Case("T-BIN-70", "2N: BLPOP on a binary key on node B is served by a push on node A with the exact key", TwoNodeBlockingAsync));
            cases.Add(Case("T-BIN-71", "rehydrate --mode Rebuild restores a binary-keyed string and hash; the PXE1 header carries KeyBase64", RebuildAsync));
            cases.Add(Case("T-BIN-72", "Time series rules between binary keys survive ts_rules and the snapshot codec byte for byte", TimeSeriesAsync));
            cases.Add(Case("T-BIN-73", "Backup restore of binary keys is byte-exact into the same container, a new container, and a fresh database", BackupRestoreAsync));
            cases.Add(Case("T-BIN-74", "The backup export and ObjectEvent JSON carry KeyBase64 for a binary key and Key for a text key", ExportJsonAsync));
            return new TestSuiteDescriptor(_SuiteId, "Binary keys in durable storage (T-BIN-61 to T-BIN-74)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, id, id + ": " + name, body, skipReason: PostgresTestFixture.IsAvailable() ? null : _NoPostgres);
        }

        #region Schema-and-Upgrade

        private static async Task SchemaAsync(CancellationToken ct)
        {
            IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
            await CheckSchemaAsync(driver, ct).ConfigureAwait(false);
        }

        private static async Task CheckSchemaAsync(IMetadataDatabaseDriver driver, CancellationToken ct)
        {
            string[][] columns = new string[][]
            {
                new string[] { "extents", "object_key" },
                new string[] { "search_changes", "object_key" },
                new string[] { "ts_rules", "destination_key" }
            };
            foreach (string[] c in columns)
            {
                object? type = await DurableTestHelper.ScalarAsync(driver,
                    "SELECT data_type FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = @p0 AND column_name = @p1;", ct, c[0], c[1]).ConfigureAwait(false);
                Check.Equal("bytea", type as string, c[0] + "." + c[1] + " type");
            }

            string scan = (await DurableTestHelper.ScalarAsync(driver, "SELECT indexdef FROM pg_indexes WHERE schemaname = current_schema() AND indexname = 'ix_extents_scan';", ct).ConfigureAwait(false) as string) ?? "(missing)";
            Check.True(scan.Contains("encode(object_key, 'hex'", StringComparison.Ordinal), "ix_extents_scan hashes the hex of the key bytes: " + scan);
            Check.True(scan.Contains("WHERE", StringComparison.Ordinal) && scan.Contains("Active", StringComparison.Ordinal), "ix_extents_scan is partial on Active: " + scan);
            string key = (await DurableTestHelper.ScalarAsync(driver, "SELECT indexdef FROM pg_indexes WHERE schemaname = current_schema() AND indexname = 'ix_extents_container_state_key';", ct).ConfigureAwait(false) as string) ?? "(missing)";
            Check.True(key.Contains("(container_id, state, object_key)", StringComparison.Ordinal), "ix_extents_container_state_key: " + key);
            long patternOps = Convert.ToInt64(await DurableTestHelper.ScalarAsync(driver, "SELECT count(*) FROM pg_indexes WHERE schemaname = current_schema() AND tablename IN ('extents', 'search_changes', 'ts_rules') AND indexdef LIKE '%pattern_ops%';", ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            Check.Equal(0L, patternOps, "no text_pattern_ops or varchar_pattern_ops index remains");
        }

        private static async Task UpgradeAsync(CancellationToken ct)
        {
            string[] texts = new string[] { "café/crème.txt", "日本語/文書.txt", "emoji/\U0001F600\U0001F680.txt", "mixed é中\U0001F600" };
            string dbName = await V014Fixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            string root = V014Fixture.ExtractStorage();
            try
            {
                // Insert non-ASCII keys into the v0.1.4 schema (varchar keys), pointing at an existing file.
                await using (NpgsqlConnection conn = new NpgsqlConnection(V014Fixture.ConnectionString(dbName)))
                {
                    await conn.OpenAsync(ct).ConfigureAwait(false);
                    foreach (string text in texts)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(
                            "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, content_type, storage_driver, storage_location, has_metadata_object, md5) " +
                            "SELECT @id, container_id, @key, state, size_bytes, sha256, content_type, storage_driver, storage_location, has_metadata_object, md5 FROM extents WHERE object_key = 'reports/2026/q2.txt';", conn))
                        {
                            cmd.Parameters.AddWithValue("id", "ext_up" + Guid.NewGuid().ToString("N").Substring(0, 18));
                            cmd.Parameters.AddWithValue("key", text);
                            Check.Equal(1, await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false), "inserted " + text);
                        }
                    }

                    // One non-ASCII RESP string in the RESP container, holding the bytes of "resp:key" ("hello").
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(
                        "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, content_type, storage_driver, storage_location, has_metadata_object, md5) " +
                        "SELECT @id, container_id, @key, state, size_bytes, sha256, content_type, storage_driver, storage_location, has_metadata_object, md5 FROM extents WHERE object_key = 'resp:key';", conn))
                    {
                        cmd.Parameters.AddWithValue("id", "ext_up" + Guid.NewGuid().ToString("N").Substring(0, 18));
                        cmd.Parameters.AddWithValue("key", _UpgradeRespKey);
                        Check.Equal(1, await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false), "inserted the RESP key");
                    }
                }

                await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct).ConfigureAwait(false))
                {
                    await V014Fixture.ConvertAsync(driver, root, ct).ConfigureAwait(false);
                }
                await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct).ConfigureAwait(false))
                using (ServiceStack stack = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                {
                    await CheckSchemaAsync(driver, ct).ConfigureAwait(false);

                    // The stored bytes are the UTF-8 of every key, the fixture's ASCII keys included.
                    List<string> stored = new List<string>();
                    await using (NpgsqlCommand cmd = DurableTestHelper.Pg(driver).DataSource.CreateCommand("SELECT object_key FROM extents WHERE container_id = @c AND state = 'Active' ORDER BY object_key;"))
                    {
                        cmd.Parameters.AddWithValue("c", V014Fixture.DocsContainerId);
                        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(ct).ConfigureAwait(false)) stored.Add(Convert.ToHexString(reader.GetFieldValue<byte[]>(0)));
                        }
                    }
                    foreach (string text in texts)
                    {
                        Check.True(stored.Contains(Convert.ToHexString(Encoding.UTF8.GetBytes(text))), "UTF-8 bytes of " + text + " stored");
                    }
                    Check.True(stored.Contains(Convert.ToHexString(Encoding.UTF8.GetBytes("reports/2026/q1.txt"))), "a fixture ASCII key keeps its bytes");

                    // Readable by key through the driver and the read service.
                    foreach (string text in texts)
                    {
                        Extent? row = await driver.Extents.ReadActiveAsync(V014Fixture.DocsContainerId, text, ct).ConfigureAwait(false);
                        Check.NotNull(row, "row found by key " + text);
                        Check.Equal(text, row!.Key, "key decodes back to the text");
                        Check.True(RedisKeyCodec.IsText(row.Key), "upgraded key is text");
                        byte[]? payload = await ReadBytesAsync(stack, V014Fixture.DocsContainerName, text, ct).ConfigureAwait(false);
                        Check.NotNull(payload, "payload read through the read service for " + text);
                    }
                    Check.Equal("first quarter report (revised)", Encoding.UTF8.GetString((await ReadBytesAsync(stack, V014Fixture.DocsContainerName, "reports/2026/q1.txt", ct).ConfigureAwait(false))!), "fixture object read after the upgrade");

                    // Listing by key is in byte order.
                    EnumerationResult<Extent> listed = await driver.Extents.EnumerateAsync(V014Fixture.DocsContainerId, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending, MaxResults = 100 }, ct).ConfigureAwait(false);
                    List<string> keys = listed.Objects.Select(e => e.Key).ToList();
                    List<string> expected = new List<string>(keys);
                    expected.Sort(RedisKeyComparer.Instance);
                    Check.Equal(String.Join(" | ", expected), String.Join(" | ", keys), "upgraded keys list in byte order");
                }

                TestStorage.Close(root);
                // A server over the upgraded database and storage reads the keys over REST and RESP.
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, settings =>
                {
                    settings.Database = TestEnvironment.SettingsFor(dbName);
                    TestStorage.HostInProcess(settings, root);
                }, ct).ConfigureAwait(false))
                {
                    foreach (string text in texts)
                    {
                        using (HttpResponseMessage response = await server.Client.GetAsync("/v1.0/containers/" + V014Fixture.DocsContainerName + "/object?key=" + Uri.EscapeDataString(text), ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)response.StatusCode, "REST read of " + text);
                        }
                    }
                    using (RawResp r = await RawResp.ConnectAsync(Endpoint(server.RespPort), ct).ConfigureAwait(false))
                    {
                        Container cache = (await ReadContainerAsync(dbName, V014Fixture.RespContainerId, ct).ConfigureAwait(false))!;
                        await r.CommandAsync("SELECT", (cache.RespDatabaseIndex ?? 0).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        Check.Equal("$5\r\nhello\r\n", await r.CommandAsync(new byte[][] { B("GET"), Encoding.UTF8.GetBytes(_UpgradeRespKey) }).ConfigureAwait(false), "RESP GET of the upgraded non-ASCII key");
                        Check.Equal("$5\r\nhello\r\n", await r.CommandAsync("GET", "resp:key").ConfigureAwait(false), "RESP GET of the fixture's ASCII key");
                    }
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(dbName, CancellationToken.None).ConfigureAwait(false);
            }
        }

        #endregion

        #region Scan-and-Listing

        private static async Task ScanCoverageAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            string endpoint = Endpoint(server.RespPort);
            string prefix = Prefix();
            HashSet<string> expected = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using (RawResp client = await RawResp.ConnectAsync(endpoint, ct).ConfigureAwait(false))
                {
                    Random random = new Random(61);
                    for (int i = 0; i < 300; i++)
                    {
                        byte[] tail = new byte[1 + random.Next(6)];
                        random.NextBytes(tail);
                        // NUL and '/' would make a key that is not a file path (F15).
                        for (int j = 0; j < tail.Length; j++) if (tail[j] == 0x00 || tail[j] == 0x2F) tail[j] = 0x7F;
                        tail[0] = (byte)(i % 3 == 0 ? 0x01 : i % 3 == 1 ? 0xFF : 0x80);
                        byte[] suffix = Encoding.ASCII.GetBytes(i.ToString(CultureInfo.InvariantCulture));
                        byte[] key = Cat(Cat(B(prefix), tail), suffix);
                        if (!expected.Add(Encoding.Latin1.GetString(key))) continue;
                        Check.Equal("+OK\r\n", await client.CommandAsync(new byte[][] { B("SET"), key, B("v") }).ConfigureAwait(false), "SET key " + i);
                    }

                    List<string> seen = new List<string>();
                    string cursor = "0";
                    int rounds = 0;
                    do
                    {
                        RespWireNode page = RespWireNode.Parse(await client.CommandAsync(new byte[][] { B("SCAN"), B(cursor), B("MATCH"), B(prefix + "*"), B("COUNT"), B("7") }).ConfigureAwait(false));
                        cursor = page.Children[0].Text;
                        foreach (RespWireNode k in page.Children[1].Children) seen.Add(k.Text);
                        Check.True(++rounds < 100000, "SCAN completes");
                    }
                    while (cursor != "0");

                    HashSet<string> distinct = new HashSet<string>(seen, StringComparer.Ordinal);
                    Check.Equal(expected.Count, distinct.Count, "every key returned");
                    Check.True(distinct.SetEquals(expected), "the returned keys are exactly the written bytes");
                    Check.True(seen.Count <= expected.Count * 2, "no runaway duplication: " + seen.Count);

                    string random1 = await client.CommandAsync("RANDOMKEY").ConfigureAwait(false);
                    Check.True(random1.StartsWith("$", StringComparison.Ordinal), "RANDOMKEY returns a key: " + RedisParityRunner.Escape(random1));
                }
            }
            finally
            {
                await DeleteAsync(endpoint, expected).ConfigureAwait(false);
            }
        }

        private static async Task PrefixListingAsync(CancellationToken ct)
        {
            IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
            Container c = await DbTest.NewContainerAsync(driver, ct).ConfigureAwait(false);
            foreach (byte[] k in _OrderKeys) await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, RedisKeyCodec.Decode(k), 1), ct).ConfigureAwait(false);

            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0xFF, 0xFF }, "FFFF,FFFF01,FFFFFF", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0xFF }, "FF,FF01,FFFF,FFFF01,FFFFFF", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0xFF, 0xFF, 0xFF }, "FFFFFF", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0x61, 0x01 }, "6101,610162", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0x80 }, "80", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0xEF, 0xBC, 0xA1 }, "EFBCA1", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0xF0, 0x9F }, "F09F9880", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0x7A, 0x7A }, "", ct).ConfigureAwait(false);
            await ExpectPrefixAsync(driver, c.Id, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, "", ct).ConfigureAwait(false);

            // A suffix filter matches bytes, with LIKE metacharacters taken literally.
            await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "x%_\\" + RedisKeyCodec.Decode(new byte[] { 0xFF }), 1), ct).ConfigureAwait(false);
            await driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "xab" + RedisKeyCodec.Decode(new byte[] { 0xFF }), 1), ct).ConfigureAwait(false);
            EnumerationResult<Extent> suffix = await driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending, MaxResults = 100, Suffix = "%_\\" + RedisKeyCodec.Decode(new byte[] { 0xFF }) }, ct).ConfigureAwait(false);
            Check.Equal("78255F5CFF", String.Join(",", suffix.Objects.Select(e => Convert.ToHexString(RedisKeyCodec.Encode(e.Key)))), "suffix filter over bytes with escaped metacharacters");

            // REST prefix listing over the same byte range, with a multi-byte prefix and an empty result.
            await DataTypeApi.ClientAsync(ct).ConfigureAwait(false);
            string container = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                foreach (string k in new string[] { "pr\u00e9/a", "pr\u00e9/b", "pr\u00e8/c", "pr/d", "pr\u00e9.x" })
                {
                    await DataTypeApi.CommandAsync(container, k, "SET", new object?[] { "v" }, ct).ConfigureAwait(false);
                }
                HttpClient client = await DataTypeApi.ClientAsync(ct).ConfigureAwait(false);
                Check.Equal("pr\u00e9.x,pr\u00e9/a,pr\u00e9/b", await RestKeysAsync(client, container, "pr\u00e9", ct).ConfigureAwait(false), "REST prefix with a two-byte character");
                Check.Equal("pr\u00e9/a,pr\u00e9/b", await RestKeysAsync(client, container, "pr\u00e9/", ct).ConfigureAwait(false), "REST prefix ending after the character");
                Check.Equal("", await RestKeysAsync(client, container, "zz", ct).ConfigureAwait(false), "REST prefix with no match");
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(container, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> RestKeysAsync(HttpClient client, string container, string prefix, CancellationToken ct)
        {
            string body = await client.GetStringAsync("/v1.0/containers/" + container + "/objects?maxResults=100&prefix=" + Uri.EscapeDataString(prefix), ct).ConfigureAwait(false);
            List<string> keys = new List<string>();
            using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(body))
            {
                foreach (System.Text.Json.JsonElement o in doc.RootElement.GetProperty("Objects").EnumerateArray()) keys.Add(o.GetProperty("Key").GetString() ?? "(null)");
            }
            keys.Sort(RedisKeyComparer.Instance);
            return String.Join(",", keys);
        }

        private static async Task ExpectPrefixAsync(IMetadataDatabaseDriver driver, string containerId, byte[] prefix, string expectedHex, CancellationToken ct)
        {
            EnumerationResult<Extent> result = await driver.Extents.EnumerateAsync(containerId, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending, MaxResults = 100, Prefix = RedisKeyCodec.Decode(prefix) }, ct).ConfigureAwait(false);
            string actual = String.Join(",", result.Objects.Select(e => Convert.ToHexString(RedisKeyCodec.Encode(e.Key))));
            Check.Equal(expectedHex, actual, "prefix " + Convert.ToHexString(prefix));
        }

        private static async Task ByteOrderAsync(CancellationToken ct)
        {
            IMetadataDatabaseDriver durable = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
            List<string> expected = _OrderKeys.Select(k => Convert.ToHexString(k)).ToList();
            expected.Sort(StringComparer.Ordinal);
            List<string> descending = new List<string>(expected);
            descending.Reverse();

            Container dc = await DbTest.NewContainerAsync(durable, ct).ConfigureAwait(false);
            foreach (byte[] k in _OrderKeys.Reverse()) await durable.Extents.CreateAsync(DbTest.MakeExtent(dc.Id, RedisKeyCodec.Decode(k), 1), ct).ConfigureAwait(false);
            string durableAsc = await ListHexAsync(durable, dc.Id, EnumerationOrderEnum.KeyAscending, ct).ConfigureAwait(false);
            string durableDesc = await ListHexAsync(durable, dc.Id, EnumerationOrderEnum.KeyDescending, ct).ConfigureAwait(false);

            string memoryAsc;
            string memoryDesc;
            await using (IMetadataDatabaseDriver memory = TestTarget.NewMemoryMetadata(TestTarget.NewStore()))
            {
                Container mc = await DbTest.NewContainerAsync(memory, ct).ConfigureAwait(false);
                foreach (byte[] k in _OrderKeys.Reverse()) await memory.Extents.CreateAsync(DbTest.MakeExtent(mc.Id, RedisKeyCodec.Decode(k), 1), ct).ConfigureAwait(false);
                memoryAsc = await ListHexAsync(memory, mc.Id, EnumerationOrderEnum.KeyAscending, ct).ConfigureAwait(false);
                memoryDesc = await ListHexAsync(memory, mc.Id, EnumerationOrderEnum.KeyDescending, ct).ConfigureAwait(false);
            }

            Check.Equal(String.Join(",", expected), durableAsc, "Durable ascending is byte order");
            Check.Equal(String.Join(",", descending), durableDesc, "Durable descending is reverse byte order");
            Check.Equal(durableAsc, memoryAsc, "Memory ascending matches Durable");
            Check.Equal(durableDesc, memoryDesc, "Memory descending matches Durable");
        }

        private static async Task<string> ListHexAsync(IMetadataDatabaseDriver driver, string containerId, EnumerationOrderEnum order, CancellationToken ct)
        {
            // Pages of three, to cross page boundaries.
            List<string> all = new List<string>();
            for (int skip = 0; skip < 100; skip += 3)
            {
                EnumerationResult<Extent> page = await driver.Extents.EnumerateAsync(containerId, new EnumerationQuery { Ordering = order, MaxResults = 3, Skip = skip }, ct).ConfigureAwait(false);
                foreach (Extent e in page.Objects) all.Add(Convert.ToHexString(RedisKeyCodec.Encode(e.Key)));
                if (page.Objects.Count < 3) break;
            }
            return String.Join(",", all);
        }

        #endregion

        #region Key-Length

        private static async Task KeyLengthAsync(CancellationToken ct)
        {
            RestTestServer durable = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            RestTestServer memory = await SharedServer.GetAsync(TestTargetEnum.Memory, ct).ConfigureAwait(false);
            int max = durable.Settings!.Storage.MaxKeyBytes;
            string error = "-ERR key exceeds Storage.MaxKeyBytes (" + max.ToString(CultureInfo.InvariantCulture) + " bytes) in Durable mode\r\n";
            string prefix = Prefix();

            // At the limit in bytes; one byte over where the last character is two bytes (so the char count is at the limit).
            // Since 0.7.0 a key is a path whose parts are at most 255 bytes (F15), so the long keys hold a '/' every 200 bytes.
            byte[] atLimit = Cat(B(prefix), FillParts(0x61, max - prefix.Length));
            byte[] over = Cat(Cat(B(prefix), FillParts(0x62, max - prefix.Length - 1)), new byte[] { 0xC3, 0xA9 });
            byte[] overBinary = Cat(B(prefix), FillParts(0xFF, max - prefix.Length + 1));
            Check.Equal(max, atLimit.Length, "at-limit key length");
            Check.Equal(max + 1, over.Length, "over key length");
            Check.True(RedisKeyCodec.Decode(over).Length <= max, "the over key has no more chars than the limit");

            string durableEndpoint = Endpoint(durable.RespPort);
            try
            {
                using (RawResp d = await RawResp.ConnectAsync(durableEndpoint, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await d.CommandAsync(new byte[][] { B("SET"), atLimit, B("v") }).ConfigureAwait(false), "SET at the limit");
                    Check.Equal("$1\r\nv\r\n", await d.CommandAsync(new byte[][] { B("GET"), atLimit }).ConfigureAwait(false), "GET at the limit");
                    Check.Equal(":1\r\n", await d.CommandAsync(new byte[][] { B("DEL"), atLimit }).ConfigureAwait(false), "DEL at the limit");
                    Check.Equal(":1\r\n", await d.CommandAsync(new byte[][] { B("HSET"), atLimit, B("f"), B("v") }).ConfigureAwait(false), "HSET at the limit");
                    Check.Equal(":1\r\n", await d.CommandAsync(new byte[][] { B("DEL"), atLimit }).ConfigureAwait(false), "DEL hash at the limit");

                    Check.Equal(error, await d.CommandAsync(new byte[][] { B("SET"), over, B("v") }).ConfigureAwait(false), "SET one byte over");
                    Check.Equal(error, await d.CommandAsync(new byte[][] { B("SET"), overBinary, B("v") }).ConfigureAwait(false), "SET one binary byte over");
                    Check.Equal(error, await d.CommandAsync(new byte[][] { B("HSET"), over, B("f"), B("v") }).ConfigureAwait(false), "HSET one byte over");
                    Check.Equal(error, await d.CommandAsync(new byte[][] { B("RPUSH"), overBinary, B("e") }).ConfigureAwait(false), "RPUSH one byte over");

                    byte[] source = Cat(B(prefix), B("src"));
                    Check.Equal("+OK\r\n", await d.CommandAsync(new byte[][] { B("SET"), source, B("s") }).ConfigureAwait(false), "SET source");
                    Check.Equal(error, await d.CommandAsync(new byte[][] { B("RENAME"), source, over }).ConfigureAwait(false), "RENAME to one byte over");
                    Check.Equal(error, await d.CommandAsync(new byte[][] { B("COPY"), source, over }).ConfigureAwait(false), "COPY to one byte over");
                    Check.Equal("$1\r\ns\r\n", await d.CommandAsync(new byte[][] { B("GET"), source }).ConfigureAwait(false), "the source is unchanged");
                    Check.Equal(":0\r\n", await d.CommandAsync(new byte[][] { B("EXISTS"), over, overBinary }).ConfigureAwait(false), "nothing created over the limit");
                    Check.Equal(":1\r\n", await d.CommandAsync(new byte[][] { B("COPY"), source, atLimit }).ConfigureAwait(false), "COPY to the limit");
                    Check.Equal(":1\r\n", await d.CommandAsync(new byte[][] { B("DEL"), atLimit }).ConfigureAwait(false), "DEL copy");
                    Check.Equal("+OK\r\n", await d.CommandAsync(new byte[][] { B("RENAME"), source, atLimit }).ConfigureAwait(false), "RENAME to the limit");
                    Check.Equal("$1\r\ns\r\n", await d.CommandAsync(new byte[][] { B("GET"), atLimit }).ConfigureAwait(false), "renamed at the limit");
                }
            }
            finally
            {
                await DeleteAsync(durableEndpoint, new string[] { Encoding.Latin1.GetString(atLimit), Encoding.Latin1.GetString(Cat(B(prefix), B("src"))) }).ConfigureAwait(false);
            }

            string memoryEndpoint = Endpoint(memory.RespPort);
            byte[] copy = Cat(over, B("c"));
            try
            {
                using (RawResp m = await RawResp.ConnectAsync(memoryEndpoint, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await m.CommandAsync(new byte[][] { B("SET"), over, B("v") }).ConfigureAwait(false), "Memory SET over the Durable limit");
                    Check.Equal(":1\r\n", await m.CommandAsync(new byte[][] { B("HSET"), overBinary, B("f"), B("v") }).ConfigureAwait(false), "Memory HSET over the Durable limit");
                    Check.Equal(":1\r\n", await m.CommandAsync(new byte[][] { B("COPY"), over, copy }).ConfigureAwait(false), "Memory COPY over the Durable limit");
                    Check.Equal(":1\r\n", await m.CommandAsync(new byte[][] { B("DEL"), copy }).ConfigureAwait(false), "Memory DEL copy");
                    Check.Equal("+OK\r\n", await m.CommandAsync(new byte[][] { B("RENAME"), over, copy }).ConfigureAwait(false), "Memory RENAME over the Durable limit");
                    Check.Equal("$1\r\nv\r\n", await m.CommandAsync(new byte[][] { B("GET"), copy }).ConfigureAwait(false), "Memory GET renamed");
                }
            }
            finally
            {
                await DeleteAsync(memoryEndpoint, new string[] { Encoding.Latin1.GetString(over), Encoding.Latin1.GetString(overBinary), Encoding.Latin1.GetString(copy) }).ConfigureAwait(false);
            }
        }

        #endregion

        #region Notifications-and-Blocking

        private static async Task NotificationsSetDelAsync(CancellationToken ct)
        {
            byte[] key = Cat(B("n:"), new byte[] { 0xFF, 0x01, 0x6B, 0xC3, 0xA9, 0x80 });
            string k = Encoding.Latin1.GetString(key);
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, null, ct).ConfigureAwait(false))
            await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(server.RespPort, 0, "KEA", ct).ConfigureAwait(false))
            using (RespPushClient sub = await SubscribeAsync(server.RespPort, ct).ConfigureAwait(false))
            {
                await probe.Commands.CommandAsync(new byte[][] { B("SET"), key, B("v") }).ConfigureAwait(false);
                List<string> events = await WaitForLineAsync(sub, "KE set " + k, ct).ConfigureAwait(false);
                Check.True(events.Contains("KS " + k + " set"), "keyspace channel holds the key bytes: " + Show(events));
                Check.True(events.Contains("KE set " + k), "keyevent message is the key bytes: " + Show(events));
                await probe.Commands.CommandAsync(new byte[][] { B("DEL"), key }).ConfigureAwait(false);
                events = await WaitForLineAsync(sub, "KE del " + k, ct).ConfigureAwait(false);
                Check.True(events.Contains("KS " + k + " del") && events.Contains("KE del " + k), "del events: " + Show(events));
            }
        }

        private static async Task NotificationsRenameAsync(CancellationToken ct)
        {
            byte[] from = new byte[] { 0x72, 0x01, 0xFF };
            byte[] to = new byte[] { 0x72, 0x01, 0xF0, 0x9F, 0x98, 0x80 };
            string f = Encoding.Latin1.GetString(from);
            string t = Encoding.Latin1.GetString(to);
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, null, ct).ConfigureAwait(false))
            await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(server.RespPort, 0, "KEA", ct).ConfigureAwait(false))
            using (RespPushClient sub = await SubscribeAsync(server.RespPort, ct).ConfigureAwait(false))
            {
                await probe.Commands.CommandAsync(new byte[][] { B("HSET"), from, B("f"), B("v") }).ConfigureAwait(false);
                List<string> events = await WaitForLineAsync(sub, "KE hset " + f, ct).ConfigureAwait(false);
                Check.True(events.Contains("KS " + f + " hset") && events.Contains("KE hset " + f), "hset events: " + Show(events));
                await probe.Commands.CommandAsync(new byte[][] { B("RENAME"), from, to }).ConfigureAwait(false);
                events = await WaitForLineAsync(sub, "KE rename_to " + t, ct).ConfigureAwait(false);
                Check.True(events.Contains("KS " + f + " rename_from"), "rename_from on the source bytes: " + Show(events));
                Check.True(events.Contains("KS " + t + " rename_to"), "rename_to on the destination bytes: " + Show(events));
                Check.True(events.Contains("KE rename_from " + f) && events.Contains("KE rename_to " + t), "keyevent messages: " + Show(events));
            }
        }

        private static async Task TwoNodeNotificationAsync(CancellationToken ct)
        {
            byte[] key = new byte[] { 0x32, 0x6E, 0x01, 0xFF, 0x80, 0xE2, 0x82 };
            string k = Encoding.Latin1.GetString(key);
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
            using (RespPushClient a = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
            await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(cluster.RespPortB, 0, "KEA", ct).ConfigureAwait(false))
            using (RespPushClient sub = await SubscribeAsync(cluster.RespPortB, ct).ConfigureAwait(false))
            {
                await a.CommandAsync("SET", "warm", "v").ConfigureAwait(false);
                List<string> warm = await WaitForLineAsync(sub, "KE set warm", ct).ConfigureAwait(false);
                Check.True(warm.Contains("KE set warm"), "the first remote event arrives: " + Show(warm));
                await a.CommandAsync(new byte[][] { B("SET"), key, B("v") }).ConfigureAwait(false);
                List<string> seen = await WaitForLineAsync(sub, "KE set " + k, ct).ConfigureAwait(false);
                Check.True(seen.Contains("KS " + k + " set"), "keyspace event from node A with the exact bytes: " + Show(seen));
                Check.True(seen.Contains("KE set " + k), "keyevent from node A with the exact bytes: " + Show(seen));
            }
        }

        private static async Task<RespPushClient> SubscribeAsync(int port, CancellationToken ct)
        {
            RespPushClient sub = await RespPushClient.ConnectAsync(port, ct).ConfigureAwait(false);
            await sub.CommandAsync("PSUBSCRIBE", "__key*@0__:*").ConfigureAwait(false);
            return sub;
        }

        // Read pmessage frames until a line arrives; lines keep the wire bytes as Latin-1 chars (no UTF-8 decoding).
        private static async Task<List<string>> WaitForLineAsync(RespPushClient sub, string line, CancellationToken ct)
        {
            List<string> seen = new List<string>();
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (DateTime.UtcNow < until)
            {
                string frame = await sub.ReadAsync(until - DateTime.UtcNow, ct).ConfigureAwait(false);
                if (frame == RespPushClient.Nothing || frame == RespPushClient.Closed) break;
                List<string> items = BulkItems(frame);
                for (int i = 0; i + 3 < items.Count; i++)
                {
                    if (items[i] != "pmessage") continue;
                    string channel = items[i + 2];
                    int at = channel.IndexOf("__:", StringComparison.Ordinal);
                    if (at < 0) continue;
                    string rest = channel.Substring(at + 3);
                    string described = (channel.StartsWith("__keyspace@", StringComparison.Ordinal) ? "KS " + rest + " " : "KE " + rest + " ") + items[i + 3];
                    seen.Add(described);
                    i += 3;
                }
                if (seen.Contains(line)) break;
            }
            return seen;
        }

        private static List<string> BulkItems(string wire)
        {
            List<string> items = new List<string>();
            int pos = 0;
            while (pos < wire.Length)
            {
                char c = wire[pos];
                int eol = wire.IndexOf("\r\n", pos, StringComparison.Ordinal);
                if (eol < 0) break;
                if (c == '$')
                {
                    int len = Int32.Parse(wire.Substring(pos + 1, eol - pos - 1), CultureInfo.InvariantCulture);
                    if (len < 0)
                    {
                        pos = eol + 2;
                        continue;
                    }
                    items.Add(wire.Substring(eol + 2, len));
                    pos = eol + 2 + len + 2;
                }
                else
                {
                    pos = eol + 2;
                }
            }
            return items;
        }

        private static async Task TwoNodeBlockingAsync(CancellationToken ct)
        {
            byte[] key = new byte[] { 0x62, 0x01, 0xFF, 0xFE, 0xC3, 0x28 };
            string k = Encoding.Latin1.GetString(key);
            byte[] decoy = new byte[] { 0x62, 0x01, 0xFF, 0xFE, 0xC3, 0x29 };
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
            using (RespPushClient waiter = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
            using (RespPushClient writer = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
            {
                await waiter.SendAsync(new byte[][] { B("BLPOP"), key, B("10") }).ConfigureAwait(false);
                Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false), "blocked");
                Check.Equal(":1\r\n", await writer.CommandAsync(new byte[][] { B("RPUSH"), decoy, B("y") }).ConfigureAwait(false), "a push to a key one byte away");
                Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false), "a different key does not serve the waiter");
                Check.Equal(":1\r\n", await writer.CommandAsync(new byte[][] { B("RPUSH"), key, B("x") }).ConfigureAwait(false), "pushed on the other node");
                string reply = await waiter.ReadAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                Check.Equal("*2\r\n$" + key.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + k + "\r\n$1\r\nx\r\n", reply, "served across nodes with the exact key");
                Check.Equal(":0\r\n", await writer.CommandAsync(new byte[][] { B("EXISTS"), key }).ConfigureAwait(false), "consumed once");
                Check.Equal(":1\r\n", await writer.CommandAsync(new byte[][] { B("EXISTS"), decoy }).ConfigureAwait(false), "the decoy is untouched");
            }
        }

        #endregion

        #region Rehydration-and-Snapshots

        private static async Task RebuildAsync(CancellationToken ct)
        {
            string stringKey = RedisKeyCodec.Decode(new byte[] { 0x73, 0x01, 0xFF, 0x80, 0xF0, 0x9F, 0x98, 0x80 });
            string hashKey = RedisKeyCodec.Decode(new byte[] { 0x68, 0xC3, 0x28, 0x01 });
            byte[] payload = new byte[] { 0x00, 0x01, 0xFF, 0x7F };
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                ObjectWriteResponse written = await stack.Writes.WriteAsync(c.Name, stringKey, new MemoryStream(payload), "application/octet-stream", null, null, null, false, ct).ConfigureAwait(false);
                Extent stringRow = (await stack.Db.Extents.ReadByIdAsync(written.ExtentId, ct).ConfigureAwait(false))!;
                Check.Equal(stringKey, stringRow.Key, "string row key");

                // The PXE1 header carries KeyBase64 for a non-text key and reads back to the same key.
                ExtentHeader header = await stack.Storage.ReadHeaderAsync(stringRow.StorageLocation, ct).ConfigureAwait(false);
                Check.Equal(stringKey, header.Key, "header key read back");
                Check.Equal(RedisKeyCodec.ToBase64(stringKey), header.KeyBase64 ?? "(null)", "header KeyBase64");
                string headerJson = new PepperXSerializer().SerializeJson(header, false) ?? String.Empty;
                Check.True(headerJson.Contains("\"KeyBase64\":\"" + RedisKeyCodec.ToBase64(stringKey) + "\"", StringComparison.Ordinal), "header JSON has KeyBase64: " + headerJson);

                Extent hashRow = await DurableTestHelper.SeedAsync(stack.Db, c.Id, hashKey, DurableTestHelper.Hash("f1", "v1", "f2", "v2"), ct).ConfigureAwait(false);
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                {
                    Check.True(await writer.WriteSnapshotAsync(hashRow.Id, ct).ConfigureAwait(false), "snapshot written");
                }
                byte[] expected = (await DurableTestHelper.EncodedAsync(stack.Db, hashRow.Id, ct).ConfigureAwait(false))!;

                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(fresh, root, "rebuild", null, ct).ConfigureAwait(false);
                    RehydrationReport report = await new RehydrationService(fresh, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                    Check.Equal(1L, report.StructuredRestored, "hash restored: " + String.Join(" | ", report.Drift));
                    Extent? s = await fresh.Extents.ReadActiveAsync(c.Id, stringKey, ct).ConfigureAwait(false);
                    Check.NotNull(s, "string row rebuilt under its binary key: " + String.Join(" | ", report.Drift));
                    Check.Equal(written.ExtentId, s!.Id, "same extent");
                    Extent h = (await fresh.Extents.ReadByIdAsync(hashRow.Id, ct).ConfigureAwait(false))!;
                    Check.Equal(Convert.ToHexString(RedisKeyCodec.Encode(hashKey)), Convert.ToHexString(RedisKeyCodec.Encode(h.Key)), "hash key bytes");
                    Check.True(DurableTestHelper.Same(expected, (await DurableTestHelper.EncodedAsync(fresh, hashRow.Id, ct).ConfigureAwait(false))!), "hash members identical");
                    using (ServiceStack rebuilt = await ServiceStack.CreateAsync(fresh, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                    {
                        byte[]? read = await ReadBytesAsync(rebuilt, c.Name, stringKey, ct).ConfigureAwait(false);
                        Check.True(read != null && read.SequenceEqual(payload), "string payload read by its binary key after the rebuild");
                    }
                }, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task TimeSeriesAsync(CancellationToken ct)
        {
            byte[] src = new byte[] { 0x74, 0x01, 0xFF, 0x73 };
            byte[] dst = new byte[] { 0x74, 0x01, 0xFF, 0x64, 0xC3 };
            byte[] dst2 = new byte[] { 0x74, 0x01, 0xE2, 0x82, 0xAC };
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, null, ct).ConfigureAwait(false))
            {
                using (RawResp r = await RawResp.ConnectAsync(Endpoint(server.RespPort), ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await r.CommandAsync(new byte[][] { B("TS.CREATE"), src }).ConfigureAwait(false), "TS.CREATE source");
                    Check.Equal("+OK\r\n", await r.CommandAsync(new byte[][] { B("TS.CREATE"), dst }).ConfigureAwait(false), "TS.CREATE destination");
                    Check.Equal("+OK\r\n", await r.CommandAsync(new byte[][] { B("TS.CREATE"), dst2 }).ConfigureAwait(false), "TS.CREATE destination 2");
                    Check.Equal("+OK\r\n", await r.CommandAsync(new byte[][] { B("TS.CREATERULE"), src, dst, B("AGGREGATION"), B("avg"), B("1000") }).ConfigureAwait(false), "rule 1");
                    Check.Equal("+OK\r\n", await r.CommandAsync(new byte[][] { B("TS.CREATERULE"), src, dst2, B("AGGREGATION"), B("max"), B("2000") }).ConfigureAwait(false), "rule 2");
                    await r.CommandAsync(new byte[][] { B("TS.ADD"), src, B("1000"), B("5") }).ConfigureAwait(false);
                    await r.CommandAsync(new byte[][] { B("TS.ADD"), src, B("3500"), B("7") }).ConfigureAwait(false);
                    string info = await r.CommandAsync(new byte[][] { B("TS.INFO"), src }).ConfigureAwait(false);
                    Check.True(info.Contains(Encoding.Latin1.GetString(dst), StringComparison.Ordinal) && info.Contains(Encoding.Latin1.GetString(dst2), StringComparison.Ordinal), "TS.INFO rules name the exact destination bytes: " + RedisParityRunner.Escape(info));
                    string dstInfo = await r.CommandAsync(new byte[][] { B("TS.INFO"), dst }).ConfigureAwait(false);
                    Check.True(dstInfo.Contains("$" + src.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + Encoding.Latin1.GetString(src) + "\r\n", StringComparison.Ordinal), "TS.INFO sourceKey is the exact bytes: " + RedisParityRunner.Escape(dstInfo));
                }

                await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(server.Settings!.Database, null, ct).ConfigureAwait(false))
                {
                    Container? c = await driver.Containers.ReadByRespDatabaseIndexAsync(0, ct).ConfigureAwait(false)
                        ?? await driver.Containers.ReadByNameAsync(server.Settings!.Resp.ContainerPrefix + "0", ct).ConfigureAwait(false);
                    Check.NotNull(c, "the container of RESP database 0");
                    Extent? srcRow = await driver.Extents.ReadActiveAsync(c!.Id, RedisKeyCodec.Decode(src), ct).ConfigureAwait(false);
                    Extent? dstRow = await driver.Extents.ReadActiveAsync(c.Id, RedisKeyCodec.Decode(dst), ct).ConfigureAwait(false);
                    Check.NotNull(srcRow, "source row");
                    Check.NotNull(dstRow, "destination row");
                    Check.NotNull(driver.StructuredValues, "structured value methods");
                    StructuredValueSnapshot? srcSnap = await driver.StructuredValues!.ReadSnapshotAsync(srcRow!.Id, ct).ConfigureAwait(false);
                    Check.NotNull(srcSnap, "source snapshot read");

                    TimeSeriesEnvelope source = (TimeSeriesEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(srcSnap!.Value));
                    List<string> rules = source.Meta.Rules.Select(x => Convert.ToHexString(RedisKeyCodec.Encode(x.DestinationKey))).OrderBy(x => x, StringComparer.Ordinal).ToList();
                    List<string> wanted = new List<string> { Convert.ToHexString(dst), Convert.ToHexString(dst2) };
                    wanted.Sort(StringComparer.Ordinal);
                    Check.Equal(String.Join(",", wanted), String.Join(",", rules), "rule destinations through ts_rules and the snapshot codec");

                    TimeSeriesEnvelope destination = (TimeSeriesEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode((await driver.StructuredValues!.ReadSnapshotAsync(dstRow!.Id, ct).ConfigureAwait(false))!.Value));
                    Check.Equal(Convert.ToHexString(src), destination.Meta.SourceKey == null ? "(null)" : Convert.ToHexString(RedisKeyCodec.Encode(destination.Meta.SourceKey)), "source key through the snapshot codec");
                }
            }
        }

        #endregion

        #region Backups-and-JSON

        private static async Task BackupRestoreAsync(CancellationToken ct)
        {
            string stringKey = RedisKeyCodec.Decode(new byte[] { 0x62, 0x01, 0xFF, 0x80 });
            string hashKey = RedisKeyCodec.Decode(new byte[] { 0x62, 0xC3, 0x28, 0xF0, 0x9F, 0x98, 0x80 });
            byte[] payload = Encoding.ASCII.GetBytes("binary keyed");
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                Backup backup;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                byte[] encodedHash;
                using (StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(stack, 3600))
                {
                    BackupService backups = NewBackups(stack, snapshots);
                    await stack.Writes.WriteAsync(c.Name, stringKey, new MemoryStream(payload), "text/plain", null, null, null, false, ct).ConfigureAwait(false);
                    Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, hashKey, DurableTestHelper.Hash("f", "v"), ct).ConfigureAwait(false);
                    encodedHash = (await DurableTestHelper.EncodedAsync(stack.Db, h.Id, ct).ConfigureAwait(false))!;
                    backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
                    Check.Equal(2L, backup.ObjectCount, "two objects backed up");

                    // Into a new container.
                    string target = DbTest.NewContainerName();
                    BackupRestoreResult restored = await backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct).ConfigureAwait(false);
                    Check.Equal(0L, restored.Failed, "no failures (new container)");
                    await ExpectRestoredAsync(stack, target, stringKey, payload, hashKey, encodedHash, "new container", ct).ConfigureAwait(false);

                    // Into the same container, after both keys are deleted.
                    await stack.Deletes.DeleteAsync(c.Name, stringKey, ct).ConfigureAwait(false);
                    await stack.Deletes.DeleteAsync(c.Name, hashKey, ct).ConfigureAwait(false);
                    Check.True(await stack.Db.Extents.ReadActiveAsync(c.Id, hashKey, ct).ConfigureAwait(false) == null, "hash deleted");
                    restored = await backups.RestoreAsync(backup.Id, null, ct).ConfigureAwait(false);
                    Check.Equal(0L, restored.Failed, "no failures (same container)");
                    await ExpectRestoredAsync(stack, c.Name, stringKey, payload, hashKey, encodedHash, "same container", ct).ConfigureAwait(false);
                }

                // rehydrate --from-backup: a fresh database over the same storage registers the backup from its export.
                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    using (ServiceStack other = await ServiceStack.CreateAsync(fresh, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                    using (StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(other, 3600))
                    {
                        BackupService backups = NewBackups(other, snapshots);
                        BackupRestoreResult restored = await backups.RestoreAsync(backup.Id, null, ct).ConfigureAwait(false);
                        Check.True(restored.Registered, "registered from its export");
                        Check.Equal(0L, restored.Failed, "no failures (fresh database)");
                        await ExpectRestoredAsync(other, c.Name, stringKey, payload, hashKey, encodedHash, "fresh database", ct).ConfigureAwait(false);
                    }
                }, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task ExpectRestoredAsync(ServiceStack stack, string containerName, string stringKey, byte[] payload, string hashKey, byte[] encodedHash, string label, CancellationToken ct)
        {
            Container t = (await stack.Db.Containers.ReadByNameAsync(containerName, ct).ConfigureAwait(false))!;
            byte[]? read = await ReadBytesAsync(stack, containerName, stringKey, ct).ConfigureAwait(false);
            Check.True(read != null && read.SequenceEqual(payload), label + ": string restored under its exact key");
            Extent? h = await stack.Db.Extents.ReadActiveAsync(t.Id, hashKey, ct).ConfigureAwait(false);
            Check.NotNull(h, label + ": hash restored under its exact key");
            Check.True(DurableTestHelper.Same(encodedHash, (await DurableTestHelper.EncodedAsync(stack.Db, h!.Id, ct).ConfigureAwait(false))!), label + ": hash members identical");
            EnumerationResult<Extent> listed = await stack.Db.Extents.EnumerateAsync(t.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending, MaxResults = 10 }, ct).ConfigureAwait(false);
            List<string> keys = listed.Objects.Select(e => Convert.ToHexString(RedisKeyCodec.Encode(e.Key))).ToList();
            List<string> wanted = new List<string> { Convert.ToHexString(RedisKeyCodec.Encode(stringKey)), Convert.ToHexString(RedisKeyCodec.Encode(hashKey)) };
            wanted.Sort(StringComparer.Ordinal);
            Check.Equal(String.Join(",", wanted), String.Join(",", keys), label + ": exactly the two keys, byte for byte");
        }

        private static async Task ExportJsonAsync(CancellationToken ct)
        {
            string binaryKey = RedisKeyCodec.Decode(new byte[] { 0x65, 0x01, 0xFF });
            string textKey = "text/é\U0001F600";
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                using (StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(stack, 3600))
                {
                    BackupService backups = NewBackups(stack, snapshots);
                    await stack.Writes.WriteAsync(c.Name, binaryKey, new MemoryStream(new byte[] { 1 }), null, null, null, null, false, ct).ConfigureAwait(false);
                    await stack.Writes.WriteAsync(c.Name, textKey, new MemoryStream(new byte[] { 2 }), null, null, null, null, false, ct).ConfigureAwait(false);
                    Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);

                    string raw;
                    await using (Stream stream = (await stack.Storage.OpenBackupExportAsync(backup.Id, ct).ConfigureAwait(false))!)
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        raw = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                    }
                    Check.True(raw.Contains("\"KeyBase64\": \"" + RedisKeyCodec.ToBase64(binaryKey) + "\"", StringComparison.Ordinal) || raw.Contains("\"KeyBase64\":\"" + RedisKeyCodec.ToBase64(binaryKey) + "\"", StringComparison.Ordinal), "export holds KeyBase64 for the binary key");
                    Check.False(raw.Contains("\\uDCFF", StringComparison.OrdinalIgnoreCase), "no escape code point leaks into the export");
                    Check.True(raw.Contains("text/", StringComparison.Ordinal), "export names the text key");

                    BackupExport export = (await backups.ReadExportAsync(backup.Id, ct).ConfigureAwait(false))!;
                    BackupObjectRecord b = export.Objects.Single(o => o.Key == binaryKey);
                    Check.Equal(RedisKeyCodec.ToBase64(binaryKey), b.KeyBase64 ?? "(null)", "binary record KeyBase64");
                    BackupObjectRecord t = export.Objects.Single(o => o.Key == textKey);
                    Check.True(t.KeyBase64 == null, "text record has no KeyBase64");
                }
            }, ct).ConfigureAwait(false);

            // ObjectEvent (cluster fan-out JSON) round-trips the exact key.
            PepperXSerializer serializer = new PepperXSerializer();
            ObjectEvent evt = new ObjectEvent { EventId = "e1", ContainerId = "c", ContainerName = "n", Key = binaryKey };
            string json = serializer.SerializeJson(evt, false) ?? String.Empty;
            Check.True(json.Contains("\"Key\":null", StringComparison.Ordinal), "a non-text key is null in Key: " + json);
            Check.True(json.Contains("\"KeyBase64\":\"" + RedisKeyCodec.ToBase64(binaryKey) + "\"", StringComparison.Ordinal), "and carried in KeyBase64: " + json);
            ObjectEvent back = serializer.DeserializeJson<ObjectEvent>(json);
            Check.Equal(Convert.ToHexString(RedisKeyCodec.Encode(binaryKey)), Convert.ToHexString(RedisKeyCodec.Encode(back.Key)), "event key bytes after the round trip");
            ObjectEvent text = serializer.DeserializeJson<ObjectEvent>(serializer.SerializeJson(new ObjectEvent { EventId = "e2", Key = textKey }, false)!);
            Check.Equal(textKey, text.Key, "a text key round-trips through Key");
            Check.True(text.KeyBase64 == null, "a text key has no KeyBase64");

            // A v0.1.4 header (Key only) still reads.
            ExtentHeader legacy = serializer.DeserializeJson<ExtentHeader>("{\"ExtentId\":\"x\",\"Key\":\"reports/q1.txt\"}");
            Check.Equal("reports/q1.txt", legacy.Key, "legacy header key");
        }

        private static BackupService NewBackups(ServiceStack stack, StructuredSnapshotWriter snapshots)
        {
            return new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, snapshots, stack.Events, stack.NodeId);
        }

        #endregion

        #region Helpers

        private static async Task<byte[]?> ReadBytesAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            ObjectReadHandle? handle;
            try
            {
                handle = await stack.Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.StatusCode == 404)
            {
                return null;
            }
            if (handle == null) return null;
            await using (handle)
            using (MemoryStream ms = new MemoryStream())
            {
                await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                return ms.ToArray();
            }
        }

        private static async Task<Container?> ReadContainerAsync(string dbName, string containerId, CancellationToken ct)
        {
            await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct).ConfigureAwait(false))
            {
                return await driver.Containers.ReadByIdAsync(containerId, ct).ConfigureAwait(false);
            }
        }

        private static async Task DeleteAsync(string endpoint, IEnumerable<string> latin1Keys)
        {
            try
            {
                List<byte[]> args = new List<byte[]> { B("DEL") };
                foreach (string k in latin1Keys) args.Add(Encoding.Latin1.GetBytes(k));
                if (args.Count == 1) return;
                using (RawResp client = await RawResp.ConnectAsync(endpoint, CancellationToken.None).ConfigureAwait(false))
                {
                    await client.CommandAsync(args.ToArray()).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Best-effort cleanup.
            }
        }

        private static string Endpoint(int port)
        {
            return "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
        }

        private static string Prefix()
        {
            return "bks" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
        }

        private static string Show(List<string> events)
        {
            return RedisParityRunner.Escape(String.Join(" | ", events));
        }

        private static byte[] B(string ascii)
        {
            return Encoding.ASCII.GetBytes(ascii);
        }

        private static byte[] Fill(byte value, int count)
        {
            byte[] bytes = new byte[count];
            Array.Fill(bytes, value);
            return bytes;
        }

        private static byte[] FillParts(byte value, int count)
        {
            byte[] bytes = Fill(value, count);
            for (int i = _PartBytes - 1; i < count - 1; i += _PartBytes) bytes[i] = 0x2F;
            return bytes;
        }

        private static byte[] Cat(byte[] a, byte[] b)
        {
            byte[] all = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, all, 0, a.Length);
            Buffer.BlockCopy(b, 0, all, a.Length, b.Length);
            return all;
        }

        #endregion

        #endregion
    }
}
