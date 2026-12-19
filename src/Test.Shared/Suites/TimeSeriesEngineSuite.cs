namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-TSR-40 onward: time series in the engines (M11C-02, D30). The Redis 8.12.1 vectors replayed through
    /// <see cref="PepperX.Core.DataTypes.Parsing.DataTypeCommandParser"/> and each engine; the label index and rule
    /// references across DEL, UNLINK, RENAME, COPY, FLUSHDB, and expiry; accounting and eviction; envelopes,
    /// snapshots, and rehydration; TYPE, OBJECT ENCODING, MEMORY USAGE, and SCAN TYPE; multi-series commands under
    /// concurrent writes; label queries and compaction across two Durable nodes; and the Durable retention sweeper.
    /// Every behavior runs on Memory and Durable (D26). Blocking <c>TS.READ</c> and keyspace
    /// notifications run over RESP against Memory and Durable servers.
    /// </summary>
    public static class TimeSeriesEngineSuite
    {
        #region Private-Members

        private const string Suite = "TimeSeriesEngine";
        private const string NoDurable = "PostgreSQL test database unavailable";
        private static readonly System.Text.RegularExpressions.Regex _ChunkCount = new System.Text.RegularExpressions.Regex("(chunkCount\r\n:)[0-9]+", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            bool durable = DurableContractTarget.IsAvailable;

            cases.Add(Case("T-TSR-40", "Memory engine: every vector group through the parser and engine matches Redis (RESP2 and RESP3)", async ct =>
            {
                await ReplayAsync(async (group, protocol) =>
                {
                    IDataTypeEngine engine = MemoryTestHelper.NewEngine();
                    return new ReplayTarget(engine, TimeSeriesEngineHarness.Context("tse", protocol, true), () => { (engine as IDisposable)?.Dispose(); return Task.CompletedTask; });
                }, false, ct).ConfigureAwait(false);
            }));

            cases.Add(DurableCase("T-TSR-41", "Durable engine: every vector group through the parser and engine matches Redis (RESP2 and RESP3)", durable, async (n1, n2, cid, ct) =>
            {
                PostgresqlDataTypeEngine engine = n1.CreateEngine();
                await ReplayAsync(async (group, protocol) =>
                {
                    string id = await TimeSeriesEngineHarness.NewContainerAsync(n1.Db, ct).ConfigureAwait(false);
                    return new ReplayTarget(engine, TimeSeriesEngineHarness.Context(id, protocol, true), () => Task.CompletedTask);
                }, true, ct).ConfigureAwait(false);
            }));

            cases.Add(RespCase("T-TSR-42", "TS.READ BLOCK wakes on TS.ADD, TS.MADD, TS.INCRBY, and compaction writes", durable, async (port, ct) =>
            {
                using (RespPushClient waiter = await RespPushClient.ConnectAsync(port, ct).ConfigureAwait(false))
                using (RespPushClient writer = await RespPushClient.ConnectAsync(port, ct).ConfigureAwait(false))
                {
                    await writer.CommandAsync("TS.CREATE", "r").ConfigureAwait(false);
                    await writer.CommandAsync("TS.CREATE", "agg").ConfigureAwait(false);
                    await writer.CommandAsync("TS.CREATERULE", "r", "agg", "AGGREGATION", "sum", "10").ConfigureAwait(false);
                    string[][] writes = new string[][]
                    {
                        new[] { "TS.ADD", "r", "1", "1" },
                        new[] { "TS.MADD", "r", "2", "2" },
                        new[] { "TS.INCRBY", "r", "1", "TIMESTAMP", "3" }
                    };
                    long cursor = 1;
                    foreach (string[] write in writes)
                    {
                        await waiter.SendAsync("TS.READ", "r", cursor.ToString(CultureInfo.InvariantCulture), "BLOCK", "0", "1").ConfigureAwait(false);
                        Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), write[0] + ": blocked");
                        await writer.CommandAsync(write).ConfigureAwait(false);
                        string reply = await waiter.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                        Check.True(reply.StartsWith("*1\r\n*2\r\n:" + cursor + "\r\n", StringComparison.Ordinal), write[0] + " wakes the reader: " + reply);
                        cursor++;
                    }
                    await waiter.SendAsync("TS.READ", "agg", "0", "BLOCK", "0", "1").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "compaction: blocked");
                    await writer.CommandAsync("TS.ADD", "r", "15", "1").ConfigureAwait(false);
                    Check.Equal("*1\r\n*2\r\n:0\r\n+6\r\n", await waiter.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "the closed bucket wakes the destination reader");
                }
            }));
            cases.Add(RespCase("T-TSR-43", "TS.READ BLOCK times out with the available samples; DEL of the key flushes the waiter", durable, async (port, ct) =>
            {
                using (RespPushClient waiter = await RespPushClient.ConnectAsync(port, ct).ConfigureAwait(false))
                using (RespPushClient writer = await RespPushClient.ConnectAsync(port, ct).ConfigureAwait(false))
                {
                    await writer.CommandAsync("TS.ADD", "t", "1", "1").ConfigureAwait(false);
                    await waiter.SendAsync("TS.READ", "t", "-", "BLOCK", "150", "3").ConfigureAwait(false);
                    Check.Equal("*1\r\n*2\r\n:1\r\n+1\r\n", await waiter.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "timeout replies what is there");
                    await waiter.SendAsync("TS.READ", "t", "9", "BLOCK", "0", "1").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "blocked");
                    await writer.CommandAsync("DEL", "t").ConfigureAwait(false);
                    Check.Equal("*0\r\n", await waiter.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "DEL flushes with an empty reply");
                    Check.Equal("*0\r\n", await waiter.CommandAsync("TS.READ", "missing", "-", "BLOCK", "50", "1").ConfigureAwait(false), "a missing key replies empty at once");
                }
            }));
            cases.Add(RespCase("T-TSR-44", "TS.READ BLOCK inside MULTI replies the deny-blocking error (PepperX has no EVAL)", durable, async (port, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(port, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("TS.ADD", "m", "1", "1").ConfigureAwait(false);
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync("TS.READ", "m", "-", "BLOCK", "100", "1").ConfigureAwait(false);
                    await a.CommandAsync("TS.READ", "m", "-").ConfigureAwait(false);
                    Check.Equal("*2\r\n-TSDB: blocking TS.READ (with BLOCK) is not allowed inside MULTI, EVAL, or a deny-blocking context\r\n*1\r\n*2\r\n:1\r\n+1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "deny-blocking error in place");
                }
            }));

            cases.Add(BothCase("T-TSR-45", "DEL, UNLINK, RENAME, COPY, FLUSHDB, and expiry keep the label index and rule references", durable, async (engine, cid, ct) =>
            {
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                foreach (string line in new string[]
                {
                    "TS.CREATE a LABELS t x", "TS.CREATE b LABELS t x", "TS.CREATE u LABELS t x", "TS.CREATE d LABELS t y",
                    "TS.CREATERULE a d AGGREGATION sum 10"
                })
                {
                    Check.Equal("+OK\r\n", await Run(engine, c, line, ct), line);
                }
                await ExpectKeysAsync(engine, c, "t=x", ct, "a", "b", "u");
                Check.Equal(":1\r\n", await Run(engine, c, "DEL b", ct), "DEL");
                Check.Equal(":1\r\n", await Run(engine, c, "UNLINK u", ct), "UNLINK");
                await ExpectKeysAsync(engine, c, "t=x", ct, "a");

                Check.Equal("+OK\r\n", await Run(engine, c, "RENAME a a2", ct), "rename the source");
                await ExpectKeysAsync(engine, c, "t=x", ct, "a2");
                Check.True((await Run(engine, c, "TS.INFO d", ct)).Contains("sourceKey\r\n$2\r\na2\r\n", StringComparison.Ordinal), "destination follows the renamed source");
                await Run(engine, c, "TS.ADD a2 1 1", ct);
                await Run(engine, c, "TS.ADD a2 11 2", ct);
                Check.Equal("*1\r\n*2\r\n:0\r\n+1\r\n", await Run(engine, c, "TS.RANGE d - +", ct), "the renamed source still compacts");

                Check.Equal("+OK\r\n", await Run(engine, c, "RENAME d d2", ct), "rename the destination");
                Check.True((await Run(engine, c, "TS.INFO a2", ct)).Contains("$2\r\nd2\r\n", StringComparison.Ordinal), "the source's rule follows the renamed destination");
                await Run(engine, c, "TS.ADD a2 21 3", ct);
                Check.Equal("*2\r\n*2\r\n:0\r\n+1\r\n*2\r\n:10\r\n+2\r\n", await Run(engine, c, "TS.RANGE d2 - +", ct), "compaction into the renamed destination");
                await ExpectKeysAsync(engine, c, "t=y", ct, "d2");

                Check.Equal(":1\r\n", await Run(engine, c, "COPY a2 cp", ct), "COPY");
                await ExpectKeysAsync(engine, c, "t=x", ct, "a2", "cp");
                string copied = await Run(engine, c, "TS.INFO cp", ct);
                Check.True(copied.Contains("rules\r\n*0\r\n", StringComparison.Ordinal) && copied.Contains("sourceKey\r\n$-1\r\n", StringComparison.Ordinal), "a copy has no rules (as Redis)");
                Check.Equal(await Run(engine, c, "TS.RANGE a2 - +", ct), await Run(engine, c, "TS.RANGE cp - +", ct), "a copy has the samples");

                Check.Equal(":1\r\n", await Run(engine, c, "DEL d2", ct), "DEL the destination");
                Check.True((await Run(engine, c, "TS.INFO a2", ct)).Contains("rules\r\n*0\r\n", StringComparison.Ordinal), "the source no longer lists the deleted destination");
                Check.Equal("+OK\r\n", await Run(engine, c, "TS.CREATE d2", ct), "a new series at the old destination key");
                Check.True((await Run(engine, c, "TS.INFO d2", ct)).Contains("sourceKey\r\n$-1\r\n", StringComparison.Ordinal), "it is not fed by the old source");

                Check.Equal(":1\r\n", await Run(engine, c, "PEXPIRE cp 30", ct), "PEXPIRE");
                // Durable judges expiry on the PostgreSQL clock: wait until the key has expired.
                Check.True(await TestWait.UntilAsync(async () => await Run(engine, c, "EXISTS cp", ct).ConfigureAwait(false) == ":0\r\n", ct).ConfigureAwait(false), "cp expired");
                await ExpectKeysAsync(engine, c, "t=x", ct, "a2");
                Check.Equal("+OK\r\n", await Run(engine, c, "FLUSHDB", ct), "FLUSHDB");
                await ExpectKeysAsync(engine, c, "t=x", ct);
                await ExpectKeysAsync(engine, c, "t=y", ct);
            }));

            cases.Add(BothCase("T-TSR-45b", "Every replace of a rule-linked series unlinks its rules as a delete would: RESTORE REPLACE, SET, DEL, RENAME, COPY REPLACE, and the envelope replace, of a source or a destination (as Redis 8.12.1)", durable, async (engine, cid, ct) =>
            {
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                const string NoRules = "rules\r\n*0\r\n";
                const string NoSource = "sourceKey\r\n$-1\r\n";
                const string Plain = "*1\r\n*2\r\n:1\r\n+100\r\n";
                const string Empty = "*0\r\n";

                // Expected outcomes captured from Redis 8.12.1 (database 0): the replaced series' rules, both the ones it
                // owns and the ones feeding it, are gone; a later TS.ADD to the source writes nowhere.
                List<KeyValuePair<string, Func<Task>>> ops = new List<KeyValuePair<string, Func<Task>>>
                {
                    Op("RESTORE dst REPLACE", async () => Check.Equal("+OK\r\n", await RestoreAsync(engine, c, "dst", await DumpAsync(engine, c, "plain", ct), ct), "RESTORE dst REPLACE")),
                    Op("RESTORE src REPLACE", async () => Check.Equal("+OK\r\n", await RestoreAsync(engine, c, "src", await DumpAsync(engine, c, "plain", ct), ct), "RESTORE src REPLACE")),
                    Op("SET dst", async () => Check.Equal("+OK\r\n", await Run(engine, c, "SET dst v", ct), "SET dst")),
                    Op("SET src", async () => Check.Equal("+OK\r\n", await Run(engine, c, "SET src v", ct), "SET src")),
                    Op("DEL dst", async () => Check.Equal(":1\r\n", await Run(engine, c, "DEL dst", ct), "DEL dst")),
                    Op("DEL src", async () => Check.Equal(":1\r\n", await Run(engine, c, "DEL src", ct), "DEL src")),
                    Op("RENAME x dst", async () => { await Run(engine, c, "TS.CREATE x", ct); Check.Equal("+OK\r\n", await Run(engine, c, "RENAME x dst", ct), "RENAME x dst"); }),
                    Op("RENAME x src", async () => { await Run(engine, c, "TS.CREATE x", ct); Check.Equal("+OK\r\n", await Run(engine, c, "RENAME x src", ct), "RENAME x src"); }),
                    Op("COPY plain dst REPLACE", async () => Check.Equal(":1\r\n", await Run(engine, c, "COPY plain dst REPLACE", ct), "COPY onto dst")),
                    Op("COPY plain src REPLACE", async () => Check.Equal(":1\r\n", await Run(engine, c, "COPY plain src REPLACE", ct), "COPY onto src")),
                    Op("envelope dst", async () => await engine.ValueReplaceAsync(c, new ValueReplaceRequest { Key = "dst", Envelope = await EnvelopeAsync(engine, c, "plain", ct) }, ct)),
                    Op("envelope src", async () => await engine.ValueReplaceAsync(c, new ValueReplaceRequest { Key = "src", Envelope = await EnvelopeAsync(engine, c, "plain", ct) }, ct)),
                    // No Redis counterpart: an envelope replace deletes then creates, so the destination's own envelope
                    // written back (it names its source) is no longer fed, as after DEL and TS.CREATE.
                    Op("envelope dst own", async () => await engine.ValueReplaceAsync(c, new ValueReplaceRequest { Key = "dst", Envelope = await EnvelopeAsync(engine, c, "dst", ct) }, ct))
                };

                foreach (KeyValuePair<string, Func<Task>> op in ops)
                {
                    await Run(engine, c, "DEL src dst x plain", ct);
                    foreach (string line in new string[] { "TS.CREATE src", "TS.CREATE dst", "TS.CREATERULE src dst AGGREGATION sum 10", "TS.CREATE plain LABELS k v" })
                    {
                        Check.Equal("+OK\r\n", await Run(engine, c, line, ct), op.Key + ": " + line);
                    }
                    await Run(engine, c, "TS.ADD plain 1 100", ct);
                    await op.Value();

                    bool srcIsSeries = await Run(engine, c, "TYPE src", ct) == "+TSDB-TYPE\r\n";
                    bool dstIsSeries = await Run(engine, c, "TYPE dst", ct) == "+TSDB-TYPE\r\n";
                    if (srcIsSeries && dstIsSeries)
                    {
                        // First thing after the replace: the old link must not block a new rule.
                        Check.Equal("+OK\r\n", await Run(engine, c, "TS.CREATERULE src dst AGGREGATION sum 10", ct), op.Key + ": a new rule from the source to the destination");
                        Check.Equal("+OK\r\n", await Run(engine, c, "TS.DELETERULE src dst", ct), op.Key + ": and it deletes");
                    }
                    if (srcIsSeries) Check.True((await Run(engine, c, "TS.INFO src", ct)).Contains(NoRules, StringComparison.Ordinal), op.Key + ": the source lists no rule");
                    if (dstIsSeries) Check.True((await Run(engine, c, "TS.INFO dst", ct)).Contains(NoSource, StringComparison.Ordinal), op.Key + ": the destination has no source");
                    if (!srcIsSeries || !dstIsSeries) continue;

                    await Run(engine, c, "TS.ADD src 2 5", ct);
                    await Run(engine, c, "TS.ADD src 25 5", ct);
                    bool plainAtDst = op.Key.EndsWith("dst REPLACE", StringComparison.Ordinal) || op.Key == "envelope dst";
                    Check.Equal(plainAtDst ? Plain : Empty, await Run(engine, c, "TS.RANGE dst - +", ct), op.Key + ": nothing compacts into the destination");
                }
                await Run(engine, c, "DEL src dst x plain", ct);
            }));

            cases.Add(RespCase("T-TSR-46", "Keyspace notifications (ts.add, ts.add:dest, ts.create, ts.alter, ts.del, ts.createrule, ts.deleterule) reach subscribers", durable, async (port, ct) =>
            {
                await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(port, 0, "KEA", ct).ConfigureAwait(false))
                {
                    // Expected names captured from Redis 8.12.1.
                    Expect(await p.RunAsync("TS.CREATE", "src", "LABELS", "a", "1").ConfigureAwait(false), "create", "KS src ts.create", "KE ts.create src");
                    Expect(await p.RunAsync("TS.CREATE", "dst").ConfigureAwait(false), "create dst", "KS dst ts.create", "KE ts.create dst");
                    Expect(await p.RunAsync("TS.CREATERULE", "src", "dst", "AGGREGATION", "sum", "10").ConfigureAwait(false), "createrule", "KS src ts.createrule:src", "KE ts.createrule:src src", "KS dst ts.createrule:dest", "KE ts.createrule:dest dst");
                    Expect(await p.RunAsync("TS.ADD", "src", "1", "1").ConfigureAwait(false), "add", "KS src ts.add", "KE ts.add src");
                    Expect(await p.RunAsync("TS.ADD", "src", "11", "2").ConfigureAwait(false), "add closing a bucket", "KS dst ts.add:dest", "KE ts.add:dest dst", "KS src ts.add", "KE ts.add src");
                    Expect(await p.RunAsync("TS.ALTER", "src", "LABELS", "a", "2").ConfigureAwait(false), "alter", "KS src ts.alter", "KE ts.alter src");
                    Expect(await p.RunAsync("TS.DEL", "src", "0", "5").ConfigureAwait(false), "del", "KS src ts.del", "KE ts.del src");
                    Expect(await p.RunAsync("TS.DELETERULE", "src", "dst").ConfigureAwait(false), "deleterule", "KS src ts.deleterule:src", "KE ts.deleterule:src src", "KS dst ts.deleterule:dest", "KE ts.deleterule:dest dst");
                }
            }));

            cases.Add(Case("T-TSR-47", "Memory accounting and eviction of series (chunk growth, rules, label index)", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru", 64, clock))
                using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store))
                {
                    MemoryContainer mc = MemoryTestHelper.NewContainer(store);
                    DataTypeContext c = TimeSeriesEngineHarness.Context(mc.Id, ReplyProtocolEnum.Resp2, false);
                    await Run(engine, c, "TS.CREATE s CHUNK_SIZE 128 ENCODING UNCOMPRESSED LABELS t x", ct);
                    await Run(engine, c, "TS.CREATE d LABELS t y", ct);
                    await Run(engine, c, "TS.CREATERULE s d AGGREGATION avg 100", ct);
                    for (int i = 0; i < 200; i++) await Run(engine, c, "TS.ADD s " + (i * 10) + " " + i, ct);
                    Check.Equal(store.Accountant.EntryBytes, MemoryTestHelper.RecountEntryBytes(store), "entry bytes agree with the entries");
                    long usage = TimeSeriesEngineHarness.Integer(await Run(engine, c, "MEMORY USAGE s", ct));
                    TimeSeriesMeta meta = new TimeSeriesMeta();
                    meta.Labels.Add(new TimeSeriesLabel("t", "x"));
                    meta.Rules.Add(new CompactionRule("d", TimeSeriesAggregationEnum.Avg, 100, 0));
                    long series = TimeSeriesAccounting.Bytes(meta, 200, 25);
                    Check.True(usage >= series && usage < series + 512, "MEMORY USAGE covers 200 samples in 25 chunks and the rule (" + usage + " vs " + series + ")");
                    Check.True((await Run(engine, c, "TS.INFO s", ct)).Contains("chunkCount\r\n:25\r\n", StringComparison.Ordinal), "25 chunks of 8 samples");

                    for (int i = 0; i < 40; i++) await Run(engine, c, "TS.CREATE e" + i + " LABELS t x", ct);
                    clock.Advance(TimeSpan.FromSeconds(10));
                    await Run(engine, c, "TS.GET s", ct);
                    await Run(engine, c, "TS.GET d", ct);
                    string big = new string('v', (int)(MemoryTestHelper.SixteenMiB - store.Accountant.UsedBytes - 4096));
                    Check.Equal("+OK\r\n", await TimeSeriesEngineHarness.RunAsync(engine, c, new string[] { "SET", "big", big }, ct), "a large write");
                    big = new string('w', 8192);
                    for (int i = 0; i < 8; i++) await TimeSeriesEngineHarness.RunAsync(engine, c, new string[] { "SET", "more" + i, big }, ct);
                    Check.True(store.Statistics.EvictedKeys > 0, "series were evicted (" + store.Statistics.EvictedKeys + ")");
                    List<string> indexed = TimeSeriesEngineHarness.Bulks(await Run(engine, c, "TS.QUERYINDEX t=x", ct));
                    for (int i = 0; i < 40; i++)
                    {
                        bool exists = await Run(engine, c, "EXISTS e" + i, ct) == ":1\r\n";
                        Check.Equal(exists, indexed.Contains("e" + i), "e" + i + " is indexed exactly when it exists");
                    }
                    Check.Equal(store.Accountant.EntryBytes, MemoryTestHelper.RecountEntryBytes(store), "entry bytes agree after eviction");
                }
            }));

            cases.Add(DurableCase("T-TSR-47b", "Durable accounting: member bytes follow samples, chunks, labels, and rules; container totals agree", durable, async (n1, n2, cid, ct) =>
            {
                PostgresqlDataTypeEngine engine = n1.CreateEngine();
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                await Run(engine, c, "TS.CREATE s CHUNK_SIZE 128 LABELS t x", ct);
                await Run(engine, c, "TS.CREATE d", ct);
                await Run(engine, c, "TS.CREATERULE s d AGGREGATION avg 100", ct);
                for (int i = 0; i < 50; i++) await Run(engine, c, "TS.ADD s " + (i * 10) + " " + i, ct);
                object? count = await DurableTestHelper.ScalarAsync(n1.Db, "SELECT member_count FROM extents WHERE container_id = @p0 AND object_key = 's' AND state = 'Active'", ct, cid);
                object? bytes = await DurableTestHelper.ScalarAsync(n1.Db, "SELECT member_bytes FROM extents WHERE container_id = @p0 AND object_key = 's' AND state = 'Active'", ct, cid);
                TimeSeriesMeta meta = new TimeSeriesMeta { ChunkSizeBytes = 128, TotalSamples = 50 };
                meta.Labels.Add(new TimeSeriesLabel("t", "x"));
                meta.Rules.Add(new CompactionRule("d", TimeSeriesAggregationEnum.Avg, 100, 0));
                Check.Equal(50L, Convert.ToInt64(count), "member count is the sample count");
                Check.Equal(PepperX.Core.Database.Postgresql.Implementations.PostgresqlTimeSeriesMethods.AccountedBytes(meta), Convert.ToInt64(bytes), "member bytes");
                object? total = await DurableTestHelper.ScalarAsync(n1.Db, "SELECT sum(total_bytes) FROM container_counters WHERE container_id = @p0", ct, cid);
                object? sum = await DurableTestHelper.ScalarAsync(n1.Db, "SELECT COALESCE(SUM(size_bytes), 0) FROM extents WHERE container_id = @p0 AND state = 'Active'", ct, cid);
                Check.Equal(Convert.ToInt64(sum), Convert.ToInt64(total), "container total bytes");
                await Run(engine, c, "TS.DEL s 0 99", ct);
                count = await DurableTestHelper.ScalarAsync(n1.Db, "SELECT member_count FROM extents WHERE container_id = @p0 AND object_key = 's' AND state = 'Active'", ct, cid);
                Check.Equal(40L, Convert.ToInt64(count), "TS.DEL lowers the count");
                await Run(engine, c, "TS.DEL s 0 1000", ct);
                Check.Equal(":1\r\n", await Run(engine, c, "EXISTS s", ct), "an emptied series remains (as Redis)");
            }));

            cases.Add(BothCase("T-TSR-48", "Envelope read and replace of a series with labels, options, and rules", durable, async (engine, cid, ct) =>
            {
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                await Run(engine, c, "TS.CREATE s RETENTION 100000 DUPLICATE_POLICY MAX IGNORE 3 0.5 LABELS a b c d", ct);
                await Run(engine, c, "TS.CREATE d", ct);
                await Run(engine, c, "TS.CREATERULE s d AGGREGATION twa 10 3", ct);
                foreach (string t in new string[] { "1 1", "5 2", "14 2.5", "21 -7" }) await Run(engine, c, "TS.ADD s " + t, ct);
                ValueReadResult read = await engine.ValueReadAsync(c, new ValueReadRequest { Key = "s" }, ct);
                TimeSeriesEnvelope? env = read.Envelope as TimeSeriesEnvelope;
                Check.NotNull(env, "a time series envelope");
                Check.Equal(4, env!.Samples.Count, "samples");
                byte[] json = ValueEnvelopeWriter.Write(env);
                TimeSeriesEnvelope back = (TimeSeriesEnvelope)ValueEnvelopeReader.Read(json, 1 << 20);

                await Run(engine, c, "DEL d s", ct);
                await Check.ThrowsAsync<InvalidValueEnvelopeException>(() => engine.ValueReplaceAsync(c, new ValueReplaceRequest { Key = "s", Envelope = back }, ct), "a rule to a missing destination is refused");
                await Run(engine, c, "TS.CREATE d", ct);
                ValueReplaceResult put = await engine.ValueReplaceAsync(c, new ValueReplaceRequest { Key = "s", Envelope = back }, ct);
                Check.False(put.Deleted, "written");
                Check.Equal("*4\r\n*2\r\n:1\r\n+1\r\n*2\r\n:5\r\n+2\r\n*2\r\n:14\r\n+2.5\r\n*2\r\n:21\r\n+-7\r\n", await Run(engine, c, "TS.RANGE s - +", ct), "samples restored");
                string info = await Run(engine, c, "TS.INFO s", ct);
                Check.True(info.Contains("duplicatePolicy\r\n+max\r\n", StringComparison.Ordinal) && info.Contains("$1\r\nd\r\n:10\r\n+TWA\r\n:3\r\n", StringComparison.Ordinal), "options and rule restored: " + CommandReplyWire.Escape(info));
                Check.True((await Run(engine, c, "TS.INFO d", ct)).Contains("sourceKey\r\n$1\r\ns\r\n", StringComparison.Ordinal), "the destination is fed by the restored series");
                await Run(engine, c, "TS.ADD s 40 1", ct);
                string closed = await Run(engine, c, "TS.RANGE d - +", ct);
                Check.True(closed.StartsWith("*1\r\n*2\r\n:13\r\n", StringComparison.Ordinal), "the restored rule state closes the open bucket at 13: " + CommandReplyWire.Escape(closed));
                await ExpectKeysAsync(engine, c, "a=b", ct, "s");

                ValueReplaceResult e = await engine.ValueReplaceAsync(c, new ValueReplaceRequest { Key = "empty", Envelope = TimeSeriesEnvelopeCodec.FromSeries(new TimeSeriesMeta(), new List<TimeSeriesSample>()) }, ct);
                Check.False(e.Deleted, "an empty series is kept");
                Check.Equal("+TSDB-TYPE\r\n", await Run(engine, c, "TYPE empty", ct), "empty series exists");
            }));

            cases.Add(DurableCase("T-TSR-48b", "Durable snapshot of a series rebuilds into a fresh database (rehydration)", durable, async (n1, n2, cid, ct) =>
            {
                PostgresqlDataTypeEngine engine = n1.CreateEngine();
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                await Run(engine, c, "TS.CREATE s LABELS a b", ct);
                await Run(engine, c, "TS.CREATE d", ct);
                await Run(engine, c, "TS.CREATERULE s d AGGREGATION sum 10", ct);
                foreach (string t in new string[] { "1 1", "5 nan", "14 2.5" }) await Run(engine, c, "TS.ADD s " + t, ct);
                Extent s = (await n1.Db.Extents.ReadActiveAsync(cid, "s", ct))!;
                Extent d = (await n1.Db.Extents.ReadActiveAsync(cid, "d", ct))!;
                byte[]? before = await DurableTestHelper.EncodedAsync(n1.Db, s.Id, ct);
                Check.NotNull(before, "a series has a snapshot value");
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(n1, 0))
                {
                    await writer.WriteSnapshotAsync(s.Id, ct);
                    await writer.WriteSnapshotAsync(d.Id, ct);
                }
                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    RehydrationReport report = await new RehydrationService(fresh, n1.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                    Check.Equal(2L, report.StructuredRestored, "two series restored");
                    byte[]? after = await DurableTestHelper.EncodedAsync(fresh, s.Id, ct);
                    Check.True(after != null && DurableTestHelper.Same(before!, after), "the rebuilt series encodes the same: " + Convert.ToBase64String(before!) + " vs " + (after == null ? "null" : Convert.ToBase64String(after)));
                    RehydrationReport again = await new RehydrationService(fresh, n1.Storage).RehydrateAsync(RehydrationModeEnum.Verify, ct);
                    Check.Equal(0, again.Drift.Count, "no drift: " + String.Join(" | ", again.Drift));
                }, ct);
            }));

            cases.Add(BothCase("T-TSR-49", "TYPE, OBJECT ENCODING, MEMORY USAGE, and SCAN TYPE of a series", durable, async (engine, cid, ct) =>
            {
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                await Run(engine, c, "TS.CREATE s LABELS a b", ct);
                await Run(engine, c, "TS.ADD s 1 1", ct);
                await Run(engine, c, "SET str v", ct);
                Check.Equal("+TSDB-TYPE\r\n", await Run(engine, c, "TYPE s", ct), "TYPE");
                Check.Equal("$3\r\nraw\r\n", await Run(engine, c, "OBJECT ENCODING s", ct), "OBJECT ENCODING (as Redis)");
                Check.True(TimeSeriesEngineHarness.Integer(await Run(engine, c, "MEMORY USAGE s", ct)) > 16, "MEMORY USAGE");
                Check.Equal("*2\r\n$1\r\n0\r\n*1\r\n$1\r\ns\r\n", await Run(engine, c, "SCAN 0 TYPE TSDB-TYPE", ct), "SCAN TYPE");
                Check.Equal("-ERR TSDB: the key is not a TSDB key\r\n", await Run(engine, c, "TS.ADD str 1 1", ct), "TS.ADD on a string (as Redis)");
                Check.True((await Run(engine, c, "GET s", ct)).StartsWith("-WRONGTYPE", StringComparison.Ordinal), "GET on a series");
            }));

            cases.Add(BothCase("T-TSR-50", "TS.MRANGE, TS.MGET, TS.QUERYINDEX, TS.QUERYLABELS run container-wide under concurrent writes", durable, async (engine, cid, ct) =>
            {
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                const int series = 6;
                const int samples = 40;
                for (int i = 0; i < series; i++) await Run(engine, c, "TS.CREATE w" + i + " LABELS grp g n " + i, ct);
                await Run(engine, c, "TS.CREATE agg LABELS grp h", ct);
                await Run(engine, c, "TS.CREATERULE w0 agg AGGREGATION count 1000", ct);
                List<Task> writers = new List<Task>();
                for (int i = 0; i < series; i++)
                {
                    int n = i;
                    writers.Add(Task.Run(async () =>
                    {
                        for (int t = 1; t <= samples; t++)
                        {
                            string r = await Run(engine, c, "TS.ADD w" + n + " " + t + " " + t, ct);
                            if (!r.StartsWith(":", StringComparison.Ordinal)) throw new InvalidOperationException("TS.ADD failed: " + r);
                        }
                    }, ct));
                }
                List<string> errors = new List<string>();
                Task reader = Task.Run(async () =>
                {
                    while (!Task.WhenAll(writers).IsCompleted)
                    {
                        string mget = await Run(engine, c, "TS.MGET FILTER grp=g", ct);
                        string mrange = await Run(engine, c, "TS.MRANGE - + FILTER grp=g", ct);
                        string qi = await Run(engine, c, "TS.QUERYINDEX grp=(g,h)", ct);
                        if (mget.StartsWith("-", StringComparison.Ordinal) || mrange.StartsWith("-", StringComparison.Ordinal)) errors.Add(mget + mrange);
                        if (TimeSeriesEngineHarness.Bulks(qi).Count != series + 1) errors.Add("QUERYINDEX " + qi);
                    }
                }, ct);
                await Task.WhenAll(writers).ConfigureAwait(false);
                await reader.ConfigureAwait(false);
                Check.Equal(0, errors.Count, "readers saw only whole results: " + (errors.Count > 0 ? CommandReplyWire.Escape(errors[0]) : ""));
                string all = await Run(engine, c, "TS.MRANGE - + AGGREGATION count 1000 FILTER grp=g", ct);
                Check.Equal(series, CountOccurrences(all, ":0\r\n+" + samples + "\r\n"), "every series holds every sample: " + CommandReplyWire.Escape(all));
                string labels = await Run(engine, c, "TS.QUERYLABELS LABELS FILTER grp=g", ct);
                Check.True(labels.Contains("$3\r\ngrp\r\n", StringComparison.Ordinal) && labels.Contains("$1\r\nn\r\n", StringComparison.Ordinal), "QUERYLABELS lists the label names: " + CommandReplyWire.Escape(labels));
                await Run(engine, c, "TS.ADD w0 5000 1", ct);
                Check.Equal("*1\r\n*2\r\n:0\r\n+" + samples + "\r\n", await Run(engine, c, "TS.RANGE agg - +", ct), "compaction kept up with the concurrent writes");
            }));

            cases.Add(DurableCase("T-TSR-51", "Two Durable nodes: label queries, compaction state, and rule links agree across nodes", durable, async (n1, n2, cid, ct) =>
            {
                PostgresqlDataTypeEngine e1 = n1.CreateEngine();
                PostgresqlDataTypeEngine e2 = n2.CreateEngine();
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                await Run(e1, c, "TS.CREATE a LABELS t x", ct);
                await Run(e1, c, "TS.CREATE b LABELS t x", ct);
                await Run(e2, c, "TS.CREATE d LABELS t y", ct);
                await ExpectKeysAsync(e2, c, "t=x", ct, "a", "b");
                Check.Equal("+OK\r\n", await Run(e2, c, "TS.ALTER b LABELS t z", ct), "node 2 relabels b");
                await ExpectKeysAsync(e1, c, "t=x", ct, "a");
                await ExpectKeysAsync(e1, c, "t=z", ct, "b");
                Check.Equal("+OK\r\n", await Run(e1, c, "TS.CREATERULE a d AGGREGATION sum 10", ct), "node 1 creates a rule");
                await Run(e1, c, "TS.ADD a 1 1", ct);
                await Run(e2, c, "TS.ADD a 2 2", ct);
                await Run(e1, c, "TS.ADD a 3 3", ct);
                await Run(e2, c, "TS.ADD a 11 1", ct);
                Check.Equal("*1\r\n*2\r\n:0\r\n+6\r\n", await Run(e1, c, "TS.RANGE d - +", ct), "the open bucket carried across nodes");
                Check.True((await Run(e2, c, "TS.INFO d", ct)).Contains("sourceKey\r\n$1\r\na\r\n", StringComparison.Ordinal), "node 2 sees the source");
                Check.Equal("*1\r\n$1\r\nd\r\n", await Run(e2, c, "TS.QUERYINDEX t=y", ct), "node 2 index");
                Check.Equal(":1\r\n", await Run(e2, c, "DEL a", ct), "node 2 deletes the source");
                Check.True((await Run(e1, c, "TS.INFO d", ct)).Contains("sourceKey\r\n$-1\r\n", StringComparison.Ordinal), "node 1 sees no source");
                await ExpectKeysAsync(e1, c, "t=x", ct);
            }));

            cases.Add(DurableCase("T-TSR-52", "Durable retention: writes trim old rows; the sweeper trims series no longer written", durable, async (n1, n2, cid, ct) =>
            {
                PostgresqlDataTypeEngine engine = n1.CreateEngine();
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                await Run(engine, c, "TS.CREATE r RETENTION 100 CHUNK_SIZE 48 ENCODING UNCOMPRESSED", ct);
                for (int i = 0; i < 30; i++) await Run(engine, c, "TS.ADD r " + (i * 10) + " 1", ct);
                Extent r = (await n1.Db.Extents.ReadActiveAsync(cid, "r", ct))!;
                long rows = Convert.ToInt64(await DurableTestHelper.ScalarAsync(n1.Db, "SELECT count(*) FROM ts_samples WHERE extent_id = @p0", ct, r.Id));
                Check.True(rows >= 11 && rows <= 14, "rows outside the retention are trimmed on write, a chunk's worth at a time (" + rows + ")");
                Check.True((await Run(engine, c, "TS.INFO r", ct)).Contains("totalSamples\r\n:11\r\n", StringComparison.Ordinal), "TS.INFO total");

                await Run(engine, c, "TS.CREATE s", ct);
                for (int i = 0; i < 100; i++) await Run(engine, c, "TS.ADD s " + i + " 1", ct);
                await Run(engine, c, "TS.ALTER s RETENTION 10", ct);
                Extent s = (await n1.Db.Extents.ReadActiveAsync(cid, "s", ct))!;
                Check.True((await Run(engine, c, "TS.INFO s", ct)).Contains("totalSamples\r\n:11\r\n", StringComparison.Ordinal), "TS.INFO counts only samples inside the retention");
                long removed = await n1.Sweeper.SweepTimeSeriesRetentionAsync(ct);
                Check.True(removed >= 89, "the sweeper trimmed the old samples (" + removed + ")");
                rows = Convert.ToInt64(await DurableTestHelper.ScalarAsync(n1.Db, "SELECT count(*) FROM ts_samples WHERE extent_id = @p0", ct, s.Id));
                Check.Equal(11L, rows, "11 rows left");
                long count = Convert.ToInt64(await DurableTestHelper.ScalarAsync(n1.Db, "SELECT member_count FROM extents WHERE id = @p0", ct, s.Id));
                Check.Equal(11L, count, "member count follows");
                Check.True((await Run(engine, c, "TS.INFO s", ct)).Contains("totalSamples\r\n:11\r\n", StringComparison.Ordinal), "TS.INFO unchanged by the sweep");
                Check.Equal("*1\r\n*2\r\n:89\r\n+1\r\n", await Run(engine, c, "TS.RANGE s - + COUNT 1", ct), "oldest sample inside the retention");
            }));

            cases.Add(BothCase("T-TSR-53", "Compaction writes and the feeding sample are one step; MULTI/EXEC runs series commands", durable, async (engine, cid, ct) =>
            {
                DataTypeContext c = TimeSeriesEngineHarness.Context(cid, ReplyProtocolEnum.Resp2, false);
                await Run(engine, c, "TS.CREATE s", ct);
                await Run(engine, c, "TS.CREATE d", ct);
                await Run(engine, c, "TS.CREATERULE s d AGGREGATION max 10", ct);
                Check.Equal("*3\r\n:1\r\n:12\r\n:25\r\n", await Run(engine, c, "TS.MADD s 1 5 s 12 7 s 25 1", ct), "TS.MADD");
                Check.Equal("*2\r\n*2\r\n:0\r\n+5\r\n*2\r\n:10\r\n+7\r\n", await Run(engine, c, "TS.RANGE d - +", ct), "both buckets closed by the same command");
                Check.Equal(":30\r\n", await Run(engine, c, "TS.INCRBY s 2 TIMESTAMP 30", ct), "TS.INCRBY");
                Check.Equal("*2\r\n:30\r\n+3\r\n", await Run(engine, c, "TS.GET s", ct), "INCRBY adds to the last value");
                Check.Equal("*2\r\n:20\r\n+1\r\n", await Run(engine, c, "TS.GET d", ct), "bucket closed by INCRBY");
            }));

            return new TestSuiteDescriptor(Suite, "T-TSR-40+: time series in the Memory and Durable engines", cases);
        }

        #endregion

        #region Private-Methods

        private static async Task ReplayAsync(Func<TimeSeriesReferenceSuite.VectorGroup, ReplyProtocolEnum, Task<ReplayTarget>> target, bool maskChunks, CancellationToken ct)
        {
            List<string> failures = new List<string>();
            int compared = 0;
            string now = ":" + TimeSeriesEngineHarness.FrozenNowMs + "\r\n";
            foreach (TimeSeriesReferenceSuite.VectorGroup group in TimeSeriesReferenceSuite.LoadVectors())
            {
                if (maskChunks && TimeSeriesReferenceSuite.ChunkDictionaryGroups.Contains(group.Id)) continue;
                foreach (ReplyProtocolEnum protocol in new ReplyProtocolEnum[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
                {
                    ReplayTarget t = await target(group, protocol).ConfigureAwait(false);
                    try
                    {
                        foreach (TimeSeriesReferenceSuite.VectorCommand c in group.Commands)
                        {
                            string expected = protocol == ReplyProtocolEnum.Resp2 ? c.Resp2 : c.Resp3;
                            string actual = await TimeSeriesEngineHarness.RunAsync(t.Engine, t.Context, c.Args, ct).ConfigureAwait(false);
                            compared++;
                            long stamped;
                            if (expected.StartsWith(":", StringComparison.Ordinal) && Int64.TryParse(expected.AsSpan(1, expected.Length - 3), out stamped) && stamped >= TimeSeriesReferenceSuite.NowThreshold)
                            {
                                expected = now;
                            }
                            if (maskChunks)
                            {
                                expected = MaskChunks(expected);
                                actual = MaskChunks(actual);
                            }
                            if (TimeSeriesReferenceSuite._MemoryUsage.Replace(expected, "$1#") != TimeSeriesReferenceSuite._MemoryUsage.Replace(actual, "$1#"))
                            {
                                failures.Add(group.Id + " " + (protocol == ReplyProtocolEnum.Resp2 ? "RESP2 " : "RESP3 ") + String.Join(" ", c.Args)
                                    + "\n      expected " + CommandReplyWire.Escape(expected) + "\n      actual   " + CommandReplyWire.Escape(actual));
                            }
                        }
                    }
                    finally
                    {
                        await t.Dispose().ConfigureAwait(false);
                    }
                }
            }
            if (failures.Count > 0)
            {
                StringBuilder sb = new StringBuilder();
                sb.Append(failures.Count).Append(" of ").Append(compared).Append(" replies differ from Redis:");
                for (int i = 0; i < failures.Count && i < 10; i++) sb.Append("\n  ").Append(failures[i]);
                throw new InvalidOperationException(sb.ToString());
            }
        }

        /// <summary>
        /// Durable has no chunks: TS.INFO reports the chunks its samples would fill when appended in order, which
        /// differs from Redis after upserts, deletes, and trims split or emptied chunks.
        /// </summary>
        private static string MaskChunks(string wire)
        {
            string masked = _ChunkCount.Replace(wire, "$1#");
            int i = masked.IndexOf("+Chunks\r\n", StringComparison.Ordinal);
            return i < 0 ? masked : masked.Substring(0, i) + "+Chunks#";
        }

        private static KeyValuePair<string, Func<Task>> Op(string name, Func<Task> body)
        {
            return new KeyValuePair<string, Func<Task>>(name, body);
        }

        private static async Task<byte[]> DumpAsync(IDataTypeEngine engine, DataTypeContext context, string key, CancellationToken ct)
        {
            DataTypeCommand command = DataTypeCommandParser.Parse("DUMP", key);
            CommandReply reply = await command.ExecuteAsync(engine, context, ct).ConfigureAwait(false);
            Check.NotNull(reply.Bytes, "DUMP " + key);
            return reply.Bytes!;
        }

        private static async Task<string> RestoreAsync(IDataTypeEngine engine, DataTypeContext context, string key, byte[] payload, CancellationToken ct)
        {
            List<ReadOnlyMemory<byte>> args = new List<ReadOnlyMemory<byte>>
            {
                Encoding.ASCII.GetBytes("RESTORE"), Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes("0"), payload, Encoding.ASCII.GetBytes("REPLACE")
            };
            CommandReply reply;
            try
            {
                reply = await DataTypeCommandParser.Parse(args).ExecuteAsync(engine, context, ct).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                reply = CommandReply.Error(e.Message);
            }
            return CommandReplyWire.Render(reply, context.ReplyProtocol);
        }

        private static async Task<TimeSeriesEnvelope> EnvelopeAsync(IDataTypeEngine engine, DataTypeContext context, string key, CancellationToken ct)
        {
            ValueReadResult read = await engine.ValueReadAsync(context, new ValueReadRequest { Key = key }, ct).ConfigureAwait(false);
            TimeSeriesEnvelope? env = read.Envelope as TimeSeriesEnvelope;
            Check.NotNull(env, "envelope of " + key);
            return env!;
        }

        private static Task<string> Run(IDataTypeEngine engine, DataTypeContext context, string line, CancellationToken ct)
        {
            return TimeSeriesEngineHarness.RunAsync(engine, context, line, ct);
        }

        private static async Task ExpectKeysAsync(IDataTypeEngine engine, DataTypeContext context, string filter, CancellationToken ct, params string[] keys)
        {
            string wire = await Run(engine, context, "TS.QUERYINDEX " + filter, ct).ConfigureAwait(false);
            List<string> got = TimeSeriesEngineHarness.Bulks(wire);
            got.Sort(StringComparer.Ordinal);
            List<string> want = new List<string>(keys);
            want.Sort(StringComparer.Ordinal);
            Check.Equal(String.Join(",", want), String.Join(",", got), "TS.QUERYINDEX " + filter);
        }

        private static int CountOccurrences(string text, string part)
        {
            int n = 0;
            int i = 0;
            while ((i = text.IndexOf(part, i, StringComparison.Ordinal)) >= 0)
            {
                n++;
                i += part.Length;
            }
            return n;
        }

        private static TestCaseDescriptor RespCase(string id, string name, bool durable, Func<int, CancellationToken, Task> body)
        {
            // Over RESP against a fresh Memory server, then a fresh Durable server when PostgreSQL is available.
            return Case(id, name + (durable ? " (Memory and Durable)" : " (Memory)"), async ct =>
            {
                List<TestTargetEnum> targets = new List<TestTargetEnum> { TestTargetEnum.Memory };
                if (durable) targets.Add(TestTargetEnum.Durable);
                foreach (TestTargetEnum target in targets)
                {
                    await using (RestTestServer server = await RestTestServer.StartAsync(target, false, true, false, false, null, ct).ConfigureAwait(false))
                    {
                        try
                        {
                            await body(server.RespPort, ct).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            throw new InvalidOperationException(target + ": " + e.Message, e);
                        }
                    }
                }
            });
        }

        private static void Expect(List<string> actual, string what, params string[] expected)
        {
            Check.Equal(String.Join(" | ", expected), String.Join(" | ", actual), what);
        }
        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private static TestCaseDescriptor Skip(string id, string name, string reason)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: reason);
        }

        private static TestCaseDescriptor DurableCase(string id, string name, bool available, Func<ServiceStack, ServiceStack, string, CancellationToken, Task> body)
        {
            if (!available) return Skip(id, name, NoDurable);
            return Case(id, name, ct => TimeSeriesEngineHarness.WithDurableAsync((n1, n2, cid) => body(n1, n2, cid, ct), ct));
        }

        private static TestCaseDescriptor BothCase(string id, string name, bool durable, Func<IDataTypeEngine, string, CancellationToken, Task> body)
        {
            return Case(id, name + " (Memory and Durable)", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (MemoryDataTypeEngine memory = new MemoryDataTypeEngine(store))
                {
                    MemoryContainer mc = MemoryTestHelper.NewContainer(store);
                    try
                    {
                        await body(memory, mc.Id, ct).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        throw new InvalidOperationException("Memory: " + e.Message, e);
                    }
                }
                if (!durable) return;
                await TimeSeriesEngineHarness.WithDurableAsync(async (n1, n2, cid) =>
                {
                    try
                    {
                        await body(n1.CreateEngine(), cid, ct).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        throw new InvalidOperationException("Durable: " + e.Message, e);
                    }
                }, ct).ConfigureAwait(false);
            });
        }

        #endregion

        #region Private-Types

        private sealed class ReplayTarget
        {
            internal ReplayTarget(IDataTypeEngine engine, DataTypeContext context, Func<Task> dispose)
            {
                Engine = engine;
                Context = context;
                Dispose = dispose;
            }

            internal IDataTypeEngine Engine { get; }

            internal DataTypeContext Context { get; }

            internal Func<Task> Dispose { get; }
        }

        #endregion
    }
}
