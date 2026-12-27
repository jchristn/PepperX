namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Data;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// T-SRAC: Lua scripts against every other way to change a key, through a running server, with exact counts. The scripts declare no keys.
    /// The same rules are tested on the engines alone by <see cref="MemoryScriptEngineSuite"/> and <see cref="DurableScriptSuite"/>.
    /// <para><c>LUA_FUZZ_SECONDS</c> makes the timed cases longer.</para>
    /// </summary>
    public static class RespScriptRaceSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that need PostgreSQL.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-SRAC-02", "Durable only (two nodes)" },
            { "T-SRAC-04", "Durable only (two nodes)" },
            { "T-SRAC-05", "Durable only (commit)" },
            { "T-SRAC-06", "Durable only (commit)" },
            { "T-SRAC-08", "Durable only (commit)" },
            { "T-SRAC-10", "Durable only (commit)" },
            { "T-SRAC-11", "Durable only (commit)" },
            { "T-SRAC-12", "Durable only (commit)" },
            { "T-SRAC-13", "Durable only (commit)" },
            { "T-SRAC-14", "Durable only (commit)" },
            { "T-SRAC-15", "Durable only (commit)" },
            { "T-SRAC-16", "Durable only (graph cache)" },
            { "T-SRAC-17", "Durable only (extent files)" },
            { "T-SRAC-18", "Durable only (graph cache)" },
            { "T-SRAC-19", "Durable only (commit)" },
            { "T-SRAC-20", "Durable only (tables)" },
            { "T-SRAC-21", "Durable only (connections)" },
            { "T-SRAC-22", "Durable only (tables)" }
        };

        #endregion

        #region Private-Members

        private const string Suite = "RespScriptRace";
        private const string Conflict = "-ERR the script could not run because of conflicting transactions; retry\r\n";

        // Reads a string and a hash field, works for a moment, and writes them.
        private const string Add =
            "local n = tonumber(redis.call('get', 'n')) local f = tonumber(redis.call('hget', 'h', 'f')) for i = 1, 200 do n = n + 1 - 1 end "
            + "redis.call('set', 'n', n + 1) redis.call('hset', 'h', 'f', f + 1) return 1";

        // A key that expires, or is evicted, must not do so while a script looks at it.
        private const string Look =
            "local torn = 0 for k = 0, 9 do local a = redis.call('exists', 'gone' .. k) local v = redis.call('get', 'gone' .. k) for i = 1, 300 do end local b = redis.call('exists', 'gone' .. k) "
            + "if a ~= b or (a == 1) ~= (v ~= false) then torn = torn + 1 end end return torn";

        private static readonly TimeSpan _Wait = TimeSpan.FromMinutes(5);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "RESP: scripts raced against other writers", new List<TestCaseDescriptor>
            {
                Case("T-SRAC-01", "Scripts raced against INCR, MULTI, REST PUT, S3 PUT, expiry, and eviction: exact counts", WritersAsync),
                Case("T-SRAC-02", "Scripts and MULTI that take keys in opposite orders on two nodes lose no update", OppositeKeysAsync),
                Case("T-SRAC-03", "Scripts that cross databases both ways beside MULTI, and containers created and deleted: exact sums", DatabasesAsync),
                Case("T-SRAC-04", "A node killed during a script commits nothing and releases its locks", KilledNodeAsync),
                Case("T-SRAC-05", "A commit that fails leaves no value, event, message, waiter, or file", FailedCommitAsync),
                Case("T-SRAC-06", "A commit that loses a race once runs the script again once, and its effects appear once", RetriedCommitAsync),
                Case("T-SRAC-07", "A value that INCR and MULTI change in place: GET's body has its own ETag, and If-Match loses no update", InPlaceAsync),
                Case("T-SRAC-08", "Only the last run of a script that runs again appears in commandstats, errorstats, and the log, also in MULTI", OneRunVisibleAsync),
                Case("T-SRAC-09", "What waits for the end of a script keeps none of its large arguments, also in MULTI", HeldBackAsync),
                Case("T-SRAC-10", "The values that a script writes count for its memory until the commit, also in MULTI", WrittenHeapAsync),
                Case("T-SRAC-11", "Only what a transaction still needs counts: not a value that was replaced, deleted, moved, or undone", WrittenLiveAsync),
                Case("T-SRAC-12", "The memory of all scripts is free again after a commit, an undo, a conflict, a kill, and a lost client", WrittenReturnedAsync),
                Case("T-SRAC-13", "A connection that fails to close after a commit costs neither the reply, nor the events, nor memory", CloseFailureAsync),
                Case("T-SRAC-14", "FLUSHDB and FLUSHALL of very many keys in a script and in MULTI: no memory for each key, a quick reply, events in order", FlushManyAsync),
                Case("T-SRAC-15", "The places and the memory of a script are free at its commit, and what it deleted goes afterwards", FreeAtCommitAsync),
                Case("T-SRAC-16", "A transaction keeps one graph of each vector set, right after every undo, and readers share one rebuild", VectorGraphsAsync),
                Case("T-SRAC-17", "Large values that plain commands make in MULTI go to their files early, and an undo takes the files away", EarlyFilesAsync),
                Case("T-SRAC-18", "A graph that a transaction only read is not shared again after its commit, also between nodes, and a lost rebuild has one successor", GraphsOfOthersAsync),
                Case("T-SRAC-19", "After its commit a script keeps no value that it wrote, and does not wait for those who read what it deleted", ValuesGoAsync),
                Case("T-SRAC-20", "FLUSHDB of a few keys takes no longer while very many deleted ones wait to be destroyed, and reads them only while an older transaction can see them", FlushBesideAsync),
                Case("T-SRAC-21", "Every event of FLUSHDB arrives once, also when PostgreSQL ends the connection meanwhile", FlushEventsSurviveAsync),
                Case("T-SRAC-22", "Each page of deleted rows reads only its own rows, also when the statistics do not know that so many are deleted", DeletedPagesAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct => await body(ct).ConfigureAwait(false), skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static TimeSpan Duration(int seconds)
        {
            return TimeSpan.FromSeconds(Int32.TryParse(Environment.GetEnvironmentVariable("LUA_FUZZ_SECONDS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int configured) ? configured : seconds);
        }

        private static async Task<RespPushClient> ConnectAsync(int port, int database, CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromMinutes(2);
            await client.CommandAsync("SELECT", database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            return client;
        }

        private static Task<RestTestServer> ServerAsync(bool s3, CancellationToken token, bool shared = false)
        {
            return RestTestServer.StartAsync(TestTarget.Current, s3, true, false, false, settings =>
            {
                // Off by default. In Durable mode it changes nothing.
                settings.Resp.Scripting.SharedPathEnabled = true;
                settings.Storage.Memory.MaxMemoryBytes = 32L * 1024 * 1024;
                settings.Storage.Memory.EvictionPolicy = "volatile-lru";
                if (shared) TestStorage.ShareAsync(settings, settings.Storage.Disk.RootDirectory, token).GetAwaiter().GetResult();
            }, token);
        }

        private static async Task OkAsync(RespPushClient client, params string[] command)
        {
            string reply = await client.CommandAsync(command).ConfigureAwait(false);
            Check.False(reply.StartsWith('-'), String.Join(" ", command) + ": " + reply);
        }

        private static Task Worker(int port, int database, int rounds, Func<RespPushClient, int, Task> round, CancellationToken token)
        {
            return Task.Run(async () =>
            {
                using RespPushClient client = await ConnectAsync(port, database, token).ConfigureAwait(false);
                for (int i = 0; i < rounds; i++) await round(client, i).ConfigureAwait(false);
            }, token);
        }

        private static async Task<long> NumberAsync(RespPushClient client, params string[] command)
        {
            return Int64.Parse(RespWireNode.Parse(await client.CommandAsync(command).ConfigureAwait(false)).Text, CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private-Methods-Writers

        private static async Task WritersAsync(CancellationToken token)
        {
            bool memory = TestTarget.Current == TestTargetEnum.Memory;
            int rounds = memory ? 1500 : 60;
            await using RestTestServer server = await ServerAsync(true, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await OkAsync(client, "SET", "n", "0").ConfigureAwait(false);
            await OkAsync(client, "HSET", "h", "f", "0").ConfigureAwait(false);

            List<Task> tasks = new List<Task>();
            long conflicts = 0;
            for (int w = 0; w < 3; w++)
            {
                tasks.Add(Worker(server.RespPort, 9, rounds, async (c, i) =>
                {
                    string reply = await c.CommandAsync("EVAL", Add, "0").ConfigureAwait(false);
                    while (reply == Conflict)
                    {
                        // Nothing happened, and the client has to try again.
                        Interlocked.Increment(ref conflicts);
                        reply = await c.CommandAsync("EVAL", Add, "0").ConfigureAwait(false);
                    }
                    Check.Equal(":1\r\n", reply, "script");
                }, token));
            }
            tasks.Add(Worker(server.RespPort, 9, rounds, async (c, i) =>
            {
                await OkAsync(c, "INCR", "n").ConfigureAwait(false);
                await OkAsync(c, "HINCRBY", "h", "f", "1").ConfigureAwait(false);
            }, token));
            tasks.Add(Worker(server.RespPort, 9, rounds, async (c, i) =>
            {
                string reply = Conflict;
                for (int attempt = 0; reply == Conflict; attempt++)
                {
                    if (attempt > 0) Interlocked.Increment(ref conflicts);
                    await OkAsync(c, "MULTI").ConfigureAwait(false);
                    await OkAsync(c, "HINCRBY", "h", "f", "1").ConfigureAwait(false);
                    if (i % 2 == 0) await OkAsync(c, "EVAL", Add, "0").ConfigureAwait(false);
                    await OkAsync(c, "INCR", "n").ConfigureAwait(false);
                    reply = await c.CommandAsync("EXEC").ConfigureAwait(false);
                }
                Check.True(reply.StartsWith(i % 2 == 0 ? "*3" : "*2", StringComparison.Ordinal) && !reply.Contains("\r\n-", StringComparison.Ordinal), "EXEC: " + reply);
            }, token));
            tasks.Add(Task.Run(() => ObjectAsync(server.Client, "/v1.0/containers/resp9/object?key=n", rounds, token), token));
            tasks.Add(Task.Run(() => ObjectAsync(server.Client, server.S3ServiceUrl + "/resp9/n", rounds, token), token));

            Task counted = Task.WhenAll(tasks);
            long looks = 0;
            long torn = 0;
            byte[] filler = new byte[200000];
            Task look = Task.Run(async () =>
            {
                using RespPushClient own = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
                while (!counted.IsCompleted)
                {
                    torn += await NumberAsync(own, "EVAL", Look, "0").ConfigureAwait(false);
                    looks++;
                }
            }, token);
            Task churn = Task.Run(async () =>
            {
                using RespPushClient own = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
                for (int i = 0; !counted.IsCompleted; i++)
                {
                    await OkAsync(own, "SET", "gone" + (i % 10), "v", "PX", "3").ConfigureAwait(false);
                    // Larger than the memory limit in all, so that Memory mode evicts.
                    if (memory || i % 20 == 0) await own.CommandAsync(new string[] { "SET", "fill" + (i % 400) }.Select(Encoding.ASCII.GetBytes).Append(filler).Concat(new string[] { "EX", "1000" }.Select(Encoding.ASCII.GetBytes)).ToArray()).ConfigureAwait(false);
                }
            }, token);
            await Task.WhenAll(counted, look, churn).WaitAsync(_Wait, token).ConfigureAwait(false);

            Check.Equal((7L * rounds) + (rounds / 2), await NumberAsync(client, "GET", "n").ConfigureAwait(false), "the string, beside " + looks + " looks and " + conflicts + " conflicts");
            Check.Equal((5L * rounds) + (rounds / 2), await NumberAsync(client, "HGET", "h", "f").ConfigureAwait(false), "the hash field");
            Check.Equal(0L, torn, "keys that came or went during a script, in " + looks + " scripts");
            Check.True(looks > 5, "scripts looked " + looks + " times");
            if (memory) Check.True(MemoryRespServer.Store(server).Statistics.EvictedKeys > 0, "the run evicted");
        }

        private static async Task InPlaceAsync(CancellationToken token)
        {
            int rounds = TestTarget.Current == TestTargetEnum.Memory ? 3000 : 100;
            await using RestTestServer server = await ServerAsync(true, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await OkAsync(client, "SET", "n", "0").ConfigureAwait(false);
            Task counted = Task.WhenAll(
                Worker(server.RespPort, 9, rounds, (c, i) => OkAsync(c, "INCR", "n"), token),
                Worker(server.RespPort, 9, rounds, async (c, i) =>
                {
                    await OkAsync(c, "MULTI").ConfigureAwait(false);
                    await OkAsync(c, "INCR", "n").ConfigureAwait(false);
                    await OkAsync(c, "EXEC").ConfigureAwait(false);
                }, token),
                Task.Run(() => ObjectAsync(server.Client, "/v1.0/containers/resp9/object?key=n", rounds, token), token),
                Task.Run(() => ObjectAsync(server.Client, server.S3ServiceUrl + "/resp9/n", rounds, token), token));
            int reads = 0;
            int mixed = 0;
            Task read = Task.Run(async () =>
            {
                for (; !counted.IsCompleted; reads++)
                {
                    using HttpResponseMessage response = await server.Client.GetAsync(reads % 2 == 0 ? "/v1.0/containers/resp9/object?key=n" : server.S3ServiceUrl + "/resp9/n", token).ConfigureAwait(false);
                    byte[] body = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                    if (response.Headers.ETag!.Tag != "\"" + Convert.ToHexStringLower(MD5.HashData(body)) + "\"") mixed++;
                }
            }, token);
            await Task.WhenAll(counted, read).WaitAsync(_Wait, token).ConfigureAwait(false);
            Check.Equal((4L * rounds) + " with 0 mixed reads", await NumberAsync(client, "GET", "n").ConfigureAwait(false) + " with " + mixed + " mixed reads", "the counter, and ETags of another value, in " + reads + " reads");
        }

        private static async Task ObjectAsync(HttpClient http, string path, int rounds, CancellationToken token)
        {
            for (int i = 0; i < rounds; i++)
            {
                for (int attempt = 0; ; attempt++)
                {
                    Check.True(attempt < 20000, "no progress with " + path);
                    using HttpResponseMessage read = await http.GetAsync(path, token).ConfigureAwait(false);
                    string text = await read.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    Check.Equal(HttpStatusCode.OK, read.StatusCode, "GET " + path + ": " + text);
                    using HttpRequestMessage write = new HttpRequestMessage(HttpMethod.Put, path) { Content = new StringContent((Int64.Parse(text, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture), Encoding.ASCII, "text/plain") };
                    write.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag!.ToString());
                    using HttpResponseMessage written = await http.SendAsync(write, token).ConfigureAwait(false);
                    if (written.IsSuccessStatusCode) break;
                    // Somebody else wrote first.
                    Check.True(written.StatusCode == HttpStatusCode.PreconditionFailed || written.StatusCode == HttpStatusCode.Conflict, "PUT " + path + ": " + (int)written.StatusCode + " " + await written.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                }
            }
        }

        #endregion

        #region Private-Methods-Opposite

        private static async Task OppositeKeysAsync(CancellationToken token)
        {
            const int keys = 6;
            const int workers = 4;
            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, token).ConfigureAwait(false);
            TimeSpan duration = Duration(10);
            long[] expected = new long[keys];
            long scripts = 0;
            long conflicts = 0;
            Stopwatch clock = Stopwatch.StartNew();
            List<Task> tasks = new List<Task>();
            for (int w = 0; w < workers * 2; w++)
            {
                int worker = w;
                tasks.Add(Task.Run(async () =>
                {
                    Random random = new Random(worker);
                    using RespPushClient client = await ConnectAsync(cluster.RespPort(worker), 0, token).ConfigureAwait(false);
                    while (clock.Elapsed < duration)
                    {
                        // One node goes up through the keys and the other one down.
                        int first = random.Next(keys - 1);
                        int second = random.Next(first + 1, keys);
                        string a = "k" + (worker % 2 == 0 ? first : second);
                        string b = "k" + (worker % 2 == 0 ? second : first);
                        if (random.Next(5) == 0)
                        {
                            await OkAsync(client, "MULTI").ConfigureAwait(false);
                            await OkAsync(client, "INCR", a).ConfigureAwait(false);
                            await OkAsync(client, "INCR", b).ConfigureAwait(false);
                            string done = await client.CommandAsync("EXEC").ConfigureAwait(false);
                            Check.True(done.StartsWith("*2\r\n:", StringComparison.Ordinal), "EXEC: " + done);
                        }
                        else
                        {
                            string reply = await client.CommandAsync("EVAL", "for _, k in ipairs(ARGV) do redis.call('set', k, (tonumber(redis.call('get', k)) or 0) + 1) end return 1", "0", a, b).ConfigureAwait(false);
                            Interlocked.Increment(ref scripts);
                            if (reply == Conflict)
                            {
                                Interlocked.Increment(ref conflicts);
                                continue;
                            }
                            Check.Equal(":1\r\n", reply, "script");
                        }
                        Interlocked.Increment(ref expected[first]);
                        Interlocked.Increment(ref expected[second]);
                    }
                }, token));
            }
            await Task.WhenAll(tasks).WaitAsync(duration + _Wait, token).ConfigureAwait(false);
            using RespPushClient check = await ConnectAsync(cluster.RespPortA, 0, token).ConfigureAwait(false);
            for (int k = 0; k < keys; k++) Check.Equal(expected[k], await NumberAsync(check, "GET", "k" + k).ConfigureAwait(false), "k" + k + " after " + scripts + " scripts and " + conflicts + " conflicts");
            Console.WriteLine("T-SRAC-02: " + scripts + " scripts, " + conflicts + " answered that they could not run");
            // Most rounds end in a deadlock that PostgreSQL finds after a second.
            Check.True(scripts > 20 && conflicts * 3 <= scripts, conflicts + " of " + scripts + " scripts could not run");
        }

        #endregion

        #region Private-Methods-Databases

        private static async Task DatabasesAsync(CancellationToken token)
        {
            const string move = "redis.call('select', ARGV[1]) redis.call('set', 'bank', redis.call('get', 'bank') - ARGV[3]) redis.call('select', ARGV[2]) redis.call('set', 'bank', redis.call('get', 'bank') + ARGV[3]) return 1";
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            for (int d = 1; d <= 3; d++)
            {
                using RespPushClient own = await ConnectAsync(server.RespPort, d, token).ConfigureAwait(false);
                await OkAsync(own, "SET", "bank", "1000000").ConfigureAwait(false);
            }

            TimeSpan duration = Duration(10);
            Stopwatch clock = Stopwatch.StartNew();
            long moved = 0;
            long added = 0;
            long conflicts = 0;
            long churned = 0;
            List<Task> tasks = new List<Task>();
            for (int w = 0; w < 4; w++)
            {
                int worker = w;
                tasks.Add(Task.Run(async () =>
                {
                    Random random = new Random(worker);
                    using RespPushClient client = await ConnectAsync(server.RespPort, 1 + (worker % 3), token).ConfigureAwait(false);
                    while (clock.Elapsed < duration)
                    {
                        int from = worker % 2 == 0 ? random.Next(1, 3) : random.Next(2, 4);
                        int to = worker % 2 == 0 ? from + 1 : from - 1;
                        string reply = await client.CommandAsync("EVAL", move, "0", from.ToString(CultureInfo.InvariantCulture), to.ToString(CultureInfo.InvariantCulture), random.Next(1, 9).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        if (reply == Conflict) Interlocked.Increment(ref conflicts);
                        else Check.Equal(":1\r\n", reply, "script");
                        Interlocked.Increment(ref moved);
                    }
                }, token));
            }
            for (int d = 1; d <= 3; d++)
            {
                int database = d;
                tasks.Add(Task.Run(async () =>
                {
                    using RespPushClient client = await ConnectAsync(server.RespPort, database, token).ConfigureAwait(false);
                    while (clock.Elapsed < duration)
                    {
                        await OkAsync(client, "MULTI").ConfigureAwait(false);
                        await OkAsync(client, "INCRBY", "bank", "5").ConfigureAwait(false);
                        await OkAsync(client, "SELECT", (1 + (database % 3)).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        await OkAsync(client, "DECRBY", "bank", "4").ConfigureAwait(false);
                        await OkAsync(client, "SELECT", database.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        string done = await client.CommandAsync("EXEC").ConfigureAwait(false);
                        Check.True(done.StartsWith("*4\r\n", StringComparison.Ordinal) && !done.Contains("\r\n-", StringComparison.Ordinal), "EXEC: " + done);
                        Interlocked.Increment(ref added);
                    }
                }, token));
            }
            for (int w = 0; w < 2; w++)
            {
                int worker = w;
                tasks.Add(Task.Run(async () =>
                {
                    for (int i = 0; clock.Elapsed < duration; i++)
                    {
                        // Databases numbered on both sides of the others, and a container without a number.
                        string name = i % 3 == 0 ? "churn" + worker : "resp" + (i % 3 == 1 ? 0 : 10) + (worker == 0 ? String.Empty : "1");
                        using StringContent create = new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json");
                        using HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", create, token).ConfigureAwait(false);
                        Check.Equal(HttpStatusCode.Created, created.StatusCode, "create " + name);
                        using HttpResponseMessage written = await server.Client.PutAsync("/v1.0/containers/" + name + "/object?key=x", new StringContent("v"), token).ConfigureAwait(false);
                        Check.True(written.IsSuccessStatusCode, "write to " + name + ": " + (int)written.StatusCode);
                        using HttpResponseMessage deleted = await server.Client.DeleteAsync("/v1.0/containers/" + name + "?force=true", token).ConfigureAwait(false);
                        Check.Equal(HttpStatusCode.NoContent, deleted.StatusCode, "delete " + name);
                        Interlocked.Increment(ref churned);
                    }
                }, token));
            }
            await Task.WhenAll(tasks).WaitAsync(duration + _Wait, token).ConfigureAwait(false);

            long total = 0;
            for (int d = 1; d <= 3; d++)
            {
                using RespPushClient own = await ConnectAsync(server.RespPort, d, token).ConfigureAwait(false);
                total += await NumberAsync(own, "GET", "bank").ConfigureAwait(false);
            }
            Check.Equal(3000000 + added, total, "the sum after " + moved + " scripts (" + conflicts + " conflicts), " + added + " transactions, and " + churned + " containers");
            Check.True(moved > 3 && added > 3 && churned > 3, "every side made progress: " + moved + ", " + added + ", " + churned);
            Check.True(conflicts * 3 <= moved, conflicts + " of " + moved + " scripts could not run");
        }

        #endregion

        #region Private-Methods-Failures

        private static async Task KilledNodeAsync(CancellationToken token)
        {
            // Two controllers need a storage node of its own.
            await using RestTestServer server = await ServerAsync(false, token, true).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient reader = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient listener = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await OkAsync(client, "SET", "old", "before").ConfigureAwait(false);
            await OkAsync(client, "HSET", "hash", "f", "before").ConfigureAwait(false);
            await OkAsync(listener, "SUBSCRIBE", "channel").ConfigureAwait(false);
            using NodeProcess node = await NodeProcess.StartAsync(server.Settings!, token).ConfigureAwait(false);
            using RespPushClient doomed = await ConnectAsync(node.RespPort, 9, token).ConfigureAwait(false);
            Check.Equal("$6\r\nbefore\r\n", await doomed.CommandAsync("GET", "old").ConfigureAwait(false), "the second node sees the same data");

            await doomed.SendAsync("EVAL", "redis.call('set', 'old', 'after') redis.call('set', 'new', ('x'):rep(100000)) redis.call('hset', 'hash', 'f', 'after') redis.call('rpush', 'list', 'a') redis.call('publish', 'channel', 'never') while true do end", "0").ConfigureAwait(false);
            // The script holds the key once a write from this node has to wait for it.
            await Task.Delay(1500, token).ConfigureAwait(false);
            Check.Equal(RespPushClient.Nothing, await doomed.ReadAsync(TimeSpan.FromMilliseconds(100), token).ConfigureAwait(false), "the script runs");
            await reader.SendAsync("APPEND", "old", "+").ConfigureAwait(false);
            Check.Equal(RespPushClient.Nothing, await reader.ReadAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false), "a write to the script's key waits");
            Stopwatch clock = Stopwatch.StartNew();
            node.Kill();
            Check.Equal(":7\r\n", await reader.ReadAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false), "the write goes on with the old value once the node is dead");
            Check.True(clock.Elapsed < TimeSpan.FromSeconds(20), "the locks were held for " + clock.Elapsed);
            Check.Equal("$7\r\nbefore+\r\n", await client.CommandAsync("GET", "old").ConfigureAwait(false), "the overwritten string");
            Check.Equal("$6\r\nbefore\r\n", await client.CommandAsync("HGET", "hash", "f").ConfigureAwait(false), "the hash");
            Check.Equal(":0\r\n", await client.CommandAsync("EXISTS", "new", "list").ConfigureAwait(false), "the new keys");
            Check.Equal(":1\r\n", await client.CommandAsync("EVAL", "redis.call('set', 'new', 1) return redis.call('rpush', 'list', 'b')", "0").ConfigureAwait(false), "another script uses the same keys");
            Check.Equal(RespPushClient.Nothing, await listener.ReadAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false), "the message");
        }

        private static async Task FailedCommitAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            string root = server.Settings!.Storage.Disk.RootDirectory;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient listener = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient waiter = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await PrepareAsync(client, listener, waiter).ConfigureAwait(false);
            string files = Files(root);

            int commits = 0;
            server.Server.DurableEngine!.BeforeCommitHook = (_, _) =>
            {
                Interlocked.Increment(ref commits);
                throw new IOException("injected");
            };
            string reply = await client.CommandAsync("EVAL", Effects, "0").ConfigureAwait(false);
            server.Server.DurableEngine!.BeforeCommitHook = null;

            Check.True(reply.StartsWith("-ERR", StringComparison.Ordinal), "the script failed: " + reply);
            Check.Equal(1, commits, "an error that is not a conflict is not tried again");
            Check.Equal(RespPushClient.Nothing, await listener.ReadAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false), "events and messages");
            Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), token).ConfigureAwait(false), "the waiting client");
            Check.Equal(files, Files(root), "files under the storage root");
            Check.Equal("$1\r\n1\r\n", await client.CommandAsync("GET", "n").ConfigureAwait(false), "the counter");
            Check.Equal(":0\r\n", await client.CommandAsync("EXISTS", "big", "queue").ConfigureAwait(false), "new keys");
            Check.Equal("$2\r\nok\r\n", await client.CommandAsync("EVAL", Effects, "0").ConfigureAwait(false), "the same script afterwards");
            Check.Equal("*2\r\n$5\r\nqueue\r\n$3\r\njob\r\n", await waiter.ReadAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false), "the waiting client is served by the second run");
        }

        private static async Task RetriedCommitAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            string root = server.Settings!.Storage.Disk.RootDirectory;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient listener = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient waiter = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await PrepareAsync(client, listener, waiter).ConfigureAwait(false);
            int before = Files(root).Split('\n').Length;

            int failed = 0;
            server.Server.DurableEngine!.BeforeCommitHook = (_, _) =>
            {
                if (Interlocked.Exchange(ref failed, 1) == 0) throw new PostgresException("injected", "ERROR", "ERROR", "40P01");
                return Task.CompletedTask;
            };
            Check.Equal("$2\r\nok\r\n", await client.CommandAsync("EVAL", Effects, "0").ConfigureAwait(false), "the script");
            server.Server.DurableEngine!.BeforeCommitHook = null;

            Check.Equal(1, failed, "the first commit failed");
            Check.Equal("$1\r\n2\r\n", await client.CommandAsync("GET", "n").ConfigureAwait(false), "the counter went up once");
            Check.Equal("*2\r\n$5\r\nqueue\r\n$3\r\njob\r\n", await waiter.ReadAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false), "the waiting client");
            List<string> seen = await listener.DrainAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            Check.Equal(1, seen.Count(m => m.Contains("\r\nhello\r\n", StringComparison.Ordinal)), "the message: " + String.Join(" ", seen));
            Check.Equal(1, seen.Count(m => m.Contains("__:incrby\r\n", StringComparison.Ordinal)), "the event of INCR: " + String.Join(" ", seen));
            Check.Equal(1, seen.Count(m => m.Contains("__:rpush\r\n", StringComparison.Ordinal)), "the event of RPUSH: " + String.Join(" ", seen));
            Check.Equal(":0\r\n", await client.CommandAsync("LLEN", "queue").ConfigureAwait(false), "one element was pushed, and the waiting client has it");
            // One new string, and the counter's file in place of the old one at the most.
            Check.True(Files(root).Split('\n').Length <= before + 3, "files under the storage root: " + before + " before, " + Files(root));
        }

        private static async Task HeldBackAsync(CancellationToken token)
        {
            const string loop = "for i = 1, # do redis.pcall(@) end return 'ok'";
            const string large = "string.rep('x', 1048576)";
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            foreach (string call in new string[] { "'echo', " + large, "'get', " + large + ", 'one too many'", "'publish', 'news', string.rep('x', 5000)" })
            foreach (bool multi in new bool[] { false, true })
            {
                string name = call.Split('\'')[1];
                // Between two nodes a message has at most a few thousand bytes.
                int calls = (name == "publish" ? 20000 : 100) * (multi ? 1 : 3);
                string script = loop.Replace("@", call, StringComparison.Ordinal).Replace("#", calls.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                string mark = name + (multi ? " in MULTI" : String.Empty);
                await OkAsync(client, "CONFIG", "RESETSTAT").ConfigureAwait(false);
                string reply = String.Empty;
                long before = GC.GetTotalMemory(true);
                Task run = Task.Run(async () =>
                {
                    if (multi) await OkAsync(client, "MULTI").ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) reply = await client.CommandAsync("EVAL", script, "0").ConfigureAwait(false);
                    if (multi) reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                }, token);
                long peak = 0;
                while (!run.IsCompleted)
                {
                    peak = Math.Max(peak, GC.GetTotalMemory(true) - before);
                    await Task.Delay(5, token).ConfigureAwait(false);
                }
                await run.ConfigureAwait(false);
                Console.WriteLine("T-SRAC-09: " + mark + ": peak of the live heap " + (peak / 1048576) + " MiB, reply " + reply.Replace("\r\n", " ", StringComparison.Ordinal));
                Check.True(peak < 200L * 1024 * 1024, mark + ": the live heap grew by " + (peak / 1048576) + " MiB");
                if (name == "publish" && TestTarget.Current == TestTargetEnum.Durable)
                {
                    // A transaction sends messages after its commit, so they count for the script's memory until then.
                    Check.True(reply.Contains("memory", StringComparison.Ordinal), mark + ", reply " + reply);
                    continue;
                }
                Check.True(reply.Contains("ok", StringComparison.Ordinal), mark + ", reply " + reply);
                string commands = await client.CommandAsync("INFO", "commandstats").ConfigureAwait(false);
                string expected = (name == "get" ? "rejected_calls=" : "calls=") + (calls * 3) + ",";
                Check.True(commands.Split("\r\n").Any(line => line.StartsWith("cmdstat_" + name + ":", StringComparison.Ordinal) && line.Contains(expected, StringComparison.Ordinal)), mark + ", every call counted: " + commands);
            }
        }

        private static async Task WrittenHeapAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.MaxDurationMs = 300000, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            foreach (bool one in new bool[] { false, true })
            foreach (bool multi in new bool[] { false, true })
            {
                // 300 MiB in all.
                string script = "for i = 1, " + (multi ? 100 : 300) + " do redis.pcall('set', " + (one ? "'k'" : "ARGV[1] .. i") + ", string.rep('x', 1048576)) end return 'ok'";
                string mark = (one ? "one key" : "300 keys") + (multi ? " in MULTI" : String.Empty);
                string reply = await PeakAsync(client, mark, script, multi, token).ConfigureAwait(false);
                Check.Equal(one, reply.Contains("ok", StringComparison.Ordinal), mark + ", reply " + reply);
                if (!one) Check.True(reply.Contains("bytes of memory", StringComparison.Ordinal), mark + ", reply " + reply);
                Check.Equal(one ? ":1\r\n" : ":0\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), mark + ", keys");
                await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
            }

            // Each command in a transaction loads the whole set.
            const string vectors = "local v = {} for d = 1, 1000 do v[d] = d end v[1002] = 'NOQUANT' for i = 1, 180 do v[1] = i v[1001] = 'e' .. i redis.call('vadd', 'v', 'VALUES', 1000, unpack(v, 1, 1002)) end return 'ok'";
            Check.Equal("$2\r\nok\r\n", await PeakAsync(client, "a vector set", vectors, false, token).ConfigureAwait(false), "vectors");
            Check.Equal(":180\r\n", await client.CommandAsync("VCARD", "v").ConfigureAwait(false), "elements");
        }

        // The reply of the last script, or of EXEC for three in a transaction.
        private static async Task<string> PeakAsync(RespPushClient client, string mark, string script, bool multi, CancellationToken token)
        {
            string reply = String.Empty;
            long before = GC.GetTotalMemory(true);
            Task run = Task.Run(async () =>
            {
                if (multi) await OkAsync(client, "MULTI").ConfigureAwait(false);
                for (int i = 0; i < (multi ? 3 : 1); i++) reply = await client.CommandAsync("EVAL", script, "0", "k" + i + ":").ConfigureAwait(false);
                if (multi) reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
            }, token);
            long peak = 0;
            while (!run.IsCompleted)
            {
                peak = Math.Max(peak, GC.GetTotalMemory(true) - before);
                await Task.Delay(5, token).ConfigureAwait(false);
            }
            await run.ConfigureAwait(false);
            Console.WriteLine("T-SRAC-10: " + mark + ": peak of the live heap " + (peak / 1048576) + " MiB, reply " + reply.Replace("\r\n", " ", StringComparison.Ordinal));
            Check.True(peak < 120L * 1024 * 1024, mark + ": the live heap grew by " + (peak / 1048576) + " MiB");
            return reply;
        }

        private static async Task WrittenLiveAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            const string big = "local big = string.rep('x', 1048576) ";
            // Each writes 100 MiB and keeps little of it.
            foreach (string step in new string[]
            {
                "call('set', 'a', big) call('del', 'a')",
                "call('set', 'a' .. i, big) call('unlink', 'a' .. i)",
                "call('set', 'a' .. i, big) call('getdel', 'a' .. i)",
                "call('set', 'a' .. i, big) call('pexpire', 'a' .. i, -1)",
                "call('set', 'a' .. i, big, 'px', 100000) call('set', 'a' .. i, 'small')",
                "call('set', 'a' .. i, big) call('flushdb')",
                "call('set', 'a', big) call('rename', 'a', 'b')",
                "call('set', 'a', big) call('copy', 'a', 'b', 'replace')",
                "call('set', 'a' .. i, big) call('lpush', 'l', 'x') call('rename', 'l', 'a' .. i)",
                "call('set', 'a' .. i, big) call('move', 'a' .. i, 8) call('select', 8) call('del', 'a' .. i) call('select', 9)",
                "call('setrange', 'a', 1048576, 'x')",
                "if i == 1 then call('set', 'a', big) end call('append', 'a', 'x')",
                "if i == 1 then call('set', 'a', big) end call('copy', 'a', 'a' .. i)",
                "call('mset', 'a', big, 'b', big)",
                "redis.pcall('mset', 'a', big, string.rep('k', 5000), 'x')"
            })
            {
                string reply = await client.CommandAsync("EVAL", big + "local call = redis.call for i = 1, 100 do " + step + " end return 'ok'", "0").ConfigureAwait(false);
                Check.Equal("$2\r\nok\r\n", reply, step);
                await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
            }

            // A command that fails keeps the value that it replaced, and that value's memory.
            await OkAsync(client, "SET", "before", "x").ConfigureAwait(false);
            string kept = await client.CommandAsync("EVAL", big + "redis.call('set', 'a', big .. 'y') for i = 1, 30 do redis.pcall('mset', 'a', big, string.rep('k', 5000), 'x') end return string.sub(redis.call('get', 'a'), -1)", "0").ConfigureAwait(false);
            Check.Equal("$1\r\ny\r\n", kept, "the value before the command that failed");
            Check.Equal(":1048577\r\n", await client.CommandAsync("STRLEN", "a").ConfigureAwait(false), "its length after the commit");
            await OkAsync(client, "SET", "old", new string('x', 1048576)).ConfigureAwait(false);
            string keys = await client.CommandAsync("DBSIZE").ConfigureAwait(false);

            // Each holds more than the limit, some of it in one small call.
            foreach (string script in new string[]
            {
                "redis.pcall('setrange', 'c', 100000000, 'x')",
                "redis.pcall('setbit', 'c', 800000000, 1)",
                "redis.pcall('bitfield', 'c', 'set', 'u8', 800000000, 1)",
                "for i = 1, 100 do redis.pcall('setrange', 'c' .. i, 1048576, 'x') end",
                "for i = 1, 100 do redis.pcall('copy', 'old', 'c' .. i) end",
                "redis.pcall('set', 'c', string.rep('x', 10000000)) for i = 1, 100 do redis.pcall('append', 'c' .. i, redis.call('get', 'c')) end",
                "for i = 1, 100 do redis.pcall('mset', 'c' .. i, string.rep('x', 1000000), 'd' .. i, 'x') end",
                "local dump = redis.call('dump', 'old') for i = 1, 100 do redis.pcall('restore', 'c' .. i, 0, dump) end"
            })
            foreach (bool multi in new bool[] { false, true })
            {
                if (multi)
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    await OkAsync(client, "SET", "plain", "x").ConfigureAwait(false);
                }
                string reply = await client.CommandAsync("EVAL", script + " return 'ok'", "0").ConfigureAwait(false);
                if (multi) reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                Check.True(reply.Contains("bytes of memory", StringComparison.Ordinal), script + ", reply " + reply.Substring(0, Math.Min(300, reply.Length)));
                Check.Equal(keys, await client.CommandAsync("DBSIZE").ConfigureAwait(false), script + ", keys");
            }

            // The client sent these itself, so a transaction without scripts has no such limit, and beside a script they do not count.
            string large = new string('x', 8 * 1048576);
            await OkAsync(client, "MULTI").ConfigureAwait(false);
            for (int i = 0; i < 10; i++) await OkAsync(client, "SET", "plain" + i, large).ConfigureAwait(false);
            await OkAsync(client, "EVAL", "return redis.call('strlen', 'plain0')", "0").ConfigureAwait(false);
            string plain = await client.CommandAsync("EXEC").ConfigureAwait(false);
            Check.True(plain.EndsWith(":8388608\r\n", StringComparison.Ordinal), "plain commands beside a script: " + plain);

            // A container that keeps versions needs each old value. Suspended, it needs only the last.
            await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"versions\"}", Encoding.UTF8, "application/json"), token).ConfigureAwait(false);
            await OkAsync(client, "PEPPERX.SELECT", "versions").ConfigureAwait(false);
            foreach (string state in new string[] { "Enabled", "Suspended" })
            {
                using HttpResponseMessage set = await server.Client.PutAsync("/v1.0/containers/versions/versioning", new StringContent("{\"State\":\"" + state + "\"}", Encoding.UTF8, "application/json"), token).ConfigureAwait(false);
                Check.True(set.IsSuccessStatusCode, "versioning: " + set.StatusCode);
                foreach (string step in new string[] { "call('set', 'a', big)", "call('set', 'a', big) call('del', 'a')" })
                {
                    string reply = await client.CommandAsync("EVAL", big + "local call = redis.call for i = 1, 100 do " + step + " end return 'ok'", "0").ConfigureAwait(false);
                    Check.True(reply.Contains(state == "Enabled" ? "bytes of memory" : "ok", StringComparison.Ordinal), state + ", " + step + ", reply " + reply);
                }
            }

            // No large value at all: what a command leaves for the time after the commit has the long name of its key.
            await using RestTestServer small = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.MaxMemoryBytes = 2L * 1024 * 1024, token).ConfigureAwait(false);
            using RespPushClient writer = await ConnectAsync(small.RespPort, 9, token).ConfigureAwait(false);
            foreach (string step in new string[] { "'set', k .. i, 'v'", "'hset', k, 'f', i", "'pexpire', 'd' .. i, 100000", "'rename', 'd' .. i, 'e' .. i" })
            {
                for (int i = 0; i < 6; i++) await OkAsync(writer, "EVAL", "for i = 1, 500 do redis.call('set', 'd' .. " + (i * 500) + " + i, 'v') end", "0").ConfigureAwait(false);
                string reply = await writer.CommandAsync("EVAL", "local k = string.rep(string.rep('k', 199) .. '/', 4) .. string.rep('k', 200) for i = 1, 3000 do redis.pcall(" + step + ") end return 'ok'", "0").ConfigureAwait(false);
                Check.True(reply.Contains("bytes of memory", StringComparison.Ordinal), step + ", reply " + reply);
                Check.Equal(":3000\r\n", await writer.CommandAsync("DBSIZE").ConfigureAwait(false), step + ", keys");
            }
        }

        private static async Task WrittenReturnedAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings =>
            {
                settings.Resp.Scripting.MaxDurationMs = 5000;
                settings.Resp.Scripting.BusyReplyThresholdMs = 100;
            }, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            const string write = "for i = 1, 40 do redis.call('set', 'k' .. i, string.rep('x', 1048576)) end ";
            Check.Equal(0L, await ReservedAsync(other).ConfigureAwait(false), "before");
            foreach (string end in new string[] { "commit", "error", "memory", "conflict", "failed commit", "time", "kill", "client" })
            foreach (bool multi in new bool[] { false, true })
            {
                string mark = end + (multi ? " in MULTI" : String.Empty);
                string script = write + "return 'ok'";
                if (end == "error") script = write + "error('no')";
                if (end == "memory") script = write + write.Replace("'k'", "'l'", StringComparison.Ordinal);
                if (end == "time" || end == "kill" || end == "client") script = write + "while true do end";
                int commits = 0;
                long atCommit = 0;
                server.Server.DurableEngine!.BeforeCommitHook = async (_, _) =>
                {
                    atCommit = Math.Max(atCommit, await ReservedAsync(other).ConfigureAwait(false));
                    commits++;
                    if (end == "conflict" && commits < 3) throw new PostgresException("injected", "ERROR", "ERROR", "40P01");
                    if (end == "failed commit") throw new IOException("injected");
                };
                RespPushClient own = end == "client" ? await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false) : client;
                if (multi)
                {
                    await OkAsync(own, "MULTI").ConfigureAwait(false);
                    await OkAsync(own, "EVAL", "return redis.call('set', 'first', string.rep('x', 1048576))", "0").ConfigureAwait(false);
                    await OkAsync(own, "EVAL", script, "0").ConfigureAwait(false);
                    await OkAsync(own, "EVAL", "return 'last'", "0").ConfigureAwait(false);
                    await own.SendAsync("EXEC").ConfigureAwait(false);
                }
                else
                {
                    await own.SendAsync("EVAL", script, "0").ConfigureAwait(false);
                }
                if (end == "kill" || end == "client")
                {
                    for (int i = 0; i < 200 && await ReservedAsync(other).ConfigureAwait(false) < 40L * 1024 * 1024; i++) await Task.Delay(20, token).ConfigureAwait(false);
                    Check.True(await ReservedAsync(other).ConfigureAwait(false) >= 40L * 1024 * 1024, mark + ": the values count while the script runs");
                    if (end == "client") own.Dispose();
                    string killed = end == "kill" ? "-" : String.Empty;
                    for (int i = 0; i < 100 && killed.StartsWith('-'); i++)
                    {
                        await Task.Delay(20, token).ConfigureAwait(false);
                        killed = await other.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false);
                    }
                    Check.False(killed.StartsWith('-'), mark + ": " + killed);
                }
                if (end != "client")
                {
                    string reply = await own.ReadAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
                    server.Server.DurableEngine!.BeforeCommitHook = null;
                    bool stands = end == "commit" || end == "error" || end == "conflict";
                    Check.Equal(stands ? ":40\r\n" : ":0\r\n", await client.CommandAsync("EVAL", "local n = 0 for i = 1, 40 do n = n + redis.call('exists', 'k' .. i) end return n", "0").ConfigureAwait(false), mark + ", reply " + reply);
                    if (commits > 0) Check.True(atCommit >= 40L * 1024 * 1024, mark + ": " + atCommit + " bytes reserved at the commit");
                }
                long left = -1;
                for (int i = 0; i < 250 && left != 0; i++)
                {
                    if (i > 0) await Task.Delay(20, token).ConfigureAwait(false);
                    left = await ReservedAsync(other).ConfigureAwait(false);
                }
                server.Server.DurableEngine!.BeforeCommitHook = null;
                Check.Equal(0L, left, mark + ": bytes still reserved");
                await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
            }
        }

        private static async Task CloseFailureAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient listener = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await OkAsync(client, "CONFIG", "SET", "notify-keyspace-events", "EA").ConfigureAwait(false);
            await OkAsync(listener, "PSUBSCRIBE", "__keyevent*").ConfigureAwait(false);
            server.Server.DurableEngine!.BeforeCommitHook = (connection, _) =>
            {
                connection.StateChange += (_, change) =>
                {
                    if (change.CurrentState == ConnectionState.Closed) throw new IOException("injected");
                };
                return Task.CompletedTask;
            };
            Check.Equal("$2\r\nok\r\n", await client.CommandAsync("EVAL", "redis.call('set', 'a', string.rep('x', 1048576)) return 'ok'", "0").ConfigureAwait(false), "a script");
            await OkAsync(client, "MULTI").ConfigureAwait(false);
            await OkAsync(client, "EVAL", "return redis.call('set', 'b', string.rep('x', 1048576))", "0").ConfigureAwait(false);
            Check.Equal("*1\r\n+OK\r\n", await client.CommandAsync("EXEC").ConfigureAwait(false), "MULTI");
            Check.Equal("+OK\r\n", await client.CommandAsync("SET", "c", "x").ConfigureAwait(false), "a plain command");
            // Several at once on one key share a transaction.
            List<Task<string>> counts = new List<Task<string>>();
            List<RespPushClient> clients = new List<RespPushClient>();
            for (int i = 0; i < 20; i++) clients.Add(await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false));
            for (int round = 0; round < 5; round++)
            {
                foreach (RespPushClient each in clients) counts.Add(each.CommandAsync("INCR", "n"));
                await Task.WhenAll(counts).ConfigureAwait(false);
            }
            foreach (RespPushClient each in clients) each.Dispose();
            server.Server.DurableEngine!.BeforeCommitHook = null;
            Check.Equal("$3\r\n100\r\n", await client.CommandAsync("GET", "n").ConfigureAwait(false), "each INCR counts once");
            foreach (string key in new string[] { "a", "b", "c" })
            {
                string message;
                do message = await listener.ReadAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                while (!message.Contains(":set\r\n", StringComparison.Ordinal));
                Check.True(message.EndsWith("\r\n" + key + "\r\n", StringComparison.Ordinal), key + ", event " + message);
            }
            Check.Equal(0L, await ReservedAsync(client).ConfigureAwait(false), "bytes still reserved");
        }

        // Rows as of strings. Their files are missing, which is no obstacle to deleting them.
        private static async Task SeedAsync(RestTestServer server, int rows, CancellationToken token)
        {
            await using NpgsqlCommand find = server.Server.DurableEngine!.Pg.DataSource.CreateCommand("SELECT container_id FROM extents WHERE state = 'Active' LIMIT 1;");
            string id = (string)(await find.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            await using NpgsqlCommand cmd = server.Server.DurableEngine!.Pg.DataSource.CreateCommand(
                "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) " +
                "SELECT @cid || '_' || g, @cid, convert_to('seeded:' || g, 'UTF8'), 'Active', 10, '', 'Distributed', @cid || '/00/00/' || @cid || '_' || g || '.ext' FROM generate_series(1, @rows) g;" +
                "UPDATE containers SET object_count = object_count + @rows, total_bytes = total_bytes + 10 * @rows WHERE id = @cid;");
            cmd.CommandTimeout = 0;
            cmd.Parameters.AddWithValue("cid", id);
            cmd.Parameters.AddWithValue("rows", rows);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static async Task<long> DeletingAsync(RestTestServer server, CancellationToken token)
        {
            await using NpgsqlCommand cmd = server.Server.DurableEngine!.Pg.DataSource.CreateCommand("SELECT count(*) FROM extents WHERE state = 'Deleting';");
            return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
        }

        private static async Task FlushManyAsync(CancellationToken token)
        {
            int rows = Int32.TryParse(Environment.GetEnvironmentVariable("FLUSH_TEST_KEYS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int configured) ? configured : 50000;
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            List<string> events = new List<string>();
            int flushed = 0;
            server.Server.Events!.AddObserver(evt =>
            {
                lock (events)
                {
                    if (evt.Command == "flushdb" && evt.EventType == ObjectEventTypeEnum.Deleted) flushed++;
                    if (events.Count == 0 || events[events.Count - 1] != evt.Command) events.Add(evt.Command ?? String.Empty);
                }
            });
            foreach (string flush in new string[] { "FLUSHDB", "FLUSHALL" })
            foreach (string way in new string[] { "EVAL", "MULTI", "plain" })
            {
                string mark = flush + " " + way;
                await OkAsync(client, "SET", "real", "x").ConfigureAwait(false);
                await client.CommandAsync("HSET", "hash", "f", "v").ConfigureAwait(false);
                await SeedAsync(server, rows, token).ConfigureAwait(false);
                lock (events)
                {
                    events.Clear();
                    flushed = 0;
                }
                GC.Collect();
                long start = Stopwatch.GetTimestamp();
                string reply;
                if (way == "plain")
                {
                    reply = await client.CommandAsync(flush).ConfigureAwait(false);
                }
                else if (way == "EVAL")
                {
                    reply = await client.CommandAsync("EVAL", "redis.call('rpush', 'first', 1) redis.call('set', 'own', 'x') redis.call('" + flush + "') redis.call('hset', 'last', 'a', 1) return redis.call('dbsize')", "0").ConfigureAwait(false);
                }
                else
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    await OkAsync(client, "RPUSH", "first", "1").ConfigureAwait(false);
                    await OkAsync(client, "SET", "own", "x").ConfigureAwait(false);
                    await OkAsync(client, flush).ConfigureAwait(false);
                    await OkAsync(client, "HSET", "last", "a", "1").ConfigureAwait(false);
                    await OkAsync(client, "DBSIZE").ConfigureAwait(false);
                    reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                }
                TimeSpan took = Stopwatch.GetElapsedTime(start);
                string expected = way == "plain" ? "+OK\r\n" : way == "EVAL" ? ":1\r\n" : "*5\r\n:1\r\n+OK\r\n+OK\r\n:1\r\n:1\r\n";
                Check.Equal(expected, reply, mark);
                Check.Equal(way == "plain" ? ":0\r\n" : ":1\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), mark + ", keys");
                lock (events)
                {
                    // The reply comes after the events.
                    Check.Equal(rows + (way == "plain" ? 2 : 4), flushed, mark + ", events");
                    Check.Equal(way == "plain" ? "flushdb" : "rpush,set,flushdb,hset", String.Join(",", events), mark + ", order of events");
                }
                Console.WriteLine("T-SRAC-14: " + mark + " of " + rows + " keys: reply after " + took.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms, then " + await DeletingAsync(server, token).ConfigureAwait(false) + " rows left to destroy");
                long left = -1;
                while (left != 0 && Stopwatch.GetElapsedTime(start) < TimeSpan.FromMinutes(20))
                {
                    if (left > 0) await Task.Delay(100, token).ConfigureAwait(false);
                    left = await DeletingAsync(server, token).ConfigureAwait(false);
                }
                Check.Equal(0L, left, mark + ", rows left");
                Console.WriteLine("T-SRAC-14: " + mark + ": all destroyed after " + Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms");
                await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
                await OkAsync(client, "CONFIG", "RESETSTAT").ConfigureAwait(false);
            }
        }

        private static string[] VectorCommand(string key, string element, int seed, int dimensions)
        {
            List<string> command = new List<string> { "VADD", key, "VALUES", dimensions.ToString(CultureInfo.InvariantCulture) };
            Random random = new Random(seed);
            for (int d = 0; d < dimensions; d++) command.Add((random.NextDouble() - 0.5).ToString("F3", CultureInfo.InvariantCulture));
            command.Add(element);
            command.Add("NOQUANT");
            return command.ToArray();
        }

        // The graph that other callers get must hold what the rows hold.
        private static async Task GraphMatchesAsync(PostgresqlDataTypeEngine engine, string key, bool isCached, string mark, CancellationToken token)
        {
            await using NpgsqlCommand find = engine.Pg.DataSource.CreateCommand("SELECT id, version FROM extents WHERE state = 'Active' AND object_key = convert_to(@key, 'UTF8');");
            find.Parameters.AddWithValue("key", key);
            string id;
            long version;
            await using (NpgsqlDataReader reader = await find.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                Check.True(await reader.ReadAsync(token).ConfigureAwait(false), mark + ": the key exists");
                id = reader.GetString(0);
                version = reader.GetInt64(1);
            }
            bool found = engine.VectorGraphs.TryGet(id, version, out VectorSet? set);
            Check.Equal(isCached, found, mark + ": the graph of the committed version is there");
            if (set == null) return;
            await using NpgsqlConnection connection = await engine.Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false);
            List<VectorSetElementRow> rows = await engine.Pg.VectorSets.ReadElementsAsync(connection, tx, id, false, token).ConfigureAwait(false);
            Check.Equal((long)rows.Count, set.Count, mark + ": elements");
            foreach (VectorSetElementRow row in rows)
            {
                Check.True(set.TryGet(row.Element, out HnswNode? node) && node != null, mark + ": an element is in the graph");
                VectorSetElementRow own = VectorSetRowCodec.ToElementRow(node!);
                Check.True(own.Vector.AsSpan().SequenceEqual(row.Vector) && (own.Attributes ?? Array.Empty<byte>()).AsSpan().SequenceEqual(row.Attributes ?? Array.Empty<byte>()), mark + ": an element is the same in the graph");
            }
        }

        private static async Task VectorGraphsAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            PostgresqlDataTypeEngine engine = server.Server.DurableEngine!;
            engine.VectorExactScanThreshold = 0;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);

            // Many commands on one large set in MULTI.
            for (int from = 0; from < 200; from += 100)
            {
                await OkAsync(client, "MULTI").ConfigureAwait(false);
                for (int i = from; i < from + 100; i++) await OkAsync(client, VectorCommand("large", "e" + i, i, 1000)).ConfigureAwait(false);
                await client.CommandAsync("EXEC").ConfigureAwait(false);
            }
            long live = 0;
            engine.BeforeCommitHook = (_, _) =>
            {
                live = LiveBytes();
                return Task.CompletedTask;
            };
            long before = LiveBytes();
            await OkAsync(client, "MULTI").ConfigureAwait(false);
            for (int i = 0; i < 150; i++) await OkAsync(client, VectorCommand("large", "e" + i, i + 1000, 1000)).ConfigureAwait(false);
            string replaced = await client.CommandAsync("EXEC").ConfigureAwait(false);
            engine.BeforeCommitHook = null;
            Check.True(replaced.StartsWith("*150\r\n:0\r\n", StringComparison.Ordinal), "reply " + replaced.Substring(0, Math.Min(100, replaced.Length)));
            Console.WriteLine("T-SRAC-16: 150 VADD on 200 elements in MULTI: the live heap grew by " + ((live - before) / 1048576) + " MiB");
            Check.True(live - before < 40L * 1024 * 1024, "the live heap grew by " + ((live - before) / 1048576) + " MiB");
            await GraphMatchesAsync(engine, "large", true, "after MULTI", token).ConfigureAwait(false);

            // What fails inside a transaction takes nothing with it, and what a transaction did not commit is not shared.
            string add = "local function add(e, x) redis.call('vadd', 'v', 'VALUES', 3, x, 1, 2, e, 'NOQUANT') end ";
            string fail = "redis.pcall('vadd', 'v', 'VALUES', 2, 1, 2, 'bad') redis.pcall('set', 'other', string.rep('x', 10), 'nonsense') ";
            foreach (string script in new string[]
            {
                add + "for i = 1, 50 do add('a' .. i, i) end",
                add + "add('b1', 5) " + fail + " redis.call('vrem', 'v', 'a1') redis.call('vsetattr', 'v', 'a2', '{\"x\":1}') return redis.call('vsim', 'v', 'ELE', 'a2')",
                add + fail + "add('a3', 77) redis.call('expire', 'v', 1000) add('a4', 78)",
                "redis.call('vrem', 'v', 'a5') redis.call('vsim', 'v', 'ELE', 'a6') redis.call('vrem', 'v', 'missing') " + fail,
                add + "redis.call('rename', 'v', 'w') add('n', 1) redis.call('del', 'v') redis.call('rename', 'w', 'v') add('a7', 79)",
                add + "redis.call('del', 'v') for i = 1, 5 do add('c' .. i, i) end"
            })
            foreach (bool multi in new bool[] { false, true })
            {
                if (multi)
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    await OkAsync(client, "VADD", "v", "VALUES", "3", "1", "2", "3", "plain", "NOQUANT").ConfigureAwait(false);
                    await OkAsync(client, "EVAL", script, "0").ConfigureAwait(false);
                    await OkAsync(client, "VADD", "v", "VALUES", "2", "1", "2", "wrong").ConfigureAwait(false);
                    await OkAsync(client, "VSETATTR", "v", "plain", "{\"y\":2}").ConfigureAwait(false);
                    await OkAsync(client, "VSIM", "v", "VALUES", "3", "1", "2", "3").ConfigureAwait(false);
                }
                string reply = await client.CommandAsync(multi ? new string[] { "EXEC" } : new string[] { "EVAL", script, "0" }).ConfigureAwait(false);
                Check.False(reply.StartsWith('-') || reply.Contains("user_script", StringComparison.Ordinal), script + ", reply " + reply);
                await GraphMatchesAsync(engine, "v", true, script + (multi ? " in MULTI" : String.Empty), token).ConfigureAwait(false);
                // It stops, so nothing of it stays.
                string stopped = await client.CommandAsync("EVAL", add + "add('lost', 1) redis.call('vrem', 'v', 'a9') redis.pcall('setrange', 'x', 100000000, 'x')", "0").ConfigureAwait(false);
                Check.True(stopped.StartsWith('-'), "stopped: " + stopped);
                Check.Equal(":0\r\n", await client.CommandAsync("VISMEMBER", "v", "lost").ConfigureAwait(false), "an element of a stopped script");
                await client.CommandAsync("VSIM", "v", "VALUES", "3", "1", "2", "3").ConfigureAwait(false);
                await GraphMatchesAsync(engine, "v", true, script + (multi ? " in MULTI" : String.Empty) + ", read after a stopped script", token).ConfigureAwait(false);
            }

            // A graph that does not fit is no reason to stop a script.
            string full = await client.CommandAsync("EVAL", "local t = {} for i = 1, 20 do redis.call('vsim', 'large', 'ELE', 'e1') t[i] = string.rep('x', 1048576) .. i end return #t", "0").ConfigureAwait(false);
            Check.Equal(":20\r\n", full, "a script that needs its memory for itself");

            // A script writes, and the first read finds the graph. Without one, all readers wait for the same rebuild.
            long rebuilds = engine.VectorRebuildCount;
            await client.CommandAsync("EVAL", "return redis.call('vrem', 'large', 'e5')", "0").ConfigureAwait(false);
            await client.CommandAsync("VSIM", "large", "ELE", "e1").ConfigureAwait(false);
            Check.Equal(rebuilds, engine.VectorRebuildCount, "rebuilds after a scripted write");
            List<RespPushClient> readers = new List<RespPushClient>();
            for (int i = 0; i < 16; i++) readers.Add(await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false));
            for (int round = 0; round < 5; round++)
            {
                engine.VectorGraphs.Clear();
                rebuilds = engine.VectorRebuildCount;
                string[] answers = await Task.WhenAll(readers.Select(r => r.CommandAsync("VSIM", "large", "ELE", "e1"))).ConfigureAwait(false);
                Check.True(answers.All(a => a == answers[0] && a.StartsWith('*')), "the same answer for all: " + answers[0]);
                Check.Equal(rebuilds + 1, engine.VectorRebuildCount, "rebuilds for 16 readers");
            }
            foreach (RespPushClient reader in readers) reader.Dispose();
        }

        private static async Task GraphsOfOthersAsync(CancellationToken token)
        {
            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, token).ConfigureAwait(false);
            PostgresqlDataTypeEngine[] engines = new PostgresqlDataTypeEngine[] { cluster.NodeA.DurableEngine!, cluster.NodeB.DurableEngine! };
            foreach (PostgresqlDataTypeEngine each in engines) each.VectorExactScanThreshold = 0;
            PostgresqlDataTypeEngine engine = engines[0];
            using RespPushClient client = await ConnectAsync(cluster.RespPortA, 9, token).ConfigureAwait(false);
            for (int i = 0; i < 20; i++) await client.CommandAsync(VectorCommand("v", "e" + i, i, 4)).ConfigureAwait(false);

            // A transaction has read the graph and commits. Before it gets on, another command takes the graph, changes it, and fails.
            Extent row = new Extent { Id = "shared", Version = 7, ValueType = ValueTypeEnum.VectorSet };
            foreach (bool undone in new bool[] { false, true })
            {
                VectorSet graph = new VectorSet(2, VectorQuantizationEnum.NoQuant, 16);
                graph.Upsert(new float[] { 1, 2 }, new byte[] { 1 }, null, 200);
                engine.VectorGraphs.Put(row.Id, row.Version, graph);
                TransactionVectorGraphs reader = new PostgresqlEngineSession(engine, null!, null!, true).VectorGraphs;
                Check.True(ReferenceEquals(graph, reader.Find(row, false)), "the shared graph");
                reader.EndCommand(false);
                if (undone)
                {
                    // It wanted to write, and did not.
                    Check.True(ReferenceEquals(graph, reader.Find(row, true)), "the shared graph, to write");
                    Check.False(engine.VectorGraphs.TryGet(row.Id, row.Version, out VectorSet? _), "nobody finds a graph that may change");
                    reader.Unchanged(row);
                    reader.EndCommand(false);
                    reader.Publish();
                    Check.True(engine.VectorGraphs.TryGet(row.Id, row.Version, out VectorSet? _), "a graph that did not change is shared again");
                    continue;
                }
                engine.VectorGraphs.Remove(row.Id);
                graph.Upsert(new float[] { 3, 4 }, new byte[] { 2 }, null, 200);
                reader.Publish();
                Check.False(engine.VectorGraphs.TryGet(row.Id, row.Version, out VectorSet? _), "a graph of somebody else is shared");
            }

            // The first of the readers that wait for a rebuild gives up. The others still need only one.
            List<RespPushClient> clients = new List<RespPushClient>();
            for (int i = 0; i < 8; i++) clients.Add(await ConnectAsync(i % 2 == 0 ? cluster.RespPortA : cluster.RespPortB, 9, token).ConfigureAwait(false));
            DataTypeContainer container = new DataTypeContainer(await ContainerIdAsync(engine, "v", token).ConfigureAwait(false), "db9");
            DataTypeContext context = new DataTypeContext(container);
            VectorSimilarityRequest near = new VectorSimilarityRequest { Key = "v", Element = Encoding.UTF8.GetBytes("e1") };
            int cancelled = 0;
            for (int round = 0; round < 60; round++)
            {
                engine.VectorGraphs.Clear();
                long rebuilds = engine.VectorRebuildCount;
                using CancellationTokenSource first = new CancellationTokenSource();
                Task<VectorSimilarityResult> leaving = engine.VectorSimilarityAsync(context, near, first.Token);
                List<Task<VectorSimilarityResult>> staying = new List<Task<VectorSimilarityResult>>();
                for (int i = 0; i < 12; i++) staying.Add(engine.VectorSimilarityAsync(context, near, token));
                SpinWait.SpinUntil(() => engine.VectorRebuildCount > rebuilds, 1000);
                first.Cancel();
                try
                {
                    await leaving.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    cancelled++;
                }
                foreach (Task<VectorSimilarityResult> each in staying) Check.Equal(10, (await each.ConfigureAwait(false)).Items.Count, "answers");
                Check.True(engine.VectorRebuildCount - rebuilds <= 2, "rebuilds after the first gave up: " + (engine.VectorRebuildCount - rebuilds));
            }
            Console.WriteLine("T-SRAC-18: the first reader gave up in " + cancelled + " of 60 rounds");

            // Both nodes read, write, and fail.
            string add = "redis.call('vadd', 'v', 'VALUES', 4, ARGV[1], 1, 2, 3, ARGV[2], 'NOQUANT') ";
            DateTime end = DateTime.UtcNow.AddSeconds(8);
            await Task.WhenAll(clients.Select((each, n) => Task.Run(async () =>
            {
                Random random = new Random(n);
                while (DateTime.UtcNow < end)
                {
                    string element = "e" + random.Next(30);
                    string number = random.Next(100).ToString(CultureInfo.InvariantCulture);
                    switch (random.Next(6))
                    {
                        case 0: await each.CommandAsync("EVAL", "redis.call('vsim', 'v', 'ELE', 'e1') return redis.call('incr', 'n')", "0").ConfigureAwait(false); break;
                        case 1: await each.CommandAsync("EVAL", add + "redis.call('setrange', 'big', 100000000, 'x')", "0", number, "ghost" + n).ConfigureAwait(false); break;
                        case 2: await each.CommandAsync("EVAL", add, "0", number, element).ConfigureAwait(false); break;
                        case 3: await each.CommandAsync(VectorCommand("v", element, random.Next(), 4)).ConfigureAwait(false); break;
                        case 4: if (element != "e1") await each.CommandAsync("VREM", "v", element).ConfigureAwait(false); break;
                        default:
                            string found = await each.CommandAsync("VSIM", "v", "VALUES", "4", "1", "2", "3", "4", "COUNT", "50").ConfigureAwait(false);
                            Check.False(found.Contains("ghost", StringComparison.Ordinal), "an element that was never written: " + found);
                            break;
                    }
                }
            }, token))).ConfigureAwait(false);
            foreach (PostgresqlDataTypeEngine each in engines)
            {
                using RespPushClient last = await ConnectAsync(each == engine ? cluster.RespPortA : cluster.RespPortB, 9, token).ConfigureAwait(false);
                await last.CommandAsync("VSIM", "v", "VALUES", "4", "1", "2", "3", "4").ConfigureAwait(false);
                await GraphMatchesAsync(each, "v", true, "both nodes", token).ConfigureAwait(false);
            }
            foreach (RespPushClient each in clients) each.Dispose();
        }

        private static async Task<string> ContainerIdAsync(PostgresqlDataTypeEngine engine, string key, CancellationToken token)
        {
            await using NpgsqlCommand find = engine.Pg.DataSource.CreateCommand("SELECT container_id FROM extents WHERE state = 'Active' AND object_key = convert_to(@key, 'UTF8');");
            find.Parameters.AddWithValue("key", key);
            return (string)(await find.ExecuteScalarAsync(token).ConfigureAwait(false))!;
        }

        private static async Task EarlyFilesAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            PostgresqlDataTypeEngine engine = server.Server.DurableEngine!;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            string root = server.Settings!.Storage.Disk.RootDirectory;
            await OkAsync(client, "SET", "before", "x").ConfigureAwait(false);
            await client.CommandAsync("SETRANGE", "committed", "1048575", "c").ConfigureAwait(false);
            int files = TestStorage.FilesOf(root).Length;
            foreach (string[] command in new string[][]
            {
                new string[] { "SETRANGE", "k#", "1048576", "x" },
                new string[] { "SETBIT", "k#", "8388608", "1" },
                new string[] { "BITFIELD", "k#", "SET", "u8", "8388608", "1" },
                new string[] { "COPY", "committed", "k#" },
                new string[] { "SETRANGE", "one", "1048576", "x" },
                new string[] { "APPEND", "committed", "x" }
            })
            {
                string mark = String.Join(" ", command);
                long live = 0;
                long before = LiveBytes();
                engine.BeforeCommitHook = (_, _) =>
                {
                    live = LiveBytes();
                    throw new IOException("injected");
                };
                for (int round = 0; round < 2; round++)
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    for (int i = 0; i < 300; i++) await OkAsync(client, command.Select(a => a.Replace("#", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)).ToArray()).ConfigureAwait(false);
                    string reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                    Check.Equal(round == 0, reply.StartsWith('-'), mark + ", reply " + reply.Substring(0, Math.Min(200, reply.Length)));
                    engine.BeforeCommitHook = null;
                    if (round == 1) continue;
                    Check.Equal(":2\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), mark + ", keys after the undo");
                    Check.Equal(files, TestStorage.FilesOf(root).Length, mark + ", files after the undo");
                }
                Console.WriteLine("T-SRAC-17: 300 x " + mark + ": the live heap grew by " + ((live - before) / 1048576) + " MiB");
                Check.True(live - before < 120L * 1024 * 1024, mark + ": the live heap grew by " + ((live - before) / 1048576) + " MiB");
                string first = command[1].Replace("#", "0", StringComparison.Ordinal);
                string length = command[0] == "COPY" ? ":1048576\r\n" : command[0] == "APPEND" ? ":1048876\r\n" : ":1048577\r\n";
                Check.Equal(length, await client.CommandAsync("STRLEN", command[0] == "COPY" ? "k0" : first).ConfigureAwait(false), mark + ", length");
                await client.CommandAsync("EVAL", "for i = 0, 299 do redis.call('del', 'k' .. i) end redis.call('del', 'one')", "0").ConfigureAwait(false);
                for (int i = 0; i < 400 && TestStorage.FilesOf(root).Length != files; i++) await Task.Delay(50, token).ConfigureAwait(false);
                Check.Equal(files, TestStorage.FilesOf(root).Length, mark + ", files at the end");
            }

            // Values that are in their files already are still there for later commands.
            await client.CommandAsync("DEL", "committed").ConfigureAwait(false);
            List<string[]> batch = new List<string[]>();
            for (int i = 0; i < 100; i++) batch.Add(new string[] { "SETRANGE", "k" + i, "1048576", "v" + i });
            batch.Add(new string[] { "GETRANGE", "k1", "1048575", "-1" });
            batch.Add(new string[] { "APPEND", "k2", "end" });
            batch.Add(new string[] { "GETRANGE", "k2", "1048576", "-1" });
            batch.Add(new string[] { "RENAME", "k3", "r3" });
            batch.Add(new string[] { "COPY", "k4", "c4" });
            batch.Add(new string[] { "EXPIRE", "k5", "1000" });
            batch.Add(new string[] { "DEL", "k6" });
            batch.Add(new string[] { "SETRANGE", "k7", "0", "ab" });
            batch.Add(new string[] { "SET", "k8", "short" });
            batch.Add(new string[] { "INCR", "k9" });
            batch.Add(new string[] { "EVAL", "return redis.call('getrange', 'k10', 1048576, -1) .. redis.call('append', 'k11', 'end')", "0" });
            await OkAsync(client, "MULTI").ConfigureAwait(false);
            foreach (string[] command in batch) await OkAsync(client, command).ConfigureAwait(false);
            string all = await client.CommandAsync("EXEC").ConfigureAwait(false);
            Check.True(all.StartsWith('*'), "EXEC: " + all.Substring(0, Math.Min(300, all.Length)));
            string tail = all.Substring(all.LastIndexOf(":1048579\r\n$3", StringComparison.Ordinal));
            Check.Equal(":1048579\r\n$3\r\n\0v1\r\n:1048581\r\n$5\r\nv2end\r\n+OK\r\n:1\r\n:1\r\n:1\r\n:1048578\r\n+OK\r\n-ERR value is not an integer or out of range\r\n$10\r\nv101048582\r\n", tail, "replies");
            foreach (string[] expected in new string[][]
            {
                new string[] { "k1", "v1" }, new string[] { "k2", "v2end" }, new string[] { "r3", "v3" }, new string[] { "k4", "v4" }, new string[] { "c4", "v4" },
                new string[] { "k5", "v5" }, new string[] { "k7", "v7" }, new string[] { "k9", "v9" }, new string[] { "k11", "v11end" }, new string[] { "k99", "v99" }
            })
            {
                Check.Equal("$" + expected[1].Length + "\r\n" + expected[1] + "\r\n", await client.CommandAsync("GETRANGE", expected[0], "1048576", "-1").ConfigureAwait(false), expected[0]);
            }
            Check.Equal("$2\r\nab\r\n", await client.CommandAsync("GETRANGE", "k7", "0", "1").ConfigureAwait(false), "k7, start");
            Check.Equal("$5\r\nshort\r\n", await client.CommandAsync("GET", "k8").ConfigureAwait(false), "k8");
            Check.Equal("*2\r\n:0\r\n:0\r\n", await client.CommandAsync("EVAL", "return {redis.call('exists', 'k3'), redis.call('exists', 'k6')}", "0").ConfigureAwait(false), "k3 and k6");
            Check.Equal(":101\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), "keys");
            Check.Equal(101, TestStorage.FilesOf(root).Length, "files");
        }

        private static long LiveBytes()
        {
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            GCMemoryInfo info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            return info.HeapSizeBytes - info.FragmentedBytes;
        }

        private static async Task FreeAtCommitAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.MaxConcurrent = 1, token).ConfigureAwait(false);
            server.Server.DurableEngine!.ScriptSlots.Limit = 1;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            foreach (bool multi in new bool[] { false, true })
            {
                string mark = multi ? "MULTI" : "a script";
                await OkAsync(client, "EVAL", "for i = 1, 1000 do redis.call('set', 'k' .. i, 'x') redis.call('hset', 'h' .. i, 'f', 'v') end", "0").ConfigureAwait(false);
                // Holds up what follows the commit.
                using ManualResetEventSlim gate = new ManualResetEventSlim(false);
                using SemaphoreSlim reached = new SemaphoreSlim(0);
                Action<ObjectEvent> observer = evt =>
                {
                    if (evt.Key != "stop") return;
                    reached.Release();
                    gate.Wait(TimeSpan.FromSeconds(30));
                };
                server.Server.Events!.AddObserver(observer);
                string script = "redis.call('set', 'stop', string.rep('x', 1048576)) for i = 1, 1000 do redis.call('del', 'k' .. i, 'h' .. i) end return 'ok'";
                if (multi)
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    await OkAsync(client, "EVAL", script, "0").ConfigureAwait(false);
                    await client.SendAsync("EXEC").ConfigureAwait(false);
                }
                else
                {
                    await client.SendAsync("EVAL", script, "0").ConfigureAwait(false);
                }
                Check.True(await reached.WaitAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false), mark + ": committed");
                // What is left is for the replies of a transaction.
                long reserved = await ReservedAsync(other).ConfigureAwait(false);
                Check.True(reserved < 10000, mark + ": " + reserved + " bytes reserved after the commit");
                other.ReplyTimeout = TimeSpan.FromSeconds(10);
                Check.Equal(":0\r\n", await other.CommandAsync("EVAL", "return redis.call('exists', 'k1', 'h1')", "0").ConfigureAwait(false), mark + ": another script runs meanwhile");
                gate.Set();
                string reply = await client.ReadAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
                Check.True(reply.EndsWith("ok\r\n", StringComparison.Ordinal), mark + ", reply " + reply);
                server.Server.Events!.RemoveObserver(observer);
                long left = -1;
                for (int i = 0; i < 600 && left != 0; i++)
                {
                    if (i > 0) await Task.Delay(50, token).ConfigureAwait(false);
                    left = await DeletingAsync(server, token).ConfigureAwait(false);
                }
                Check.Equal(0L, left, mark + ": rows left");
            }
        }

        private static async Task FlushBesideAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            using RespPushClient elsewhere = await ConnectAsync(server.RespPort, 8, token).ConfigureAwait(false);

            // The same in a container without deleted rows, in turns, so that a busy machine slows down both. Returns the medians.
            async Task<double[]> FlushesAsync(int keys)
            {
                RespPushClient[] clients = new RespPushClient[] { client, elsewhere };
                List<double>[] took = new List<double>[] { new List<double>(), new List<double>() };
                for (int round = 0; round < 9; round++)
                {
                    for (int c = 0; c < clients.Length; c++)
                    {
                        List<string> set = new List<string> { "MSET" };
                        for (int i = 0; i < keys; i++) set.AddRange(new string[] { "k" + i, "v" });
                        await OkAsync(clients[c], set.ToArray()).ConfigureAwait(false);
                        long start = Stopwatch.GetTimestamp();
                        await OkAsync(clients[c], "FLUSHDB").ConfigureAwait(false);
                        took[c].Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        Check.Equal(":0\r\n", await clients[c].CommandAsync("DBSIZE").ConfigureAwait(false), "keys");
                    }
                }
                return Array.ConvertAll(took, list =>
                {
                    list.Sort();
                    return list[list.Count / 2];
                });
            }

            // As long as a transaction is open that began before the rows were deleted, PostgreSQL has to look at each of them every
            // time. An ANALYZE that autovacuum starts by chance is such a transaction, for up to ten seconds. So here autovacuum
            // leaves the table alone, and the test opens the transaction itself.
            NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
            await ExecuteAsync(database, "ALTER TABLE extents SET (autovacuum_enabled = off);", token).ConfigureAwait(false);
            await OkAsync(client, "SET", "seed", "x").ConfigureAwait(false);
            await SeedAsync(server, 400000, token).ConfigureAwait(false);
            double[] oneSeen;
            double[] moreSeen;
            List<string> passSeen;
            await using (NpgsqlConnection older = await database.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction open = await older.BeginTransactionAsync(IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand look = new NpgsqlCommand("SELECT count(*) FROM containers;", older, open)) await look.ExecuteScalarAsync(token).ConfigureAwait(false);
                await OkAsync(client, "FLUSHDB").ConfigureAwait(false);
                oneSeen = await FlushesAsync(1).ConfigureAwait(false);
                moreSeen = await FlushesAsync(200).ConfigureAwait(false);
                passSeen = await PassAsync(database, token).ConfigureAwait(false);
            }
            double[] one = await FlushesAsync(1).ConfigureAwait(false);
            double[] more = await FlushesAsync(200).ConfigureAwait(false);
            List<string> pass = await PassAsync(database, token).ConfigureAwait(false);
            long left = await DeletingAsync(server, token).ConfigureAwait(false);

            Report("beside " + left + " deleted rows", one, more, pass);
            Report("while an older transaction sees them", oneSeen, moreSeen, passSeen);

            // The sweeper goes on meanwhile, how far depends on the machine. The index keeps an entry for each of the 400000 rows, and those
            // are what counts.
            Check.True(Pages(passSeen) > 50000, "pages of the deleted rows: " + Pages(passSeen));

            // How many pages a pass reads does not depend on how busy the machine is, so this tells whether the rows are out of the way.
            Check.True(Pages(pass) < Pages(passSeen) / 4, "pages read beside deleted rows: " + Pages(pass) + ", while they are seen " + Pages(passSeen));
            Check.True(one[0] < (one[1] * 3) + 30 && more[0] < (more[1] * 3) + 30, "FLUSHDB takes longer: " + one[0] + " and " + more[0] + " ms, elsewhere " + one[1] + " and " + more[1] + " ms");
            double most = 30 + (Took(passSeen) * 2);
            Check.True(oneSeen[0] < (oneSeen[1] * 3) + most && moreSeen[0] < (moreSeen[1] * 3) + most, "FLUSHDB takes longer than a pass over the deleted rows: " + oneSeen[0] + " and " + moreSeen[0] + " ms, a pass " + Took(passSeen) + " ms");
        }

        private static void Report(string when, double[] one, double[] more, List<string> pass)
        {
            string Ms(double value)
            {
                return value.ToString("F0", CultureInfo.InvariantCulture);
            }
            Console.WriteLine("T-SRAC-20: FLUSHDB of 1 and of 200 keys " + when + ": " + Ms(one[0]) + " and " + Ms(more[0]) + " ms, elsewhere " + Ms(one[1]) + " and " + Ms(more[1]) +
                " ms; one pass over them " + Ms(Took(pass)) + " ms, " + Pages(pass) + " pages");
        }

        // What PostgreSQL itself needs to find out that the index of the active keys has no active row: plans with their figures.
        private static async Task<List<string>> PassAsync(NpgsqlDataSource database, CancellationToken token)
        {
            List<string> plans = new List<string>();
            await using NpgsqlConnection connection = await database.OpenConnectionAsync(token).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false);
            for (int round = 0; round < 5; round++)
            {
                await using NpgsqlCommand cmd = new NpgsqlCommand("SET LOCAL enable_seqscan = off; SET LOCAL enable_bitmapscan = off; SET LOCAL enable_sort = off; EXPLAIN (ANALYZE, BUFFERS) " +
                    "SELECT id FROM extents WHERE container_id = (SELECT container_id FROM extents WHERE state = 'Deleting' LIMIT 1) AND state = 'Active' ORDER BY object_key LIMIT 1;", connection, tx);
                await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                StringBuilder plan = new StringBuilder();
                while (await reader.ReadAsync(token).ConfigureAwait(false)) plan.AppendLine(reader.GetString(0));
                plans.Add(plan.ToString());
            }
            return plans;
        }

        private static double Took(List<string> plans)
        {
            List<double> took = plans.ConvertAll(plan => Double.Parse(Regex.Match(plan, "Execution Time: ([0-9.]+)").Groups[1].Value, CultureInfo.InvariantCulture));
            took.Sort();
            return took[took.Count / 2];
        }

        // The first line about buffers is that of the whole statement.
        private static long Pages(List<string> plans)
        {
            Match line = Regex.Match(plans[plans.Count - 1], "Buffers: shared(?: hit=([0-9]+))?(?: read=([0-9]+))?");
            Check.True(line.Success, "a plan with buffers: " + plans[plans.Count - 1]);
            long pages = 0;
            for (int i = 1; i <= 2; i++)
            {
                if (line.Groups[i].Success) pages += Int64.Parse(line.Groups[i].Value, CultureInfo.InvariantCulture);
            }
            return pages;
        }

        private static async Task ExecuteAsync(NpgsqlDataSource database, string sql, CancellationToken token)
        {
            await using NpgsqlCommand cmd = database.CreateCommand(sql);
            cmd.CommandTimeout = 0;
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static async Task DeletedPagesAsync(CancellationToken token)
        {
            const int rows = 100000;
            const int pages = 20;
            const int size = 256;
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await OkAsync(client, "SET", "seed", "x").ConfigureAwait(false);
            await ExecuteAsync(database, "ALTER TABLE extents SET (autovacuum_enabled = off);", token).ConfigureAwait(false);
            await SeedAsync(server, rows, token).ConfigureAwait(false);
            await ExecuteAsync(database, "ANALYZE extents;", token).ConfigureAwait(false);
            await ExecuteAsync(database, "UPDATE extents SET state = 'Deleting';", token).ConfigureAwait(false);
            string container;
            await using (NpgsqlCommand cmd = database.CreateCommand("SELECT container_id FROM extents LIMIT 1;")) container = (string)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;

            foreach (bool leased in new bool[] { true, false })
            {
                long before = await FetchedAsync(database, 0, token).ConfigureAwait(false);
                IBackupMethods backups = server.Server.DurableEngine!.Pg.Backups!;
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                Extent? last = null;
                long start = Stopwatch.GetTimestamp();
                for (int page = 0; page < pages; page++)
                {
                    IReadOnlyList<Extent> found = await backups.ListTombstonesAsync(container, last, size, leased, token).ConfigureAwait(false);
                    Check.Equal(size, found.Count, "rows of a page");
                    foreach (Extent row in found) Check.True(seen.Add(row.Id), "twice: " + row.Id);
                    last = found[found.Count - 1];
                }
                double took = Stopwatch.GetElapsedTime(start).TotalMilliseconds / pages;
                long fetched = await FetchedAsync(database, before + (pages * size), token).ConfigureAwait(false) - before;
                Console.WriteLine("T-SRAC-22: " + pages + " pages of " + size + " rows (leased " + leased + "): " + took.ToString("F1", CultureInfo.InvariantCulture) + " ms each, " + fetched + " rows read");
                Check.True(fetched >= pages * size, "PostgreSQL has counted the reads: " + fetched);
                Check.True(fetched < pages * size * 4, "rows read for " + (pages * size) + " rows: " + fetched);
            }
        }

        // Rows read through an index. The server reads the whole table now and then for its figures, which does not count here.
        // PostgreSQL adds a session's reads with a delay of up to ten seconds.
        private static async Task<long> FetchedAsync(NpgsqlDataSource database, long atLeast, CancellationToken token)
        {
            long fetched = 0;
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(i == 0 ? 1500 : 250, token).ConfigureAwait(false);
                await using NpgsqlCommand cmd = database.CreateCommand("SELECT pg_stat_force_next_flush(); SELECT idx_tup_fetch FROM pg_stat_user_tables WHERE relname = 'extents';");
                await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                await reader.NextResultAsync(token).ConfigureAwait(false);
                await reader.ReadAsync(token).ConfigureAwait(false);
                fetched = reader.GetInt64(0);
                if (fetched >= atLeast) break;
            }
            return fetched;
        }

        private static async Task FlushEventsSurviveAsync(CancellationToken token)
        {
            const int rows = 5000;
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromSeconds(60);
            foreach (string way in new string[] { "plain", "EVAL" })
            {
                await OkAsync(client, "SET", "seed", "x").ConfigureAwait(false);
                await SeedAsync(server, rows, token).ConfigureAwait(false);
                ConcurrentDictionary<string, int> seen = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
                int count = 0;
                int ended = 0;
                Action<ObjectEvent> observer = evt =>
                {
                    if (evt.EventType != ObjectEventTypeEnum.Deleted) return;
                    seen.AddOrUpdate(evt.Key, 1, (_, n) => n + 1);
                    if (Interlocked.Increment(ref count) != 1500) return;
                    // The connection that reads the rows is the one that has just run FETCH.
                    using NpgsqlCommand end = database.CreateCommand("SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND query LIKE 'FETCH %';");
                    ended = (int)(long)end.ExecuteScalar()!;
                };
                server.Server.Events!.AddObserver(observer);
                await OkAsync(client, way == "plain" ? new string[] { "FLUSHDB" } : new string[] { "EVAL", "return redis.call('flushdb')", "0" }).ConfigureAwait(false);
                server.Server.Events!.RemoveObserver(observer);
                Check.Equal(1, ended, way + ": connections ended");
                Check.Equal(rows + 1, seen.Count, way + ": keys with an event");
                Check.Equal(rows + 1, count, way + ": events");
                Check.Equal(0L, await LeftAsync(server, token).ConfigureAwait(false), way + ": rows left");
            }
        }

        private static async Task ValuesGoAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            NpgsqlDataSource database = server.Server.DurableEngine!.Pg.DataSource;
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            string root = server.Settings!.Storage.Disk.RootDirectory;
            string script = "redis.call('set', 'first', 1) for i = 1, 24 do redis.call('set', 'v' .. i, string.rep('x', 1500000)) end redis.call('del', 'read', 'hash') return 'ok'";
            // Buffers that stay with the process.
            await OkAsync(client, "EVAL", script, "0").ConfigureAwait(false);
            foreach (string way in new string[] { "EVAL", "MULTI" })
            {
                await client.CommandAsync("FLUSHDB").ConfigureAwait(false);
                Check.Equal(0L, await LeftAsync(server, token).ConfigureAwait(false), way + ": rows left before");
                await OkAsync(client, "SET", "read", new string('r', 100000)).ConfigureAwait(false);
                await OkAsync(client, "HSET", "hash", "f", "v").ConfigureAwait(false);
                // Somebody reads both.
                await using (NpgsqlCommand lease = database.CreateCommand("INSERT INTO extent_read_leases (id, extent_id, node_id, expires_utc) SELECT 'lease_' || id, id, 'other', now() + interval '1 hour' FROM extents WHERE state = 'Active' AND object_key IN ('read', 'hash');"))
                {
                    Check.Equal(2, await lease.ExecuteNonQueryAsync(token).ConfigureAwait(false), "leases");
                }
                long before = LiveBytes();
                long live = 0;
                Action<ObjectEvent> observer = evt =>
                {
                    if (evt.Key == "first") live = LiveBytes();
                };
                server.Server.Events!.AddObserver(observer);
                client.ReplyTimeout = TimeSpan.FromSeconds(15);
                long start = Stopwatch.GetTimestamp();
                if (way == "MULTI")
                {
                    await OkAsync(client, "MULTI").ConfigureAwait(false);
                    await OkAsync(client, "EVAL", script, "0").ConfigureAwait(false);
                }
                string reply = way == "MULTI" ? await client.CommandAsync("EXEC").ConfigureAwait(false) : await client.CommandAsync("EVAL", script, "0").ConfigureAwait(false);
                server.Server.Events!.RemoveObserver(observer);
                Check.True(reply.EndsWith("ok\r\n", StringComparison.Ordinal), way + ", reply " + reply);
                Console.WriteLine("T-SRAC-19: " + way + ": reply after " + Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms, the live heap grew by " + ((live - before) / 1048576) + " MiB");
                Check.True(live - before < 8L * 1024 * 1024, way + ": the live heap grew by " + ((live - before) / 1048576) + " MiB");
                Check.Equal(2L, await DeletingAsync(server, token).ConfigureAwait(false), way + ": rows that are being read");
                int files = TestStorage.FilesOf(root).Length;
                await using (NpgsqlCommand done = database.CreateCommand("DELETE FROM extent_read_leases;")) await done.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                Check.Equal(0L, await LeftAsync(server, token).ConfigureAwait(false), way + ": rows left after the last reader");
                Check.True(TestStorage.FilesOf(root).Length < files, way + ": the files are gone");
                Check.Equal(":1500000\r\n", await client.CommandAsync("STRLEN", "v24").ConfigureAwait(false), way + ", a value");
            }
        }

        // How many deleted rows are still there after a while.
        private static async Task<long> LeftAsync(RestTestServer server, CancellationToken token)
        {
            long left = -1;
            for (int i = 0; i < 200 && left != 0; i++)
            {
                if (i > 0) await Task.Delay(50, token).ConfigureAwait(false);
                left = await DeletingAsync(server, token).ConfigureAwait(false);
            }
            return left;
        }

        private static async Task<long> ReservedAsync(RespPushClient client)
        {
            string info = await client.CommandAsync("INFO", "memory").ConfigureAwait(false);
            string line = info.Split("\r\n").First(l => l.StartsWith("used_memory_vm_total:", StringComparison.Ordinal));
            return Int64.Parse(line.Split(':')[1], CultureInfo.InvariantCulture);
        }

        private static async Task OneRunVisibleAsync(CancellationToken token)
        {
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, 9, token).ConfigureAwait(false);
            await OkAsync(client, "SET", "text", "x").ConfigureAwait(false);
            foreach (int failures in new int[] { 1, 3, 4, 14 })
            foreach (bool multi in new bool[] { false, true })
            {
                string mark = "run-" + failures + "-" + multi;
                string script = "redis.log(redis.LOG_WARNING, '" + mark + "') redis.call('incr', 'n') redis.pcall('lpush', 'text', 'x') return 'ok'";
                await OkAsync(client, "CONFIG", "RESETSTAT").ConfigureAwait(false);
                int failed = 0;
                server.Server.DurableEngine!.BeforeCommitHook = (_, _) =>
                {
                    if (Interlocked.Increment(ref failed) <= failures) throw new PostgresException("injected", "ERROR", "ERROR", "40P01");
                    return Task.CompletedTask;
                };
                string reply;
                if (multi)
                {
                    await client.CommandAsync("MULTI").ConfigureAwait(false);
                    await client.CommandAsync("EVAL", script, "0").ConfigureAwait(false);
                    reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
                }
                else
                {
                    reply = await client.CommandAsync("EVAL", script, "0").ConfigureAwait(false);
                }
                server.Server.DurableEngine!.BeforeCommitHook = null;
                // The fourteenth failure is that of the last attempt.
                Check.Equal(failures == 14, !reply.Contains("ok", StringComparison.Ordinal), mark + ", reply " + reply);
                string commands = await client.CommandAsync("INFO", "commandstats").ConfigureAwait(false);
                Check.True(commands.Contains("cmdstat_incr:calls=1,", StringComparison.Ordinal), mark + ", INCR once: " + commands);
                Check.True(commands.Contains("cmdstat_lpush:calls=1,", StringComparison.Ordinal), mark + ", LPUSH once: " + commands);
                string errors = await client.CommandAsync("INFO", "errorstats").ConfigureAwait(false);
                Check.True(errors.Contains("errorstat_WRONGTYPE:count=1\r", StringComparison.Ordinal), mark + ", one error: " + errors);

                int lines = 0;
                for (int i = 0; i < 100 && lines == 0; i++)
                {
                    await Task.Delay(20, token).ConfigureAwait(false);
                    lines = await LinesAsync(server.LogPath, mark, token).ConfigureAwait(false);
                }
                await Task.Delay(100, token).ConfigureAwait(false);
                Check.Equal(1, await LinesAsync(server.LogPath, mark, token).ConfigureAwait(false), mark + ", lines in the log");
            }
        }

        private static async Task<int> LinesAsync(string path, string text, CancellationToken token)
        {
            if (!File.Exists(path)) return 0;
            using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using StreamReader reader = new StreamReader(stream);
            return (await reader.ReadToEndAsync(token).ConfigureAwait(false)).Split('\n').Count(line => line.Contains(text, StringComparison.Ordinal));
        }

        // A counter, a string that is a file, a list that somebody waits for, and a message.
        private const string Effects = "redis.call('incr', 'n') redis.call('set', 'big', ('x'):rep(200000)) redis.call('expire', 'big', 1000) redis.call('rpush', 'queue', 'job') redis.call('publish', 'channel', 'hello') return 'ok'";

        private static async Task PrepareAsync(RespPushClient client, RespPushClient listener, RespPushClient waiter)
        {
            await OkAsync(client, "SET", "n", "1").ConfigureAwait(false);
            await OkAsync(client, "CONFIG", "SET", "notify-keyspace-events", "EA").ConfigureAwait(false);
            await OkAsync(listener, "PSUBSCRIBE", "__keyevent*").ConfigureAwait(false);
            await OkAsync(listener, "SUBSCRIBE", "channel").ConfigureAwait(false);
            await waiter.SendAsync("BLPOP", "queue", "0").ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
        }

        private static string Files(string root)
        {
            return String.Join("\n", TestStorage.FilesOf(root).OrderBy(f => f, StringComparer.Ordinal));
        }

        #endregion
    }
}
