namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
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
            { "T-SRAC-08", "Durable only (commit)" }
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
                Case("T-SRAC-09", "What waits for the end of a script keeps none of its large arguments, also in MULTI", HeldBackAsync)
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

        private static Task<RestTestServer> ServerAsync(bool s3, CancellationToken token)
        {
            return RestTestServer.StartAsync(TestTarget.Current, s3, true, false, false, settings =>
            {
                // Off by default. In Durable mode it changes nothing.
                settings.Resp.Scripting.SharedPathEnabled = true;
                settings.Storage.Memory.MaxMemoryBytes = 32L * 1024 * 1024;
                settings.Storage.Memory.EvictionPolicy = "volatile-lru";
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
            await using RestTestServer server = await ServerAsync(false, token).ConfigureAwait(false);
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
            return String.Join("\n", Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal));
        }

        #endregion
    }
}
