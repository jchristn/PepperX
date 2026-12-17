namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Settings;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// What others see and wait for while a script runs in Memory mode, above all one that holds only its declared keys: no value
    /// from the middle of a script on any protocol, BUSY when it takes long, no stall of other databases, locks for the time series
    /// that are linked to a key, and one decision about memory per script.
    /// </summary>
    public static class ScriptSharedPathSuite
    {
        private const string Suite = "ScriptSharedPath";
        private const long _SixteenMiB = 16L * 1024 * 1024;
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(120);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "What others see of a running script (T-SHARE)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(Suite, "T-SHARE-12", "T-SHARE-12: No read over REST or RESP, listing, or search sees a value from the middle of a script", ReadersAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-13", "T-SHARE-13: RENAME and TS.ADD of a linked time series wait for the series linked to it, in scripts and in MULTI", LinkedSeriesAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-14", "T-SHARE-14: Compaction rules survive renames that race", RenameRaceAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-15", "T-SHARE-15: A long script does not stall another database", OtherDatabaseAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-16", "T-SHARE-16: A script whose keys hold much runs alone after all, also in MULTI", LargeValuesAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-17", "T-SHARE-17: Waiting for a slow shared script ends with BUSY, on a key, on a lock it shares, and on the container", BusyAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-18", "T-SHARE-18: Shared scripts and readers of the whole container take turns", RoomAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-19", "T-SHARE-19: With eviction, scripts of many clients get no false OOM", EvictionAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-20", "T-SHARE-20: Memory is settled once before a script, a function, or EXEC, as Redis 8.12.1 does", SettledAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-29", "T-SHARE-29: While the keys to evict are in use, scripts, EXEC, and SET wait for memory without locks, and for a bounded time", WaitForRoomAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-30", "T-SHARE-30: Scripts that add no data do not wait for memory, a transaction waits once, and a waiting script keeps no place", WaitOnlyForRoomAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-21", "T-SHARE-21: Scripts that wait for their turn do not pile up memory above the limit", QueuedMemoryAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-22", "T-SHARE-22: A shared script that takes long before its first write runs again alone, and nobody sees the first run", RestartAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-23", "T-SHARE-23: Many writes to an indexed hash, large single elements, and long pending lists do not share", IndexedAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-24", "T-SHARE-24: A script behind a listing that waits for a slow script gets BUSY", BehindListingAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-25", "T-SHARE-25: Work on long texts does not hold the locks that databases share", LongTextsAsync)
            });
        }

        #region Readers

        private static async Task ReadersAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            await client.CommandAsync("SET", "k", "clean").ConfigureAwait(false);
            await client.CommandAsync("SET", "other", "clean").ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", "idx", "ON", "HASH", "PREFIX", "1", "d:", "SCHEMA", "st", "TAG").ConfigureAwait(false), "index");
            await client.CommandAsync("HSET", "d:1", "st", "clean").ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            MemoryContainer container = ContainerOf(store, "k");
            string path = "/v1.0/containers/" + Uri.EscapeDataString(container.GetName());
            using (HttpResponseMessage put = await server.Client.PutAsync(path + "/object?key=up", new StringContent("clean"), token).ConfigureAwait(false)) Check.True(put.IsSuccessStatusCode, "upload");

            foreach (bool shared in new bool[] { true, false })
            {
                ParkedScript script = new ParkedScript(store, container, shared,
                    new string[][] { new string[] { "SET", "k", "DIRTY" }, new string[] { "SET", "up", "DIRTY" }, new string[] { "HSET", "d:1", "st", "DIRTY" }, new string[] { "SET", "DIRTYKEY", "x" } },
                    new string[][] { new string[] { "SET", "k", "clean" }, new string[] { "SET", "up", "clean" }, new string[] { "HSET", "d:1", "st", "clean" }, new string[] { "DEL", "DIRTYKEY" } },
                    "k", "up", "d:1", "DIRTYKEY");
                await script.StartAsync(token).ConfigureAwait(false);

                Dictionary<string, Task<string>> readers = new Dictionary<string, Task<string>>();
                foreach (string url in new string[] { "/object?key=k", "/object?key=up", "/object/metadata?key=k", "/object?key=DIRTYKEY", "/objects", "/versions" }) readers["GET " + url] = HttpAsync(server, path + url, token);
                foreach (string[] command in new string[][]
                {
                    new string[] { "GET", "k" }, new string[] { "EXISTS", "DIRTYKEY" }, new string[] { "DBSIZE" }, new string[] { "SCAN", "0" },
                    new string[] { "FT.SEARCH", "idx", "@st:{DIRTY}", "NOCONTENT" }, new string[] { "FT.SEARCH", "idx", "*" }, new string[] { "FT.TAGVALS", "idx", "st" },
                    new string[] { "FT.AGGREGATE", "idx", "*", "GROUPBY", "1", "@st" }
                }) readers[String.Join(" ", command)] = AskAsync(server, 0, token, command);
                readers["MULTI FT.SEARCH"] = InMultiAsync(server, token, "FT.SEARCH", "idx", "@st:{DIRTY}", "NOCONTENT");
                Task<string> elsewhere = AskAsync(server, 1, token, "GET", "other");

                await Task.Delay(400, token).ConfigureAwait(false);
                foreach (KeyValuePair<string, Task<string>> reader in readers)
                    Check.False(reader.Value.IsCompleted, "shared: " + shared + ", waits for the script: " + reader.Key + (reader.Value.IsCompletedSuccessfully ? ", but: " + reader.Value.Result : String.Empty));
                Check.True(elsewhere.IsCompleted, "another database goes on");
                script.Finish();
                await script.Running!.WaitAsync(_Wait, token).ConfigureAwait(false);
                foreach (KeyValuePair<string, Task<string>> reader in readers)
                {
                    string seen = await reader.Value.WaitAsync(_Wait, token).ConfigureAwait(false);
                    bool named = reader.Key.Contains("DIRTYKEY", StringComparison.Ordinal);
                    Check.True((named || !seen.Contains("DIRTY", StringComparison.Ordinal)) && !seen.Contains("d:1\r\n$0", StringComparison.Ordinal), reader.Key + " saw " + seen);
                }
                Check.Equal("*1\r\n:0\r\n", await readers["FT.SEARCH idx @st:{DIRTY} NOCONTENT"].ConfigureAwait(false), "the index never shows the value");
                CheckFree(store);
            }

            // Reads of other keys run beside a shared script.
            ParkedScript beside = new ParkedScript(store, container, true, new string[][] { new string[] { "SET", "k", "DIRTY" } }, new string[][] { new string[] { "SET", "k", "clean" } }, "k");
            await beside.StartAsync(token).ConfigureAwait(false);
            Check.True((await HttpAsync(server, path + "/object?key=other", token).WaitAsync(_Wait, token).ConfigureAwait(false)).Contains("clean", StringComparison.Ordinal), "REST beside");
            Check.Equal("$5\r\nclean\r\n", await AskAsync(server, 0, token, "GET", "other").WaitAsync(_Wait, token).ConfigureAwait(false), "RESP beside");
            beside.Finish();
            await beside.Running!.WaitAsync(_Wait, token).ConfigureAwait(false);
            CheckFree(store);
        }

        #endregion

        #region Time-Series

        private static async Task LinkedSeriesAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            foreach (string how in new string[] { "RENAME", "EVAL", "EVAL alone", "MULTI", "MULTI EVAL", "MULTI TS.ADD", "MULTI RENAMENX" })
            {
                await client.CommandAsync("FLUSHDB").ConfigureAwait(false);
                await client.CommandAsync("TS.CREATE", "s").ConfigureAwait(false);
                await client.CommandAsync("TS.CREATE", "d").ConfigureAwait(false);
                Check.Equal("+OK\r\n", await client.CommandAsync("TS.CREATERULE", "s", "d", "AGGREGATION", "sum", "10").ConfigureAwait(false), "rule");
                await client.CommandAsync("TS.ADD", "s", "1", "5").ConfigureAwait(false);
                MemoryContainer container = ContainerOf(store, "s");
                container.TryGetEntry("d", out MemoryEntry entry);
                MemoryTimeSeriesValue linked = (MemoryTimeSeriesValue)entry.Value;

                // As any command on d does
                int stripe = store.Locks.GetStripe(container.Id, "d");
                await container.Gate.EnterReadAsync(token).ConfigureAwait(false);
                await store.Locks.WaitAsync(stripe, token).ConfigureAwait(false);
                const string rename = "return redis.call('rename', KEYS[1], KEYS[2])";
                Task<string> running;
                if (how == "RENAME") running = client.CommandAsync("RENAME", "s", "s2");
                else if (how == "EVAL") running = client.CommandAsync("EVAL", rename, "2", "s", "s2");
                else if (how == "EVAL alone") running = client.CommandAsync("EVAL", rename + " -- " + "KEYS[1] .. ''", "2", "s", "s2");
                else if (how == "MULTI") running = InMultiAsync(server, token, "RENAME", "s", "s2");
                else if (how == "MULTI RENAMENX") running = InMultiAsync(server, token, "RENAMENX", "s", "s2");
                else if (how == "MULTI EVAL") running = InMultiAsync(server, token, "EVAL", rename, "2", "s", "s2");
                else running = InMultiAsync(server, token, "TS.ADD", "s", "20", "5");
                await Task.Delay(300, token).ConfigureAwait(false);
                bool completed = running.IsCompleted;
                string? source = linked.Meta!.SourceKey;
                long samples = linked.Samples!.SampleCount;
                store.Locks.Release(stripe);
                container.Gate.ExitRead();
                Check.False(completed, how + " waits for the linked series");
                Check.Equal("s 0", source + " " + samples, how + " changes nothing meanwhile");
                string reply = await running.WaitAsync(_Wait, token).ConfigureAwait(false);
                Check.False(reply.Contains("-", StringComparison.Ordinal), how + ": " + reply);
                if (how != "MULTI TS.ADD") Check.Equal("s2", linked.Meta!.SourceKey, how + " points the linked series at the new key");
                else Check.Equal(1L, linked.Samples!.SampleCount, "the bucket was closed");
                CheckFree(store);
            }

            // The engine's own check for a script that holds only its keys
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(_SixteenMiB, "noeviction")))
            {
                await harness.OkAsync("TS.CREATE", "s").ConfigureAwait(false);
                await harness.OkAsync("TS.CREATE", "d").ConfigureAwait(false);
                await harness.OkAsync("TS.CREATERULE", "s", "d", "AGGREGATION", "sum", "10").ConfigureAwait(false);
                foreach (string[] command in new string[][] { new string[] { "RENAME", "s", "s2" }, new string[] { "TS.ADD", "s", "1", "1" }, new string[] { "TS.DEL", "d", "0", "1" } })
                {
                    await Check.ThrowsAsync<ScriptIsolationException>(() => harness.Engine.ScriptExecuteAsync(harness.Context, Keyed(harness.ContainerId, (s, t) => s.ExecuteAsync(DataTypeCommandParser.Parse(command), t), command.Skip(1).Take(2).ToArray()), token), String.Join(" ", command)).ConfigureAwait(false);
                    CheckFree(harness.Store);
                }
                await harness.Engine.ScriptExecuteAsync(harness.Context, Keyed(harness.ContainerId, (s, t) => s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "RENAME", "s", "s2" }), t), "s", "s2", "d"), token).ConfigureAwait(false);
                Check.True(harness.Entry("s2") != null, "with every linked key declared");
            }
        }

        private static async Task RenameRaceAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient one = await ConnectAsync(server, token).ConfigureAwait(false);
            using RespPushClient two = await ConnectAsync(server, token).ConfigureAwait(false);
            foreach (string how in new string[] { "EVAL", "MULTI", "MULTI EVAL" })
            {
                int lost = 0;
                for (int i = 0; i < 1500; i++)
                {
                    string a = "s" + i, b = "x" + i, d = "d" + i, f = "e" + i;
                    await one.CommandAsync("TS.CREATE", a).ConfigureAwait(false);
                    await one.CommandAsync("TS.CREATE", d).ConfigureAwait(false);
                    await one.CommandAsync("TS.CREATERULE", a, d, "AGGREGATION", "sum", "10").ConfigureAwait(false);
                    await Task.WhenAll(RenameAsync(one, how, a, b), RenameAsync(two, how, d, f)).WaitAsync(_Wait, token).ConfigureAwait(false);
                    await one.CommandAsync("TS.ADD", b, "1", "5").ConfigureAwait(false);
                    await one.CommandAsync("TS.ADD", b, "20", "5").ConfigureAwait(false);
                    if (await one.CommandAsync("TS.RANGE", f, "-", "+").ConfigureAwait(false) == "*0\r\n") lost++;
                    await one.CommandAsync("DEL", b, f, a, d).ConfigureAwait(false);
                }
                Check.Equal(0, lost, how + ": rules lost");
            }
        }

        private static async Task RenameAsync(RespPushClient client, string how, string from, string to)
        {
            if (how.StartsWith("MULTI", StringComparison.Ordinal)) await client.CommandAsync("MULTI").ConfigureAwait(false);
            if (how.EndsWith("EVAL", StringComparison.Ordinal)) await client.CommandAsync("EVAL", "return redis.call('rename', KEYS[1], KEYS[2])", "2", from, to).ConfigureAwait(false);
            else await client.CommandAsync("RENAME", from, to).ConfigureAwait(false);
            if (how.StartsWith("MULTI", StringComparison.Ordinal)) await client.CommandAsync("EXEC").ConfigureAwait(false);
        }

        #endregion

        #region Long-Scripts

        private static async Task OtherDatabaseAsync(CancellationToken token)
        {
            const string slow = "for i = 1, 4000 do redis.call('smembers', KEYS[2]) end return 1";
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            client.ReplyTimeout = _Wait;
            await FillAsync(client, "big", 5000).ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            string first = ContainerOf(store, "big").Id;
            using RespPushClient other = await ConnectAsync(server, token).ConfigureAwait(false);
            other.ReplyTimeout = _Wait;
            await other.CommandAsync("SELECT", "1").ConfigureAwait(false);
            await other.CommandAsync("SET", "warm", "1").ConfigureAwait(false);
            string clash = Clash(store, first, "big", ContainerOf(store, "warm").Id);

            List<string> many = new List<string> { "EVAL", slow, "40000", "x", "big" };
            for (int i = 2; i < 40000; i++) many.Add("x" + i);
            foreach (string[] command in new string[][] { new string[] { "EVAL", slow, "2", "x", "big" }, many.ToArray() })
            {
                Task<string> running = client.CommandAsync(command);
                await Task.Delay(100, token).ConfigureAwait(false);
                int asked = 0;
                while (!running.IsCompleted)
                {
                    Check.Equal("$-1\r\n", await other.CommandAsync("GET", clash).ConfigureAwait(false), "another database");
                    if (!running.IsCompleted) asked++;
                }
                Check.Equal(":1\r\n", await running.ConfigureAwait(false), "script");
                Check.True(asked > 10, "another database was served while the script ran, " + asked + " times");
            }
        }

        private static async Task LargeValuesAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            await FillAsync(client, "small", 100).ConfigureAwait(false);
            for (int i = 0; i < 3; i++) await FillAsync(client, "large", 5000, i * 5000).ConfigureAwait(false);
            await client.CommandAsync("SET", "long", new string('x', 2 * 1024 * 1024)).ConfigureAwait(false);
            MemoryContainer container = ContainerOf(server.Server.MemoryStore!, "small");
            const string read = "return #redis.call('smembers', KEYS[1])";
            const string count = "return redis.call('scard', KEYS[1])";
            const string hash = "return redis.sha1hex(redis.call('get', KEYS[1]))";
            foreach (bool multi in new bool[] { false, true })
            {
                Check.True(await RunsBesideAsync(server, container, multi, token, "EVAL", read, "1", "small").ConfigureAwait(false), "a small set, MULTI: " + multi);
                Check.False(await RunsBesideAsync(server, container, multi, token, "EVAL", read, "1", "large").ConfigureAwait(false), "a large set, MULTI: " + multi);
                Check.True(await RunsBesideAsync(server, container, multi, token, "EVAL", count, "1", "large").ConfigureAwait(false), "a large set that is not read, MULTI: " + multi);
                Check.False(await RunsBesideAsync(server, container, multi, token, "EVAL", hash, "1", "long").ConfigureAwait(false), "a long text, MULTI: " + multi);
                Check.True(await RunsBesideAsync(server, container, multi, token, "EVAL", "return redis.call('strlen', KEYS[1])", "1", "long").ConfigureAwait(false), "a long text that is not read, MULTI: " + multi);
                Check.False(await RunsBesideAsync(server, container, multi, token, new string[] { "EVAL", count, "65" }.Concat(Enumerable.Range(0, 65).Select(i => "n" + i)).ToArray()).ConfigureAwait(false), "65 keys, MULTI: " + multi);
                Check.True(await RunsBesideAsync(server, container, multi, token, new string[] { "EVAL", count, "64" }.Concat(Enumerable.Range(0, 64).Select(i => "n" + i)).ToArray()).ConfigureAwait(false), "64 keys, MULTI: " + multi);
                Check.False(await RunsBesideAsync(server, container, multi, token, new string[] { "EVAL", "for _, v in ipairs(ARGV) do redis.call('sadd', KEYS[1], v) end", "1", "n" }.Concat(Enumerable.Range(0, 65).Select(i => "n" + i)).ToArray()).ConfigureAwait(false), "a loop over 65 arguments, MULTI: " + multi);
                Check.True(await RunsBesideAsync(server, container, multi, token, new string[] { "EVAL", "return redis.call('sadd', KEYS[1], unpack(ARGV))", "1", "n" }.Concat(Enumerable.Range(0, 1024).Select(i => "n" + i)).ToArray()).ConfigureAwait(false), "1,024 arguments, MULTI: " + multi);
                Check.False(await RunsBesideAsync(server, container, multi, token, "EVAL", "return redis.call('set', KEYS[1], ARGV[1])", "1", "w", new string('x', 65537)).ConfigureAwait(false), "long arguments, MULTI: " + multi);
            }
        }

        private static async Task RestartAsync(CancellationToken token)
        {
            // A text of 8 MB: more than a script may have built when it writes, and more than a few milliseconds of work.
            string build = "redis.log(redis.LOG_WARNING, 'once') local seen = redis.call('get', KEYS[1]) local none = redis.call('get', KEYS[2]) local r = math.random(1000000000) local a = ARGV[1] "
                + String.Concat(Enumerable.Repeat("a = a .. a ", 8)) + "redis.sha1hex(a) redis.sha1hex(a) redis.sha1hex(a) local t = redis.call('time') ";
            TestScriptServer scripts = new TestScriptServer();
            List<string> recorded = new List<string>();
            scripts.OnRecord = (spec, args) => recorded.Add(spec.Name);
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(_SixteenMiB, "noeviction")))
            {
                await harness.OkAsync("SET", "k", "v").ConfigureAwait(false);
                ScriptHost host = new ScriptHost(new RespCommandTable(RespServerCommandNames.All, DataTypeCommandParser.Specs, null, RespServerCommandNames.Extensions), scripts, "8.12.1", 2);
                foreach (string end in new string[] { "redis.call('set', KEYS[1], #a) return {seen, #a}", "return {seen, #a}", "return redis.call('incr', KEYS[1])" })
                {
                    await harness.OkAsync("SET", "k", "v").ConfigureAwait(false);
                    recorded.Clear();
                    scripts.Messages.Clear();
                    long hits = harness.Store.Statistics.KeyspaceHits;
                    long misses = harness.Store.Statistics.KeyspaceMisses;
                    ScriptDefinition code = host.Compile(Encoding.UTF8.GetBytes(build + end), new ScriptLimits());
                    Check.True(code.Code.ExclusiveReason == null, "it may share: " + code.Code.ExclusiveReason);
                    ScriptCall call = new ScriptCall(code, harness.Context)
                    {
                        Keys = new byte[][] { Encoding.UTF8.GetBytes("k"), Encoding.UTF8.GetBytes("none") },
                        Arguments = new byte[][] { Encoding.UTF8.GetBytes(new string('x', 32768)) },
                        Limits = new ScriptLimits { MaxCommands = 4 }
                    };
                    ScriptResult result = await host.ExecuteAsync(harness.Engine, call, token).ConfigureAwait(false);
                    Check.Equal("it ran too long, or used too much memory, before its first write", call.ExclusiveReason, end);
                    Check.Equal(2, result.Attempts, "it ran twice");
                    Check.Equal(1, scripts.Messages.Count, "one message in the log");
                    Check.True(result.Commands <= 4 && result.Commands == recorded.Count, "each command is counted once: " + String.Join(",", recorded));
                    Check.Equal(misses + 1, harness.Store.Statistics.KeyspaceMisses, "one miss");
                    Check.True(harness.Store.Statistics.KeyspaceHits - hits <= 2, "hits are counted once");
                    Check.Equal(end.Contains("incr", StringComparison.Ordinal) ? ScriptOutcomeEnum.Error : ScriptOutcomeEnum.Completed, result.Outcome, end);
                    if (end.Contains("'set'", StringComparison.Ordinal)) Check.Equal("8388608", EngineHarness.Text(await harness.RunAsync("GET", "k").ConfigureAwait(false)), "the write");
                    CheckFree(harness.Store);
                }

                // Between the two runs a kill finds nothing, and a client that leaves ends the wait. One that came before it counts.
                foreach (bool before in new bool[] { true, false })
                {
                    int abandoned = 0;
                    int stopped = 0;
                    ScriptControl control = new ScriptControl(String.Empty, harness.ContainerId, null, Array.Empty<byte[]>(), false, 1) { Abandon = () => abandoned++ };
                    control.Start(() => stopped++);
                    if (before) control.Disconnect();
                    Check.Equal(!before, control.Restart(), "it runs again");
                    if (!before) Check.Equal(ScriptKillResultEnum.None, control.Kill(), "nothing runs");
                    if (!before) control.Disconnect();
                    Check.Equal(before ? "0 1" : "1 0", abandoned + " " + stopped, "the client left, before the restart: " + before);
                }

                // With this log factor every read counts, so a run that does not count would show.
                harness.Store.LfuLogFactor = 0;
                Limit(harness.Store, _SixteenMiB, "allkeys-lfu");
                await harness.OkAsync("SET", "k", "v").ConfigureAwait(false);
                ContainerOf(harness.Store, "k").TryGetEntry("k", out MemoryEntry read);
                uint used = read.LfuState & 255;
                ScriptCall twice = new ScriptCall(host.Compile(Encoding.UTF8.GetBytes(build + "return #a"), new ScriptLimits()), harness.Context)
                {
                    Keys = new byte[][] { Encoding.UTF8.GetBytes("k"), Encoding.UTF8.GetBytes("none") },
                    Arguments = new byte[][] { Encoding.UTF8.GetBytes(new string('x', 32768)) }
                };
                Check.Equal(2, (await host.ExecuteAsync(harness.Engine, twice, token).ConfigureAwait(false)).Attempts, "it ran twice under LFU");
                Check.Equal(used + 1, read.LfuState & 255, "one read for LFU");

                // Fast scripts run once, and what they did is shown also when they write nothing or fail.
                foreach (string source in new string[] { "redis.log(redis.LOG_WARNING, 'x') return redis.call('get', KEYS[1])", "redis.log(redis.LOG_WARNING, 'x') redis.call('get', KEYS[1]) error('e')" })
                {
                    recorded.Clear();
                    scripts.Messages.Clear();
                    ScriptCall call = new ScriptCall(host.Compile(Encoding.UTF8.GetBytes(source), new ScriptLimits()), harness.Context) { Keys = new byte[][] { Encoding.UTF8.GetBytes("k") } };
                    ScriptResult result = await host.ExecuteAsync(harness.Engine, call, token).ConfigureAwait(false);
                    Check.True(result.Attempts == 2 || call.ExclusiveReason == null, "it ran once");
                    Check.Equal("1 1", scripts.Messages.Count + " " + recorded.Count, source);
                }
            }
        }

        private static async Task IndexedAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            string Writes(int count)
            {
                return String.Concat(Enumerable.Repeat("redis.call('hset', KEYS[1], 'n', 1) ", count)) + "return 1";
            }

            await client.CommandAsync("HSET", "h", "t", "small").ConfigureAwait(false);
            await client.CommandAsync("HSET", "h2", "t", new string('x', 40000)).ConfigureAwait(false);
            await client.CommandAsync("HSET", "h3", "t", new string('x', 9000000)).ConfigureAwait(false);
            MemoryContainer container = ContainerOf(server.Server.MemoryStore!, "h");
            await client.CommandAsync("XADD", "s", "1-1", "a", "b").ConfigureAwait(false);
            await client.CommandAsync("XGROUP", "CREATE", "s", "g", "0").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "for i = 2, 2101 do redis.call('xadd', KEYS[1], i .. '-1', 'a', 'b') end redis.call('xreadgroup', 'group', 'g', 'c', 'streams', KEYS[1], '>') return redis.call('xtrim', KEYS[1], 'maxlen', 1)", "1", "s").ConfigureAwait(false);
            foreach (bool indexed in new bool[] { false, true })
            {
                if (indexed) Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", "idx", "ON", "HASH", "PREFIX", "1", "h", "SCHEMA", "t", "TEXT", "n", "NUMERIC").ConfigureAwait(false), "index");
                foreach (bool multi in new bool[] { false, true })
                {
                    string name = ", indexed: " + indexed + ", MULTI: " + multi;
                    Check.True(await RunsBesideAsync(server, container, multi, token, "EVAL", Writes(8), "1", "h").ConfigureAwait(false), "8 writes" + name);
                    Check.Equal(!indexed, await RunsBesideAsync(server, container, multi, token, "EVAL", Writes(9), "1", "h").ConfigureAwait(false), "9 writes" + name);
                    Check.Equal(!indexed, await RunsBesideAsync(server, container, multi, token, "EVAL", Writes(1), "1", "h2").ConfigureAwait(false), "a write to a long hash" + name);
                    Check.Equal(!indexed, await RunsBesideAsync(server, container, multi, token, "EVAL", "return redis.call('hset', KEYS[1], 'u', ARGV[1])", "1", "h", new string('y', 5000)).ConfigureAwait(false), "a write of a long text" + name);
                    await client.CommandAsync("HDEL", "h", "u").ConfigureAwait(false);
                    Check.True(await RunsBesideAsync(server, container, multi, token, "EVAL", "return redis.call('hget', KEYS[1], 'n')", "1", "h2").ConfigureAwait(false), "a read of a long hash" + name);
                    Check.False(await RunsBesideAsync(server, container, multi, token, "EVAL", "return redis.call('hget', KEYS[1], 'n')", "1", "h3").ConfigureAwait(false), "a hash whose elements can be very long" + name);
                    Check.False(await RunsBesideAsync(server, container, multi, token, "EVAL", "return redis.call('xpending', KEYS[1], 'g')", "1", "s").ConfigureAwait(false), "a long pending list" + name);
                }
            }
        }

        private static async Task LongTextsAsync(CancellationToken token)
        {
            string digits = new string('1', 60000);
            string[] many = Enumerable.Range(0, 1000).Select(i => "m" + i).ToArray();
            string Repeat(string text, int count)
            {
                return String.Concat(Enumerable.Repeat(text, count));
            }

            (string Script, string[] Arguments)[] cases = new (string Script, string[] Arguments)[]
            {
                ("local a = ARGV[1] local x for i = 1, 64 do " + Repeat("x = tonumber(a) ", 100) + "end return 1", new string[] { digits }),
                ("local a = ARGV[1] local x for i = 1, 64 do " + Repeat("x = a + 0 ", 100) + "end return 1", new string[] { digits }),
                ("local a, b, x = ARGV[1], ARGV[2], 0 for i = 1, 64 do " + Repeat("x = a == b ", 4000) + "end return 1", new string[] { new string('x', 30000), new string('x', 30000) }),
                ("local x for i = 1, 64 do " + Repeat("x = {unpack(ARGV)} ", 1000) + "end return 1", many)
            };
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            client.ReplyTimeout = _Wait;
            await client.CommandAsync("SET", "seed", "1").ConfigureAwait(false);
            MemoryContainer container = ContainerOf(server.Server.MemoryStore!, "seed");
            foreach ((string Script, string[] Arguments) one in cases)
            foreach (bool multi in new bool[] { false, true })
                Check.False(await RunsBesideAsync(server, container, multi, token, new string[] { "EVAL", one.Script, "1", "k" }.Concat(one.Arguments).ToArray()).ConfigureAwait(false), "MULTI: " + multi + ", " + one.Script.Substring(0, 70));

            // What it builds can be long, so in MULTI, where it cannot run again, it is alone from the start.
            string[] builds = new string[] { "EVAL", "local a = ARGV[1] .. 'x' return redis.call('set', KEYS[1], a)", "1", "k", "v" };
            Check.True(await RunsBesideAsync(server, container, false, token, builds).ConfigureAwait(false), "a script that joins two texts");
            Check.False(await RunsBesideAsync(server, container, true, token, builds).ConfigureAwait(false), "the same in MULTI");
        }

        private static async Task BusyAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            await client.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "300").ConfigureAwait(false);
            await client.CommandAsync("MSET", "k", "1", "other", "1").ConfigureAwait(false);
            await client.CommandAsync("FT.CREATE", "idx", "ON", "HASH", "PREFIX", "1", "d:", "SCHEMA", "st", "TAG").ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            MemoryContainer container = ContainerOf(store, "k");
            Check.Equal("+OK\r\n", await AskAsync(server, 1, token, "SET", "warm", "1").ConfigureAwait(false), "database 1");
            string clash = Clash(store, container.Id, "k", ContainerOf(store, "warm").Id);

            foreach (bool function in new bool[] { false, true })
            {
                ParkedScript script = new ParkedScript(store, container, true, new string[][] { new string[] { "SET", "k", "2" } }, new string[][] { new string[] { "SET", "k", "1" } }, "k") { IsFunction = function };
                await script.StartAsync(token).ConfigureAwait(false);
                Task<string> before = AskAsync(server, 0, token, "GET", "other");
                Check.Equal("$1\r\n1\r\n", await before.WaitAsync(_Wait, token).ConfigureAwait(false), "another key");
                Dictionary<string, Task<string>> waiting = new Dictionary<string, Task<string>>
                {
                    ["GET k"] = AskAsync(server, 0, token, "GET", "k"),
                    ["INCR k"] = AskAsync(server, 0, token, "INCR", "k"),
                    ["MGET"] = AskAsync(server, 0, token, "MGET", "other", "k"),
                    ["EVAL"] = AskAsync(server, 0, token, "EVAL", "return redis.call('get', KEYS[1])", "1", "k"),
                    ["EVAL alone"] = AskAsync(server, 0, token, "EVAL", "return redis.call('get', KEYS[1] .. '')", "1", "k"),
                    ["GET of a key of another database on the same lock"] = AskAsync(server, 1, token, "GET", clash),
                    ["DBSIZE"] = AskAsync(server, 0, token, "DBSIZE"),
                    ["FT.SEARCH"] = AskAsync(server, 0, token, "FT.SEARCH", "idx", "*"),
                    ["EXEC"] = InMultiAsync(server, token, "GET", "k")
                };
                await Task.Delay(50, token).ConfigureAwait(false);
                Task<string> queued = AskAsync(server, 0, token, "GET", "other");
                string busy = "-BUSY Redis is busy running a script. You can only call " + (function ? "FUNCTION KILL" : "SCRIPT KILL");
                foreach (KeyValuePair<string, Task<string>> one in waiting)
                {
                    string reply = await one.Value.WaitAsync(TimeSpan.FromSeconds(20), token).ConfigureAwait(false);
                    // SCRIPT KILL would find nothing from another database.
                    string expected = one.Key.Contains("another database", StringComparison.Ordinal) ? "-BUSY Redis is busy running a script in another database. Try again later.\r\n" : one.Key == "EXEC" ? "-EXECABORT Transaction discarded because of: " + busy.Substring(1) : busy;
                    Check.True(reply.StartsWith(expected, StringComparison.Ordinal), one.Key + " gets BUSY, not " + reply);
                }
                string after = await queued.WaitAsync(TimeSpan.FromSeconds(20), token).ConfigureAwait(false);
                Check.True(after == "$1\r\n1\r\n" || after.StartsWith(busy, StringComparison.Ordinal), "behind DBSIZE: " + after);
                Check.Equal("$1\r\n1\r\n", await AskAsync(server, 0, token, "GET", "other").WaitAsync(TimeSpan.FromSeconds(20), token).ConfigureAwait(false), "the container is not blocked");
                Check.True((await AskAsync(server, 0, token, "GET", "k").ConfigureAwait(false)).StartsWith(busy, StringComparison.Ordinal), "later callers");

                // REST waits, as it does for a script that runs alone.
                Task<string> rest = HttpAsync(server, "/v1.0/containers/" + Uri.EscapeDataString(container.GetName()) + "/object?key=k", token);
                await Task.Delay(500, token).ConfigureAwait(false);
                Check.False(rest.IsCompleted, "REST waits");
                script.Finish();
                await script.Running!.WaitAsync(_Wait, token).ConfigureAwait(false);
                Check.Equal("200 1", await rest.WaitAsync(_Wait, token).ConfigureAwait(false), "REST");
                Check.Equal("$1\r\n1\r\n", await client.CommandAsync("GET", "k").ConfigureAwait(false), "free again");
                CheckFree(store);
            }
        }

        private static async Task BehindListingAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            await client.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "300").ConfigureAwait(false);
            await client.CommandAsync("MSET", "k", "1", "free", "1").ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            MemoryContainer container = ContainerOf(store, "k");
            ParkedScript script = new ParkedScript(store, container, true, new string[][] { new string[] { "SET", "k", "2" } }, Array.Empty<string[]>(), "k");
            await script.StartAsync(token).ConfigureAwait(false);
            Task<string> listing = HttpAsync(server, "/v1.0/containers/" + Uri.EscapeDataString(container.GetName()) + "/objects", token);
            await Task.Delay(200, token).ConfigureAwait(false);
            foreach (bool multi in new bool[] { false, true })
            {
                string[] command = new string[] { "EVAL", "return redis.call('get', KEYS[1])", "1", "free" };
                string reply = await (multi ? InMultiAsync(server, token, command) : AskAsync(server, 0, token, command)).WaitAsync(TimeSpan.FromSeconds(20), token).ConfigureAwait(false);
                Check.True(reply.Contains("BUSY Redis is busy running a script. You can only call SCRIPT KILL", StringComparison.Ordinal), "a script on a free key, MULTI: " + multi + ": " + reply);
            }
            Check.False(listing.IsCompleted, "the listing still waits");
            script.Finish();
            await script.Running!.WaitAsync(_Wait, token).ConfigureAwait(false);
            await listing.WaitAsync(_Wait, token).ConfigureAwait(false);
            Check.Equal("$1\r\n1\r\n", await client.CommandAsync("EVAL", "return redis.call('get', KEYS[1])", "1", "free").ConfigureAwait(false), "afterwards");
            CheckFree(store);
        }

        private static async Task RoomAsync(CancellationToken token)
        {
            MemoryScriptRoom room = new MemoryScriptRoom();
            MemoryScriptHold one = new MemoryScriptHold(null);
            MemoryScriptHold two = new MemoryScriptHold(null);
            MemoryScriptHold three = new MemoryScriptHold(null);
            await room.EnterScriptAsync(one, TimeSpan.Zero, token).ConfigureAwait(false);
            Check.True(room.EnterScriptAsync(two, TimeSpan.Zero, token).IsCompletedSuccessfully, "scripts share");
            using (CancellationTokenSource left = new CancellationTokenSource())
            {
                Task<bool> gone = room.EnterReaderAsync(TimeSpan.Zero, left.Token);
                Task late = room.EnterScriptAsync(three, TimeSpan.Zero, token);
                Check.False(gone.IsCompleted || late.IsCompleted, "a reader waits, and a script behind it");
                left.Cancel();
                await Check.ThrowsAsync<OperationCanceledException>(() => gone, "left").ConfigureAwait(false);
                await late.WaitAsync(_Wait, token).ConfigureAwait(false);
            }
            Check.False(await room.EnterReaderAsync(TimeSpan.FromMilliseconds(20), token).WaitAsync(_Wait, token).ConfigureAwait(false), "busy");
            Task<bool> first = room.EnterReaderAsync(TimeSpan.FromMinutes(1), token);
            Task<bool> second = room.EnterReaderAsync(TimeSpan.Zero, token);
            room.ExitScript(one);
            room.ExitScript(two);
            Check.False(first.IsCompleted || second.IsCompleted, "one script is left");
            room.ExitScript(three);
            Check.True(await first.WaitAsync(_Wait, token).ConfigureAwait(false) && await second.WaitAsync(_Wait, token).ConfigureAwait(false), "both readers");
            Task script = room.EnterScriptAsync(one, TimeSpan.Zero, token);
            Task<bool> third = room.EnterReaderAsync(TimeSpan.Zero, token);
            room.ExitReader();
            Check.False(script.IsCompleted || third.IsCompleted, "the script waits, and a reader behind it");
            room.ExitReader();
            await script.WaitAsync(_Wait, token).ConfigureAwait(false);
            Check.False(third.IsCompleted, "now the reader waits");
            room.ExitScript(one);
            Check.True(await third.WaitAsync(_Wait, token).ConfigureAwait(false), "its turn");
            room.ExitReader();
            Check.True(room.IsEmpty, "empty");

            int scripts = 0;
            int readers = 0;
            int wrong = 0;
            await Task.WhenAll(Enumerable.Range(0, 8).Select(id => Task.Run(async () =>
            {
                for (int i = 0; i < 20000; i++)
                {
                    if (id % 2 == 0)
                    {
                        MemoryScriptHold hold = new MemoryScriptHold(null);
                        await room.EnterScriptAsync(hold, TimeSpan.Zero, token).ConfigureAwait(false);
                        Interlocked.Increment(ref scripts);
                        if (Volatile.Read(ref readers) != 0) Interlocked.Increment(ref wrong);
                        Interlocked.Decrement(ref scripts);
                        room.ExitScript(hold);
                    }
                    else
                    {
                        using CancellationTokenSource give = new CancellationTokenSource();
                        Task<bool> wait = room.EnterReaderAsync(TimeSpan.FromMinutes(1), give.Token);
                        if (i % 5 == 0) give.Cancel();
                        try
                        {
                            await wait.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            continue;
                        }
                        Interlocked.Increment(ref readers);
                        if (Volatile.Read(ref scripts) != 0) Interlocked.Increment(ref wrong);
                        Interlocked.Decrement(ref readers);
                        room.ExitReader();
                    }
                }
            }, token))).WaitAsync(_Wait, token).ConfigureAwait(false);
            Check.Equal(0, wrong, "never both");
            Check.True(room.IsEmpty, "empty after the race");
        }

        #endregion

        #region Memory

        private static async Task EvictionAsync(CancellationToken token)
        {
            const string set = "return redis.call('set', KEYS[1], ARGV[1])";
            const string library = "#!lua name=fill\nredis.register_function('fill', function(keys, args) return redis.call('set', keys[1], args[1]) end)";
            string pad = new string('p', 20000);
            foreach (string how in new string[] { "shared", "alone", "function", "MULTI" })
            {
                await using RestTestServer server = await StartAsync(token, settings =>
                {
                    settings.Storage.Memory.MaxMemoryBytes = _SixteenMiB;
                    settings.Storage.Memory.EvictionPolicy = "allkeys-lru";
                }).ConfigureAwait(false);
                server.Settings!.Resp.Scripting.SharedPathEnabled = how != "alone";
                if (how == "function") await AskAsync(server, 0, token, "FUNCTION", "LOAD", library).ConfigureAwait(false);
                int refused = 0;
                long most = 0;
                MemoryStore store = server.Server.MemoryStore!;
                await Task.WhenAll(Enumerable.Range(0, 8).Select(id => Task.Run(async () =>
                {
                    using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
                    for (int i = 0; i < 1500; i++)
                    {
                        string key = "f" + id + "-" + i;
                        if (how == "MULTI") await client.CommandAsync("MULTI").ConfigureAwait(false);
                        string reply = how == "function"
                            ? await client.CommandAsync("FCALL", "fill", "1", key, pad).ConfigureAwait(false)
                            : await client.CommandAsync("EVAL", set, "1", key, pad).ConfigureAwait(false);
                        if (how == "MULTI") reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                        if (!reply.Contains("OK", StringComparison.Ordinal)) Interlocked.Increment(ref refused);
                        long used = store.Accountant.UsedBytes;
                        if (used > Volatile.Read(ref most)) Volatile.Write(ref most, used);
                    }
                }, token))).WaitAsync(_Wait, token).ConfigureAwait(false);
                Check.Equal(0, refused, how + ": refused");
                Check.True(most < _SixteenMiB + (2 * 1024 * 1024), how + ": memory stays near the limit, at most " + most);
            }
        }

        // Redis checks the memory when a script's turn comes, so only the script that runs can go over the limit, by what it writes.
        private static async Task QueuedMemoryAsync(CancellationToken token)
        {
            const long limit = 4 * _SixteenMiB;
            const long written = 4L * 1024 * 1024;
            string script = String.Concat(Enumerable.Range(1, 4).Select(i => "redis.call('setrange', KEYS[" + i + "], 999999, 'x') ")) + "return 1";
            foreach (string policy in new string[] { "noeviction", "allkeys-lru" })
            foreach (string how in new string[] { "EVAL", "EVAL shared", "EXEC", "EXEC all", "EVAL all" })
            {
                await using RestTestServer server = await StartAsync(token, settings =>
                {
                    settings.Storage.Memory.MaxMemoryBytes = limit;
                    settings.Storage.Memory.EvictionPolicy = policy;
                }).ConfigureAwait(false);
                server.Settings!.Resp.Scripting.SharedPathEnabled = how == "EVAL shared";
                string source = how.EndsWith("all", StringComparison.Ordinal) ? "redis.call('select', 0) " + script : script;
                MemoryStore store = server.Server.MemoryStore!;
                int ok = 0;
                int refused = 0;
                long peak = 0;
                bool done = false;
                Task watch = Task.Run(async () =>
                {
                    while (!Volatile.Read(ref done))
                    {
                        peak = Math.Max(peak, store.Accountant.UsedBytes);
                        await Task.Yield();
                    }
                }, token);
                await Task.WhenAll(Enumerable.Range(0, 16).Select(id => Task.Run(async () =>
                {
                    using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
                    client.ReplyTimeout = _Wait;
                    for (int i = 0; i < 40; i++)
                    {
                        string[] command = new string[] { "EVAL", source, "4" }.Concat(Enumerable.Range(0, 4).Select(k => "b" + id + "-" + i + "-" + k)).ToArray();
                        if (how.StartsWith("EXEC", StringComparison.Ordinal)) await client.CommandAsync("MULTI").ConfigureAwait(false);
                        string reply = await client.CommandAsync(command).ConfigureAwait(false);
                        if (how.StartsWith("EXEC", StringComparison.Ordinal)) reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                        if (reply.EndsWith(":1\r\n", StringComparison.Ordinal)) Interlocked.Increment(ref ok);
                        else if (reply.Contains("OOM", StringComparison.Ordinal)) Interlocked.Increment(ref refused);
                        else Check.Equal(":1", reply, how);
                    }
                }, token))).WaitAsync(_Wait, token).ConfigureAwait(false);
                Volatile.Write(ref done, true);
                await watch.ConfigureAwait(false);
                string name = policy + ", " + how + ": peak " + (peak * 100 / limit) + "% of the limit, " + ok + " done, " + refused + " refused";
                Check.True(peak <= limit + written + (1024 * 1024), name);
                if (policy == "noeviction") Check.True(ok < 20 && refused > 600, name);
                else Check.Equal(0, refused, name);
            }
        }

        private static async Task WaitForRoomAsync(CancellationToken token)
        {
            const string write = "return redis.call('incr', KEYS[1])";
            foreach (string how in new string[] { "SET", "EVAL", "EVAL shared", "EVAL all", "EXEC", "EXEC all", "EXEC plain" })
            foreach (bool freed in new bool[] { true, false })
            {
                string name = how + (freed ? ", room after 500 ms" : ", no room") + ": ";
                await using RestTestServer server = await StartAsync(token, settings =>
                {
                    settings.Storage.Memory.MaxMemoryBytes = 4 * _SixteenMiB;
                    settings.Storage.Memory.EvictionPolicy = "allkeys-lru";
                }).ConfigureAwait(false);
                server.Settings!.Resp.Scripting.SharedPathEnabled = how == "EVAL shared";
                MemoryStore store = server.Server.MemoryStore!;
                using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
                using RespPushClient reader = await ConnectAsync(server, token).ConfigureAwait(false);
                await client.CommandAsync("SELECT", "1").ConfigureAwait(false);
                for (int i = 0; i < 30; i++) await client.CommandAsync("SETRANGE", "big" + i, "999999", "x").ConfigureAwait(false);
                await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
                await client.CommandAsync("SET", "small", "1").ConfigureAwait(false);

                // As a long script in database 1 does. What is left to evict in database 0 is far too little.
                MemoryContainer held = ContainerOf(store, "big0");
                await held.Gate.EnterWriteAsync(token).ConfigureAwait(false);
                bool entered = true;
                try
                {
                    Limit(store, _SixteenMiB, "allkeys-lru");
                    Stopwatch clock = Stopwatch.StartNew();
                    string source = how.EndsWith("all", StringComparison.Ordinal) ? "redis.call('select', 0) " + write : write;
                    Task<string> call = Task.Run(async () =>
                    {
                        if (how == "SET") return await client.CommandAsync("SET", "n", "1").ConfigureAwait(false);
                        if (how.StartsWith("EVAL", StringComparison.Ordinal)) return await client.CommandAsync("EVAL", source, "1", "n").ConfigureAwait(false);
                        await client.CommandAsync("MULTI").ConfigureAwait(false);
                        if (how == "EXEC plain") await client.CommandAsync("INCR", "n").ConfigureAwait(false);
                        else await client.CommandAsync("EVAL", source, "1", "n").ConfigureAwait(false);
                        return await client.CommandAsync("EXEC").ConfigureAwait(false);
                    }, token);

                    int reads = 0;
                    while (clock.ElapsedMilliseconds < 500)
                    {
                        // A script that may use every database waits for the one that is held before it looks at the memory.
                        if (how.EndsWith("all", StringComparison.Ordinal)) await Task.Delay(10, token).ConfigureAwait(false);
                        else await reader.CommandAsync("GET", "small").ConfigureAwait(false);
                        reads++;
                    }
                    Check.False(call.IsCompleted, name + "it waits");
                    Check.True(reads > 400 || how.EndsWith("all", StringComparison.Ordinal), name + "only " + reads + " reads of the same database in 500 ms");
                    if (freed || how.EndsWith("all", StringComparison.Ordinal))
                    {
                        held.Gate.ExitWrite();
                        entered = false;
                    }

                    string reply = await call.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                    bool refused = reply.Contains("OOM", StringComparison.Ordinal) || reply.Contains("EXECABORT", StringComparison.Ordinal);
                    Check.Equal(entered, refused, name + "reply " + reply.TrimEnd() + " after " + clock.ElapsedMilliseconds + " ms");
                    Check.True(clock.Elapsed < TimeSpan.FromSeconds(how == "EXEC plain" ? 4 : 3), name + "it ended after " + clock.ElapsedMilliseconds + " ms");
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes || entered, name + "memory " + store.Accountant.UsedBytes);
                }
                finally
                {
                    if (entered) held.Gate.ExitWrite();
                }
            }
        }

        // What redis:8.12.1 runs above maxmemory needs no room here, also while the keys that could be evicted are in use.
        private static async Task WaitOnlyForRoomAsync(CancellationToken token)
        {
            const string del = "if redis.call('exists', KEYS[1]) == 1 then return redis.call('del', KEYS[1]) end return 0";
            const string set = "return redis.call('set', KEYS[1], 'v')";
            await using RestTestServer server = await StartAsync(token, settings =>
            {
                settings.Storage.Memory.MaxMemoryBytes = 4 * _SixteenMiB;
                settings.Storage.Memory.EvictionPolicy = "allkeys-lru";
                settings.Resp.Scripting.MaxConcurrent = 1;
            }).ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "1").ConfigureAwait(false);
            for (int i = 0; i < 30; i++) await client.CommandAsync("SETRANGE", "big" + i, "999999", "x").ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            await client.CommandAsync("FUNCTION", "LOAD", "#!lua name=l\nredis.register_function{function_name = 'n', callback = function(k, a) return 1 end, flags = {'no-writes'}}").ConfigureAwait(false);
            MemoryContainer held = ContainerOf(store, "big0");
            await held.Gate.EnterWriteAsync(token).ConfigureAwait(false);
            try
            {
                Limit(store, _SixteenMiB, "allkeys-lru");
                List<string> slow = new List<string>();

                async Task CheckAsync(string name, int least, int most, bool refused, params string[][] commands)
                {
                    Stopwatch clock = Stopwatch.StartNew();
                    string reply = String.Empty;
                    foreach (string[] command in commands) reply = await client.CommandAsync(command).ConfigureAwait(false);
                    long took = clock.ElapsedMilliseconds;
                    Console.WriteLine("T-SHARE-30: " + name + ": " + took + " ms, " + reply.TrimEnd().Replace("\r\n", " ", StringComparison.Ordinal));
                    bool oom = reply.Contains("OOM", StringComparison.Ordinal) || reply.Contains("EXECABORT", StringComparison.Ordinal);
                    if (took < least || took > most || oom != refused) slow.Add(name + ": " + took + " ms, " + reply.TrimEnd());
                }

                string[] multi = new string[] { "MULTI" };
                string[] exec = new string[] { "EXEC" };
                foreach (bool sharing in new bool[] { false, true })
                {
                    server.Settings!.Resp.Scripting.SharedPathEnabled = sharing;
                    string mark = sharing ? "shared, " : String.Empty;
                    await CheckAsync(mark + "EVAL_RO", 0, 500, false, new string[] { "EVAL_RO", "return 1", "0" }).ConfigureAwait(false);
                    await CheckAsync(mark + "no commands", 0, 500, false, new string[] { "EVAL", "return 1", "0" }).ConfigureAwait(false);
                    await CheckAsync(mark + "reads", 0, 500, false, new string[] { "EVAL", "return redis.call('get', KEYS[1])", "1", "n" }).ConfigureAwait(false);
                    await CheckAsync(mark + "deletes", 0, 500, false, new string[] { "EVAL", del, "1", "n" }).ConfigureAwait(false);
                    await CheckAsync(mark + "no-writes", 0, 500, false, new string[] { "EVAL", "#!lua flags=no-writes\nreturn 1", "0" }).ConfigureAwait(false);
                    await CheckAsync(mark + "allow-oom", 0, 500, false, new string[] { "EVAL", "#!lua flags=allow-oom\n" + del, "1", "n" }).ConfigureAwait(false);
                    await CheckAsync(mark + "function", 0, 500, false, new string[] { "FCALL", "n", "0" }).ConfigureAwait(false);
                    await CheckAsync(mark + "deletes in MULTI", 0, 500, false, multi, new string[] { "EVAL", del, "1", "n" }, new string[] { "DEL", "n" }, exec).ConfigureAwait(false);

                    // Redis refuses these, so they wait for room.
                    await CheckAsync(mark + "writes", 900, 1900, true, new string[] { "EVAL", set, "1", "n" }).ConfigureAwait(false);
                    await CheckAsync(mark + "a #! line", 900, 1900, true, new string[] { "EVAL", "#!lua\nreturn 1", "0" }).ConfigureAwait(false);
                    await CheckAsync(mark + "a write that may not run", 900, 1900, false, new string[] { "EVAL", "if redis.call('exists', KEYS[1]) == 1 then " + set + " end return 1", "1", "n" }).ConfigureAwait(false);
                    await CheckAsync(mark + "writes in MULTI", 900, 1900, true, multi, new string[] { "EVAL", set, "1", "n" }, new string[] { "EVAL", set, "1", "n" }, exec).ConfigureAwait(false);
                    await CheckAsync(mark + "SET in MULTI", 900, 1900, true, multi, new string[] { "SET", "a", "1" }, new string[] { "SET", "b", "1" }, new string[] { "SET", "c", "1" }, exec).ConfigureAwait(false);
                }
                Check.Equal(String.Empty, String.Join("; ", slow), "time and reply");

                // Only one script may run at once, and the one that waits for memory is not it.
                Task<string> waiting = client.CommandAsync("EVAL", set, "1", "n");
                await Task.Delay(200, token).ConfigureAwait(false);
                Check.Equal(":1\r\n", await other.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "another script");
                Check.False(waiting.IsCompleted, "it ran while the first one waits");
                Check.True((await waiting.ConfigureAwait(false)).Contains("OOM", StringComparison.Ordinal), "the first one");
                Check.Equal(":1\r\n", await other.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "the place is free again");
            }
            finally
            {
                held.Gate.ExitWrite();
            }
        }

        // The expected replies are those of redis:8.12.1 for the same steps.
        private static async Task SettledAsync(CancellationToken token)
        {
            const string oom = "-OOM command not allowed when used memory > 'maxmemory'.";
            const string write = "return redis.call('set', 'b', '1')";
            const string library = "#!lua name=l\nredis.register_function('w', function(k, a) return redis.call('set', 'b', '1') end)\n"
                + "redis.register_function{function_name = 'o', callback = function(k, a) return redis.call('set', 'b', '1') end, flags = {'allow-oom'}}\n"
                + "redis.register_function{function_name = 'n', callback = function(k, a) return redis.call('get', 'b') end, flags = {'no-writes'}}";
            await using RestTestServer server = await StartAsync(token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            await client.CommandAsync("FUNCTION", "LOAD", library).ConfigureAwait(false);

            async Task FullAsync()
            {
                Limit(store, 1024L * 1024 * 1024, "noeviction");
                for (int i = 0; i < 5; i++) await client.CommandAsync("SET", "a" + i, new string('x', 5000000)).ConfigureAwait(false);
                await client.CommandAsync("SET", "b", "0").ConfigureAwait(false);
                Limit(store, store.Accountant.UsedBytes - 1000, "noeviction");
            }

            await FullAsync().ConfigureAwait(false);
            Check.True((await client.CommandAsync("EVAL", write, "0").ConfigureAwait(false)).StartsWith(oom, StringComparison.Ordinal), "write");
            Check.True((await client.CommandAsync("EVAL", "return redis.call('set', KEYS[1], '1')", "1", "b").ConfigureAwait(false)).StartsWith(oom, StringComparison.Ordinal), "shared write");
            Check.True((await client.CommandAsync("EVAL", "redis.call('get', 'a1') " + write, "0").ConfigureAwait(false)).StartsWith(oom, StringComparison.Ordinal), "read, then write");
            Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", "#!lua flags=allow-oom\n" + write, "0").ConfigureAwait(false), "allow-oom");
            Check.True((await client.CommandAsync("EVAL", "#!lua\nreturn redis.call('get', 'b')", "0").ConfigureAwait(false)).StartsWith(oom, StringComparison.Ordinal), "a shebang without flags");
            Check.Equal("$1\r\n1\r\n", await client.CommandAsync("EVAL", "#!lua flags=no-writes\nreturn redis.call('get', 'b')", "0").ConfigureAwait(false), "no-writes");
            Check.Equal("$1\r\n1\r\n", await client.CommandAsync("EVAL", "return redis.call('get', 'b')", "0").ConfigureAwait(false), "read");
            Check.True((await client.CommandAsync("FCALL", "w", "0").ConfigureAwait(false)).StartsWith(oom, StringComparison.Ordinal), "function");
            Check.Equal("+OK\r\n", await client.CommandAsync("FCALL", "o", "0").ConfigureAwait(false), "function with allow-oom");
            Check.Equal("$1\r\n1\r\n", await client.CommandAsync("FCALL", "n", "0").ConfigureAwait(false), "function with no-writes");
            Check.True((await client.CommandAsync("EVAL", "local r = redis.pcall('set', 'b', '3') return {r.err, redis.call('exists', 'a1')}", "0").ConfigureAwait(false)).Contains(":1\r\n", StringComparison.Ordinal), "goes on after pcall");
            Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", "redis.call('del', 'a1') " + write, "0").ConfigureAwait(false), "after its first write");

            // EXEC settles once: making room in it does not help a later script, and filling up does not stop one.
            await FullAsync().ConfigureAwait(false);
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "for i = 0, 4 do redis.call('del', 'a' .. i) end return 1", "0").ConfigureAwait(false);
            await client.CommandAsync("EVAL", write, "0").ConfigureAwait(false);
            string full = await client.CommandAsync("EXEC").ConfigureAwait(false);
            Check.True(full.StartsWith("*2\r\n:1\r\n" + oom, StringComparison.Ordinal), "EXEC that makes room: " + full);
            Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", write, "0").ConfigureAwait(false), "and the next command has it");
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "for i = 1, 9 do redis.call('set', 'c' .. i, string.rep('x', 5000000)) end return 1", "0").ConfigureAwait(false);
            await client.CommandAsync("EVAL", write, "0").ConfigureAwait(false);
            Check.Equal("*2\r\n:1\r\n+OK\r\n", await client.CommandAsync("EXEC").ConfigureAwait(false), "EXEC that fills up");
            Check.True((await client.CommandAsync("EVAL", write, "0").ConfigureAwait(false)).StartsWith(oom, StringComparison.Ordinal), "and the next command is refused");

            // A policy with nothing to evict
            await FullAsync().ConfigureAwait(false);
            Limit(store, store.MaxMemoryBytes, "volatile-lru");
            Check.True((await client.CommandAsync("EVAL", write, "0").ConfigureAwait(false)).StartsWith(oom, StringComparison.Ordinal), "volatile-lru without volatile keys");
            Limit(store, store.MaxMemoryBytes, "allkeys-lru");
            Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", write, "0").ConfigureAwait(false), "allkeys-lru");
        }

        #endregion

        #region Helpers

        private static Task<RestTestServer> StartAsync(CancellationToken token, Action<PepperXSettings>? configure = null)
        {
            return RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, settings =>
            {
                settings.Resp.Scripting.SharedPathEnabled = true;
                configure?.Invoke(settings);
            }, token);
        }

        private static Task<RespPushClient> ConnectAsync(RestTestServer server, CancellationToken token)
        {
            return RespPushClient.ConnectAsync(server.RespPort, token);
        }

        private static MemoryContainer ContainerOf(MemoryStore store, string key)
        {
            return store.GetContainers().Find(c => c.TryGetEntry(key, out MemoryEntry _))!;
        }

        private static async Task<string> AskAsync(RestTestServer server, int database, CancellationToken token, params string[] command)
        {
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            client.ReplyTimeout = _Wait;
            if (database != 0) await client.CommandAsync("SELECT", database.ToString()).ConfigureAwait(false);
            return await client.CommandAsync(command).ConfigureAwait(false);
        }

        private static async Task<string> InMultiAsync(RestTestServer server, CancellationToken token, params string[] command)
        {
            using RespPushClient client = await ConnectAsync(server, token).ConfigureAwait(false);
            client.ReplyTimeout = _Wait;
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            await client.CommandAsync(command).ConfigureAwait(false);
            return await client.CommandAsync("EXEC").ConfigureAwait(false);
        }

        private static async Task<string> HttpAsync(RestTestServer server, string path, CancellationToken token)
        {
            using HttpResponseMessage response = await server.Client.GetAsync(path, token).ConfigureAwait(false);
            return (int)response.StatusCode + " " + await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }

        private static async Task FillAsync(RespPushClient client, string key, int members, int from = 0)
        {
            await client.CommandAsync(new string[] { "SADD", key }.Concat(Enumerable.Range(from, members).Select(i => "member-" + i)).ToArray()).ConfigureAwait(false);
        }

        private static string Clash(MemoryStore store, string container, string key, string other)
        {
            int stripe = store.Locks.GetStripe(container, key);
            for (int i = 0; ; i++)
            {
                if (store.Locks.GetStripe(other, "c" + i) == stripe) return "c" + i;
            }
        }

        // Whether a command answers while another reader is inside the container.
        private static async Task<bool> RunsBesideAsync(RestTestServer server, MemoryContainer container, bool multi, CancellationToken token, params string[] command)
        {
            await container.Gate.EnterReadAsync(token).ConfigureAwait(false);
            bool beside;
            Task<string> reply;
            try
            {
                reply = multi ? InMultiAsync(server, token, command) : AskAsync(server, 0, token, command);
                Stopwatch watch = Stopwatch.StartNew();
                while (!reply.IsCompleted && !container.Gate.WriterActive && watch.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(1, token).ConfigureAwait(false);
                beside = reply.IsCompleted;
            }
            finally
            {
                container.Gate.ExitRead();
            }
            string text = await reply.WaitAsync(_Wait, token).ConfigureAwait(false);
            Check.False(text.StartsWith('-') || text.Contains("-ERR", StringComparison.Ordinal), "answer: " + text);
            return beside;
        }

        private static ScriptExecutionRequest Keyed(string containerId, ScriptBody body, params string[] keys)
        {
            return new ScriptExecutionRequest(body) { Keys = keys.Select(k => new DataTypeLockKey(containerId, k)).ToArray(), TouchesOnlyKeys = true };
        }

        private static void Limit(MemoryStore store, long bytes, string policy)
        {
            store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = bytes, EvictionPolicy = policy });
        }

        private static void CheckFree(MemoryStore store)
        {
            for (int i = 0; i < store.Locks.StripeCount; i++) Check.False(store.Locks.IsWriterHeld(i) || store.Locks.ReaderCount(i) > 0, "stripe " + i + " is free");
            foreach (MemoryContainer container in store.GetContainers())
            {
                Check.True(container.Gate.Room.IsEmpty, "the room is empty");
                Check.True(container.Gate.RunningScript == null, "no script is registered");
            }
        }

        #endregion
    }
}
