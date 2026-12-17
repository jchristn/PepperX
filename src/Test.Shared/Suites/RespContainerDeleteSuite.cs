namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using Touchstone.Core;

    /// <summary>
    /// T-CDEL: connections that were open when their container was deleted use the container that replaces it, for reads and
    /// writes, whichever way they selected it, and on every node of a cluster. Built for Durable and retargeted to Memory.
    /// </summary>
    public static class RespContainerDeleteSuite
    {
        #region Public-Members

        /// <summary>
        /// The cases that need two nodes.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-CDEL-20", "Two-node case (Durable only)" },
            { "T-CDEL-21", "Two-node case (Durable only)" },
            { "T-CDEL-22", "Two-node case (Durable only)" },
            { "T-CDEL-23", "Two-node case (Durable only)" },
            { "T-CDEL-24", "Two-node case (Durable only)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "RespContainerDelete";
        private static readonly TimeSpan _Promptly = TimeSpan.FromSeconds(2);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-CDEL-01", "SELECT: reads and writes reach the new container", async (server, a, b, ct) =>
            {
                await ReplacedAsync(server.Client, a, b, "resp0", null, ct).ConfigureAwait(false);
                await OkAsync(a, "SELECT", "3").ConfigureAwait(false);
                await ReplacedAsync(server.Client, a, b, "resp3", new[] { "SELECT", "3" }, ct).ConfigureAwait(false);
            }));

            cases.Add(Case("T-CDEL-02", "PEPPERX.SELECT: reads and writes reach the new container", async (server, a, b, ct) =>
            {
                await OkAsync(a, "PEPPERX.SELECT", "orders").ConfigureAwait(false);
                await ReplacedAsync(server.Client, a, b, "orders", new[] { "PEPPERX.SELECT", "orders" }, ct).ConfigureAwait(false);
            }));

            cases.Add(Case("T-CDEL-03", "The first command after the delete may be a write, which creates the container again", async (server, a, b, ct) =>
            {
                await OkAsync(a, "SET", "k", "old").ConfigureAwait(false);
                await DeleteAsync(server.Client, "resp0", ct).ConfigureAwait(false);
                await OkAsync(a, "SET", "k2", "new").ConfigureAwait(false);
                Check.Equal("$-1\r\n", await b.CommandAsync("GET", "k").ConfigureAwait(false), "the old key is gone");
                Check.Equal("$3\r\nnew\r\n", await b.CommandAsync("GET", "k2").ConfigureAwait(false), "the new key is there");
            }));

            cases.Add(Case("T-CDEL-04", "MULTI: commands queued before the delete run in the new container, also after a queued select", async (server, a, b, ct) =>
            {
                await OkAsync(a, "SET", "k", "old").ConfigureAwait(false);
                await OkAsync(a, "MULTI").ConfigureAwait(false);
                await a.CommandAsync("GET", "k").ConfigureAwait(false);
                await a.CommandAsync("SET", "mine", "1").ConfigureAwait(false);
                await a.CommandAsync("PEPPERX.SELECT", "resp0").ConfigureAwait(false);
                await a.CommandAsync("GET", "mine").ConfigureAwait(false);
                await DeleteAsync(server.Client, "resp0", ct).ConfigureAwait(false);
                await OkAsync(b, "SET", "k", "new").ConfigureAwait(false);
                Check.Equal("*4\r\n$3\r\nnew\r\n+OK\r\n+OK\r\n$1\r\n1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "EXEC");
                Check.Equal("$1\r\n1\r\n", await b.CommandAsync("GET", "mine").ConfigureAwait(false), "the write is in the new container");
            }));

            cases.Add(Case("T-CDEL-05", "WATCH: a transaction does not run when the container of a watched key was deleted", async (server, a, b, ct) =>
            {
                await OkAsync(a, "SET", "other", "1").ConfigureAwait(false);
                await OkAsync(a, "WATCH", "k").ConfigureAwait(false);
                await DeleteAsync(server.Client, "resp0", ct).ConfigureAwait(false);
                await OkAsync(b, "SET", "k", "theirs").ConfigureAwait(false);
                await OkAsync(a, "MULTI").ConfigureAwait(false);
                await a.CommandAsync("SET", "k", "mine").ConfigureAwait(false);
                Check.Equal("*-1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "a key that appeared in the new container");
                Check.Equal("$6\r\ntheirs\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "nothing was written");

                // The connection goes on: a new watch, and one whose container stays while another is deleted.
                await OkAsync(b, "PEPPERX.SELECT", "bystander").ConfigureAwait(false);
                await OkAsync(b, "SET", "x", "1").ConfigureAwait(false);
                await OkAsync(a, "WATCH", "k").ConfigureAwait(false);
                await DeleteAsync(server.Client, "bystander", ct).ConfigureAwait(false);
                await OkAsync(a, "MULTI").ConfigureAwait(false);
                await a.CommandAsync("SET", "k", "mine").ConfigureAwait(false);
                Check.Equal("*1\r\n+OK\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "the delete of another container does not matter");
            }));

            cases.Add(Case("T-CDEL-06", "Blocking commands: a waiter is served from the new container, and does not create it", async (server, a, b, ct) =>
            {
                await BlockedAsync(server.Client, a, b, b, "resp0", null, ct).ConfigureAwait(false);
                await OkAsync(a, "PEPPERX.SELECT", "jobs").ConfigureAwait(false);
                await BlockedAsync(server.Client, a, b, b, "jobs", new[] { "PEPPERX.SELECT", "jobs" }, ct).ConfigureAwait(false);
            }));

            cases.Add(Case("T-CDEL-07", "Blocking commands: the timeout and CLIENT UNBLOCK still count after the delete", async (server, a, b, ct) =>
            {
                string id = (await a.CommandAsync("CLIENT", "ID").ConfigureAwait(false)).Substring(1).TrimEnd();
                await OkAsync(a, "SET", "x", "1").ConfigureAwait(false);
                DateTime start = DateTime.UtcNow;
                await a.SendAsync("BLPOP", "l", "1.5").ConfigureAwait(false);
                await WaitBlockedAsync(b, 1, ct).ConfigureAwait(false);
                await DeleteAsync(server.Client, "resp0", ct).ConfigureAwait(false);
                Check.Equal("*-1\r\n", await a.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "timed out");
                double seconds = (DateTime.UtcNow - start).TotalSeconds;
                Check.True(seconds > 1.3 && seconds < 5, "after the time asked for: " + seconds);

                await OkAsync(a, "SET", "x", "1").ConfigureAwait(false);
                await a.SendAsync("BLPOP", "l", "0").ConfigureAwait(false);
                await WaitBlockedAsync(b, 1, ct).ConfigureAwait(false);
                await DeleteAsync(server.Client, "resp0", ct).ConfigureAwait(false);
                await Task.Delay(200, ct).ConfigureAwait(false);
                Check.Equal(":1\r\n", await b.CommandAsync("CLIENT", "UNBLOCK", id).ConfigureAwait(false), "unblocked");
                Check.Equal("*-1\r\n", await a.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "as a timeout");
            }));

            cases.Add(Case("T-CDEL-08", "Blocking commands: waiters keep their order in the new container", async (server, a, b, ct) =>
            {
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient d = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await OkAsync(b, "SET", "x", "1").ConfigureAwait(false);
                    await a.SendAsync("BLPOP", "l", "0").ConfigureAwait(false);
                    await WaitBlockedAsync(b, 1, ct).ConfigureAwait(false);
                    await c.SendAsync("BLPOP", "l", "0").ConfigureAwait(false);
                    await WaitBlockedAsync(b, 2, ct).ConfigureAwait(false);
                    await d.SendAsync("BLPOP", "l", "0").ConfigureAwait(false);
                    await WaitBlockedAsync(b, 3, ct).ConfigureAwait(false);
                    await DeleteAsync(server.Client, "resp0", ct).ConfigureAwait(false);
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    await OkAsync(b, "SET", "x", "1").ConfigureAwait(false);
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    await b.CommandAsync("RPUSH", "l", "1", "2", "3").ConfigureAwait(false);
                    Check.Equal("*2\r\n$1\r\nl\r\n$1\r\n1\r\n", await a.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "first");
                    Check.Equal("*2\r\n$1\r\nl\r\n$1\r\n2\r\n", await c.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "second");
                    Check.Equal("*2\r\n$1\r\nl\r\n$1\r\n3\r\n", await d.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "third");
                }
            }));

            cases.Add(Case("T-CDEL-09", "Scripts use the new container, their own and one they select", async (server, a, b, ct) =>
            {
                const string script = "local own = redis.call('GET', KEYS[1]); redis.call('SET', 'mine', 'a'); redis.call('SELECT', 3); local other = redis.call('GET', KEYS[1]); redis.call('SET', 'mine', 'b'); return {own, other}";
                await OkAsync(a, "SET", "k", "old0").ConfigureAwait(false);
                await OkAsync(b, "SELECT", "3").ConfigureAwait(false);
                await OkAsync(b, "SET", "k", "old3").ConfigureAwait(false);
                Check.Equal("*2\r\n$4\r\nold0\r\n$4\r\nold3\r\n", await a.CommandAsync("EVAL", script, "1", "k").ConfigureAwait(false), "before");
                await DeleteAsync(server.Client, "resp0", ct).ConfigureAwait(false);
                await DeleteAsync(server.Client, "resp3", ct).ConfigureAwait(false);
                await OkAsync(b, "SET", "k", "new3").ConfigureAwait(false);
                await OkAsync(b, "SELECT", "0").ConfigureAwait(false);
                await OkAsync(b, "SET", "k", "new0").ConfigureAwait(false);
                Check.Equal("*2\r\n$4\r\nnew0\r\n$4\r\nnew3\r\n", await a.CommandAsync("EVAL", script, "1", "k").ConfigureAwait(false), "after");
                Check.Equal("$1\r\na\r\n", await b.CommandAsync("GET", "mine").ConfigureAwait(false), "write in its own");
                await OkAsync(b, "SELECT", "3").ConfigureAwait(false);
                Check.Equal("$1\r\nb\r\n", await b.CommandAsync("GET", "mine").ConfigureAwait(false), "write in the selected one");
            }));

            cases.Add(Case("T-CDEL-10", "A database index given to another container, or taken from it, moves open connections", async (server, a, b, ct) =>
            {
                await OkAsync(a, "SELECT", "5").ConfigureAwait(false);
                await OkAsync(a, "SET", "k", "default").ConfigureAwait(false);
                await OkAsync(b, "PEPPERX.SELECT", "claims-five").ConfigureAwait(false);
                await OkAsync(b, "SET", "k", "claimed").ConfigureAwait(false);
                await IndexAsync(server.Client, "claims-five", "5", ct).ConfigureAwait(false);
                Check.Equal("$7\r\nclaimed\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "claimed");
                await IndexAsync(server.Client, "claims-five", "null", ct).ConfigureAwait(false);
                Check.Equal("$7\r\ndefault\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "released");
            }));

            cases.Add(Case("T-CDEL-11", "Writers see no error while their container is deleted again and again", async (server, a, b, ct) =>
            {
                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    long[] written = new long[2];
                    Task<string?> first = WriteUntilAsync(a, written, 0, stop.Token);
                    Task<string?> second = WriteUntilAsync(b, written, 1, stop.Token);
                    for (int i = 0; i < 20; i++)
                    {
                        using (HttpResponseMessage ignored = await server.Client.DeleteAsync("/v1.0/containers/resp0?force=true", ct).ConfigureAwait(false))
                            Check.True(ignored.StatusCode == HttpStatusCode.NoContent || ignored.StatusCode == HttpStatusCode.OK || ignored.StatusCode == HttpStatusCode.NotFound, "delete: " + ignored.StatusCode);
                        // A command is tried twice, so let each writer finish one before the next delete.
                        long one = Interlocked.Read(ref written[0]);
                        long two = Interlocked.Read(ref written[1]);
                        await TestWait.UntilAsync(() => (first.IsCompleted || Interlocked.Read(ref written[0]) > one) && (second.IsCompleted || Interlocked.Read(ref written[1]) > two), ct).ConfigureAwait(false);
                    }
                    stop.Cancel();
                    Check.Equal(null, await first.ConfigureAwait(false), "first writer");
                    Check.Equal(null, await second.ConfigureAwait(false), "second writer");
                }
            }));

            cases.Add(ClusterCase("T-CDEL-20", "A delete on one node reaches the connections of the other, by index and by name", async (cluster, rest, a, b, ct) =>
            {
                foreach (string name in new[] { "resp0", "orders" })
                {
                    if (name == "orders")
                    {
                        await OkAsync(a, "PEPPERX.SELECT", name).ConfigureAwait(false);
                        await OkAsync(b, "PEPPERX.SELECT", name).ConfigureAwait(false);
                    }
                    await OkAsync(b, "SET", "k", "old").ConfigureAwait(false);
                    await DeleteAsync(rest, name, ct).ConfigureAwait(false);
                    await OkAsync(a, "SET", "k", "new").ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(async () => await b.CommandAsync("GET", "k").ConfigureAwait(false) == "$3\r\nnew\r\n", ct, _Promptly).ConfigureAwait(false), "read in " + name);
                    await OkAsync(b, "SET", "k", "theirs").ConfigureAwait(false);
                    Check.Equal("$6\r\ntheirs\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "write in " + name);
                }
            }));

            cases.Add(ClusterCase("T-CDEL-21", "A write on the other node right after the delete succeeds", async (cluster, rest, a, b, ct) =>
            {
                for (int i = 0; i < 20; i++)
                {
                    await OkAsync(b, "SET", "k", "old").ConfigureAwait(false);
                    await DeleteAsync(rest, "resp0", ct).ConfigureAwait(false);
                    await OkAsync(b, "SET", "k", "new").ConfigureAwait(false);
                    Check.Equal("$3\r\nnew\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "round " + i);
                }
            }));

            cases.Add(ClusterCase("T-CDEL-22", "A waiter on the other node is served from the new container", async (cluster, rest, a, b, ct) =>
            {
                using (RespPushClient control = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
                    await BlockedAsync(rest, b, a, control, "resp0", null, ct).ConfigureAwait(false);
            }));

            cases.Add(ClusterCase("T-CDEL-23", "Without the message, a write finds the new container, and every connection of the node with it", async (cluster, rest, a, b, ct) =>
            {
                using (RespPushClient reader = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
                {
                    await OkAsync(b, "SET", "k", "old").ConfigureAwait(false);
                    Check.Equal("$3\r\nold\r\n", await reader.CommandAsync("GET", "k").ConfigureAwait(false), "before");
                    await SqlAsync(cluster, "DELETE FROM extents; DELETE FROM containers WHERE name = 'resp0';", ct).ConfigureAwait(false);
                    await OkAsync(b, "SET", "k", "new").ConfigureAwait(false);
                    Check.Equal("$3\r\nnew\r\n", await reader.CommandAsync("GET", "k").ConfigureAwait(false), "another connection of the node");
                }
            }));

            cases.Add(ClusterCase("T-CDEL-24", "A delete missed while the node was not listening is noticed when it listens again", async (cluster, rest, a, b, ct) =>
            {
                await OkAsync(b, "SET", "k", "old").ConfigureAwait(false);
                await SqlAsync(cluster, "DELETE FROM extents; DELETE FROM containers WHERE name = 'resp0';", ct).ConfigureAwait(false);
                await OkAsync(a, "SET", "k", "new").ConfigureAwait(false);
                await SqlAsync(cluster, "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() AND query LIKE 'LISTEN %';", ct).ConfigureAwait(false);
                Check.True(await TestWait.UntilAsync(async () => await b.CommandAsync("GET", "k").ConfigureAwait(false) == "$3\r\nnew\r\n", ct, TimeSpan.FromSeconds(5)).ConfigureAwait(false), "read");
            }));

            return new TestSuiteDescriptor(SuiteId, "Open RESP connections after their container is deleted", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<RestTestServer, RespPushClient, RespPushClient, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await body(server, a, b, ct).ConfigureAwait(false);
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static TestCaseDescriptor ClusterCase(string id, string name, Func<TwoNodeCluster, HttpClient, RespPushClient, RespPushClient, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name + " (2N)", async ct =>
            {
                await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
                using (HttpClient rest = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + cluster.SettingsA.Rest.Port) })
                using (RespPushClient a = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
                {
                    await body(cluster, rest, a, b, ct).ConfigureAwait(false);
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static async Task ReplacedAsync(HttpClient rest, RespPushClient a, RespPushClient b, string container, string[]? select, CancellationToken ct)
        {
            await OkAsync(a, "SET", "k", "old").ConfigureAwait(false);
            await DeleteAsync(rest, container, ct).ConfigureAwait(false);
            if (select != null) await OkAsync(b, select).ConfigureAwait(false);
            await OkAsync(b, "SET", "k", "new").ConfigureAwait(false);
            Check.Equal("$3\r\nnew\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "read in " + container);
            await OkAsync(a, "SET", "k", "mine").ConfigureAwait(false);
            Check.Equal("$4\r\nmine\r\n", await b.CommandAsync("GET", "k").ConfigureAwait(false), "write in " + container);
        }

        private static async Task BlockedAsync(HttpClient rest, RespPushClient waiter, RespPushClient pusher, RespPushClient control, string container, string[]? select, CancellationToken ct)
        {
            if (select != null) await OkAsync(pusher, select).ConfigureAwait(false);
            string[][] waits = new string[][] { new[] { "BLPOP", "l", "0" }, new[] { "BZPOPMIN", "z", "0" }, new[] { "XREAD", "BLOCK", "0", "STREAMS", "s", "$" } };
            string[][] pushes = new string[][] { new[] { "RPUSH", "l", "v" }, new[] { "ZADD", "z", "1", "v" }, new[] { "XADD", "s", "1-1", "f", "v" } };
            for (int i = 0; i < waits.Length; i++)
            {
                await OkAsync(pusher, "SET", "x", "1").ConfigureAwait(false);
                await waiter.SendAsync(waits[i]).ConfigureAwait(false);
                await WaitBlockedAsync(control, 1, ct).ConfigureAwait(false);
                await DeleteAsync(rest, container, ct).ConfigureAwait(false);
                await Task.Delay(300, ct).ConfigureAwait(false);
                using (HttpResponseMessage found = await rest.GetAsync("/v1.0/containers/" + container, ct).ConfigureAwait(false))
                    Check.Equal(HttpStatusCode.NotFound, found.StatusCode, waits[i][0] + " does not create " + container);
                await pusher.CommandAsync(pushes[i]).ConfigureAwait(false);
                string reply = await waiter.ReadAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                Check.True(reply.Contains("\r\nv\r\n", StringComparison.Ordinal), waits[i][0] + " in " + container + ": " + reply);
            }
        }

        private static async Task WaitBlockedAsync(RespPushClient control, int count, CancellationToken ct)
        {
            string field = "blocked_clients:" + count + "\r\n";
            Check.True(await TestWait.UntilAsync(async () => (await control.CommandAsync("INFO", "clients").ConfigureAwait(false)).Contains(field, StringComparison.Ordinal), ct).ConfigureAwait(false), count + " blocked");
        }

        private static async Task<string?> WriteUntilAsync(RespPushClient client, long[] written, int index, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                string reply = await client.CommandAsync("SET", "k", "v").ConfigureAwait(false);
                if (reply != "+OK\r\n") return reply;
                Interlocked.Increment(ref written[index]);
            }
            return null;
        }

        private static async Task OkAsync(RespPushClient client, params string[] args)
        {
            Check.Equal("+OK\r\n", await client.CommandAsync(args).ConfigureAwait(false), String.Join(" ", args));
        }

        private static async Task DeleteAsync(HttpClient rest, string container, CancellationToken ct)
        {
            using (HttpResponseMessage response = await rest.DeleteAsync("/v1.0/containers/" + container + "?force=true", ct).ConfigureAwait(false))
                Check.True(response.IsSuccessStatusCode, "delete " + container + ": " + response.StatusCode);
        }

        private static async Task IndexAsync(HttpClient rest, string container, string index, CancellationToken ct)
        {
            using (StringContent body = new StringContent("{\"Index\":" + index + "}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await rest.PutAsync("/v1.0/containers/" + container + "/resp-index", body, ct).ConfigureAwait(false))
                Check.True(response.IsSuccessStatusCode, "resp-index " + index + ": " + response.StatusCode);
        }

        private static async Task SqlAsync(TwoNodeCluster cluster, string sql, CancellationToken ct)
        {
            await using (NpgsqlConnection connection = new NpgsqlConnection(TestEnvironment.SettingsFor(cluster.DatabaseName).BuildConnectionString()))
            {
                await connection.OpenAsync(ct).ConfigureAwait(false);
                await using (NpgsqlCommand command = new NpgsqlCommand(sql, connection)) await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
