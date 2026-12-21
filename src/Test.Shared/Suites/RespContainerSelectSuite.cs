namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// T-PXSEL: <c>PEPPERX.SELECT &lt;container&gt;</c> (archive/WARDEN_PLAN.md P1) selects a container by name for the
    /// connection, as <c>SELECT n</c> selects <c>resp&lt;n&gt;</c>: the container is created on first use, names
    /// follow the container rules, <c>CLIENT INFO</c> and <c>CLIENT LIST</c> show it, and <c>MULTI</c>,
    /// <c>WATCH</c>, blocking commands, and keyspace notifications behave as after <c>SELECT</c>. Built for Durable
    /// and retargeted to Memory; each case runs on its own node.
    /// </summary>
    public static class RespContainerSelectSuite
    {
        #region Private-Members

        private const string SuiteId = "RespContainerSelect";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-PXSEL-01", "PEPPERX.SELECT addresses a named container, created on first write, apart from the selected database", async (server, ct) =>
            {
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "images").ConfigureAwait(false), "select");
                    Check.Equal(HttpStatusCode.NotFound, await ContainerStatusAsync(server, "images", ct).ConfigureAwait(false), "selecting alone creates nothing");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "in-images").ConfigureAwait(false), "write");
                    Check.Equal(HttpStatusCode.OK, await ContainerStatusAsync(server, "images", ct).ConfigureAwait(false), "created on first write");
                    Check.Equal("$9\r\nin-images\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "read back");
                    Check.Equal(":1\r\n", await c.CommandAsync("DBSIZE").ConfigureAwait(false), "DBSIZE of the container");

                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "back to database 0");
                    Check.Equal("$-1\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "database 0 does not see it");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "in-resp0").ConfigureAwait(false), "write database 0");

                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "images").ConfigureAwait(false), "select again");
                    Check.Equal("$9\r\nin-images\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "the container kept its value");
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "images").ConfigureAwait(false), "selecting the same name twice");
                    Check.Equal("$9\r\nin-images\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "still the container");
                }
                using (RespPushClient other = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("$8\r\nin-resp0\r\n", await other.CommandAsync("GET", "k").ConfigureAwait(false), "a new connection starts on database 0");
                    Check.Equal("+OK\r\n", await other.CommandAsync("PEPPERX.SELECT", "images").ConfigureAwait(false), "select on another connection");
                    Check.Equal("$9\r\nin-images\r\n", await other.CommandAsync("GET", "k").ConfigureAwait(false), "another connection reaches the same container");
                }
            }));

            cases.Add(Case("T-PXSEL-02", "Names follow the container rules; a refused name leaves the selection unchanged", async (server, ct) =>
            {
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "valid-name-1").ConfigureAwait(false), "select a valid name");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "v").ConfigureAwait(false), "write");
                    string expected = "-ERR invalid container name: use 3 to 63 lowercase letters, digits, or hyphens, starting and ending with a letter or digit\r\n";
                    foreach (string bad in new string[] { "ab", "Images", "-images", "images-", "a b", "im_ages", "imag.es", "", new string('a', 64) })
                    {
                        Check.Equal(expected, await c.CommandAsync("PEPPERX.SELECT", bad).ConfigureAwait(false), "refused: '" + bad + "'");
                    }
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", new string('a', 63)).ConfigureAwait(false), "63 characters is allowed");
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "valid-name-1").ConfigureAwait(false), "select again");
                    Check.Equal("-ERR invalid container name: use 3 to 63 lowercase letters, digits, or hyphens, starting and ending with a letter or digit\r\n", await c.CommandAsync("PEPPERX.SELECT", "BAD").ConfigureAwait(false), "refused");
                    Check.Equal("$1\r\nv\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "selection unchanged after a refused name");
                    Check.Equal("-ERR wrong number of arguments for 'pepperx.select' command\r\n", await c.CommandAsync("PEPPERX.SELECT").ConfigureAwait(false), "no argument");
                    Check.Equal("-ERR wrong number of arguments for 'pepperx.select' command\r\n", await c.CommandAsync("PEPPERX.SELECT", "a1b", "c2d").ConfigureAwait(false), "two arguments");
                    Check.Equal("+OK\r\n", await c.CommandAsync("pepperx.select", "valid-name-1").ConfigureAwait(false), "the name ignores case");
                }
            }));

            cases.Add(Case("T-PXSEL-03", "PEPPERX.SELECT resp<n> reaches the database SELECT n reaches", async (server, ct) =>
            {
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "3").ConfigureAwait(false), "SELECT 3");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k", "three").ConfigureAwait(false), "write database 3");
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "resp3").ConfigureAwait(false), "select resp3 by name");
                    Check.Equal("$5\r\nthree\r\n", await c.CommandAsync("GET", "k").ConfigureAwait(false), "same container");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SET", "k2", "by-name").ConfigureAwait(false), "write by name");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "3").ConfigureAwait(false), "SELECT 3 again");
                    Check.Equal("$7\r\nby-name\r\n", await c.CommandAsync("GET", "k2").ConfigureAwait(false), "seen through the index");
                }
            }));

            cases.Add(Case("T-PXSEL-04", "CLIENT INFO and CLIENT LIST show the selected container; SELECT and RESET clear it", async (server, ct) =>
            {
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient watcher = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string before = await c.CommandAsync("CLIENT", "INFO").ConfigureAwait(false);
                    Check.True(before.Contains(" db=0 sub=", StringComparison.Ordinal), "default line has no container field: " + before);

                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "orders").ConfigureAwait(false), "select");
                    string info = await c.CommandAsync("CLIENT", "INFO").ConfigureAwait(false);
                    Check.True(info.Contains(" db=0 container=orders sub=", StringComparison.Ordinal), "CLIENT INFO shows the container after db: " + info);
                    string id = Integer(await c.CommandAsync("CLIENT", "ID").ConfigureAwait(false)).ToString(CultureInfo.InvariantCulture);
                    string list = await watcher.CommandAsync("CLIENT", "LIST", "ID", id).ConfigureAwait(false);
                    Check.True(list.Contains("id=" + id + " ", StringComparison.Ordinal) && list.Contains(" container=orders ", StringComparison.Ordinal), "CLIENT LIST shows it: " + list);
                    string watcherLine = await watcher.CommandAsync("CLIENT", "INFO").ConfigureAwait(false);
                    Check.True(!watcherLine.Contains("container=", StringComparison.Ordinal), "other connections unchanged");

                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "2").ConfigureAwait(false), "SELECT 2");
                    string afterSelect = await c.CommandAsync("CLIENT", "INFO").ConfigureAwait(false);
                    Check.True(afterSelect.Contains(" db=2 sub=", StringComparison.Ordinal) && !afterSelect.Contains("container=", StringComparison.Ordinal), "SELECT clears it: " + afterSelect);

                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "orders").ConfigureAwait(false), "select again");
                    Check.Equal("+RESET\r\n", await c.CommandAsync("RESET").ConfigureAwait(false), "RESET");
                    string afterReset = await c.CommandAsync("CLIENT", "INFO").ConfigureAwait(false);
                    Check.True(afterReset.Contains(" db=0 sub=", StringComparison.Ordinal) && !afterReset.Contains("container=", StringComparison.Ordinal), "RESET clears it: " + afterReset);
                }
            }));

            cases.Add(Case("T-PXSEL-05", "Inside MULTI a queued PEPPERX.SELECT moves later commands to its container, as a queued SELECT does", async (server, ct) =>
            {
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SET", "a", "zero").ConfigureAwait(false), "queued in database 0");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("PEPPERX.SELECT", "tx-one").ConfigureAwait(false), "queued select");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SET", "a", "one").ConfigureAwait(false), "queued in tx-one");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("GET", "a").ConfigureAwait(false), "queued read in tx-one");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "queued SELECT 0");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("GET", "a").ConfigureAwait(false), "queued read in database 0");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("PEPPERX.SELECT", "tx-two").ConfigureAwait(false), "queued second select");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("PEPPERX.SELECT", "NOT-VALID").ConfigureAwait(false), "queued refused select");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SET", "a", "two").ConfigureAwait(false), "queued in tx-two");
                    string exec = await c.CommandAsync("EXEC").ConfigureAwait(false);
                    Check.Equal("*9\r\n+OK\r\n+OK\r\n+OK\r\n$3\r\none\r\n+OK\r\n$4\r\nzero\r\n+OK\r\n-ERR invalid container name: use 3 to 63 lowercase letters, digits, or hyphens, starting and ending with a letter or digit\r\n+OK\r\n", exec, "EXEC replies");

                    Check.Equal("$3\r\ntwo\r\n", await c.CommandAsync("GET", "a").ConfigureAwait(false), "after EXEC the connection is on tx-two");
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "tx-one").ConfigureAwait(false), "select tx-one");
                    Check.Equal("$3\r\none\r\n", await c.CommandAsync("GET", "a").ConfigureAwait(false), "tx-one holds its value");
                    Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "SELECT 0");
                    Check.Equal("$4\r\nzero\r\n", await c.CommandAsync("GET", "a").ConfigureAwait(false), "database 0 holds its value");

                    // A transaction started after PEPPERX.SELECT runs in the container, and a queued SELECT of the
                    // index the connection had before still moves later commands back to that database.
                    Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "tx-one").ConfigureAwait(false), "select tx-one");
                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("GET", "a").ConfigureAwait(false), "queued in tx-one");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "queued SELECT 0");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("GET", "a").ConfigureAwait(false), "queued in database 0");
                    Check.Equal("*3\r\n$3\r\none\r\n+OK\r\n$4\r\nzero\r\n", await c.CommandAsync("EXEC").ConfigureAwait(false), "second EXEC");
                }
            }));

            cases.Add(Case("T-PXSEL-06", "WATCH watches the key in the selected container", async (server, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await a.CommandAsync("PEPPERX.SELECT", "watch-one").ConfigureAwait(false), "a selects watch-one");
                    Check.Equal("+OK\r\n", await a.CommandAsync("SET", "k", "1").ConfigureAwait(false), "seed");

                    // The same key name in another container does not touch the watch.
                    Check.Equal("+OK\r\n", await a.CommandAsync("WATCH", "k").ConfigureAwait(false), "WATCH");
                    Check.Equal("+OK\r\n", await b.CommandAsync("PEPPERX.SELECT", "watch-two").ConfigureAwait(false), "b selects watch-two");
                    Check.Equal("+OK\r\n", await b.CommandAsync("SET", "k", "other").ConfigureAwait(false), "b writes k in watch-two");
                    Check.Equal("+OK\r\n", await a.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await a.CommandAsync("SET", "k", "2").ConfigureAwait(false), "queued");
                    Check.Equal("*1\r\n+OK\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "EXEC runs");

                    // A write to the watched key in the same container aborts the transaction.
                    Check.Equal("+OK\r\n", await a.CommandAsync("WATCH", "k").ConfigureAwait(false), "WATCH again");
                    Check.Equal("+OK\r\n", await b.CommandAsync("PEPPERX.SELECT", "watch-one").ConfigureAwait(false), "b selects watch-one");
                    Check.Equal("+OK\r\n", await b.CommandAsync("SET", "k", "changed").ConfigureAwait(false), "b writes the watched key");
                    Check.Equal("+OK\r\n", await a.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await a.CommandAsync("SET", "k", "3").ConfigureAwait(false), "queued");
                    Check.Equal("*-1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "EXEC aborts");
                    Check.Equal("$7\r\nchanged\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "value from b");
                }
            }));

            cases.Add(Case("T-PXSEL-07", "A blocked BLPOP waits on its key in the selected container", async (server, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await a.CommandAsync("PEPPERX.SELECT", "queue-one").ConfigureAwait(false), "a selects queue-one");
                    Check.Equal("$-1\r\n", await a.CommandAsync("GET", "warm").ConfigureAwait(false), "container resolved");
                    await a.SendAsync("BLPOP", "q", "10").ConfigureAwait(false);
                    await Task.Delay(200, ct).ConfigureAwait(false);

                    Check.Equal("+OK\r\n", await b.CommandAsync("PEPPERX.SELECT", "queue-two").ConfigureAwait(false), "b selects queue-two");
                    Check.Equal(":1\r\n", await b.CommandAsync("LPUSH", "q", "elsewhere").ConfigureAwait(false), "push in another container");
                    Check.Equal(RespPushClient.Nothing, await a.ReadAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false), "not woken by another container");

                    Check.Equal("+OK\r\n", await b.CommandAsync("PEPPERX.SELECT", "queue-one").ConfigureAwait(false), "b selects queue-one");
                    await b.CommandAsync("LPUSH", "q", "here").ConfigureAwait(false);
                    Check.Equal("*2\r\n$1\r\nq\r\n$4\r\nhere\r\n", await a.ReadAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false), "woken by the push in its container");
                    Check.Equal("$-1\r\n", await b.CommandAsync("LPOP", "q").ConfigureAwait(false), "element consumed");
                    Check.Equal("+OK\r\n", await b.CommandAsync("PEPPERX.SELECT", "queue-two").ConfigureAwait(false), "b selects queue-two");
                    Check.Equal("$9\r\nelsewhere\r\n", await b.CommandAsync("LPOP", "q").ConfigureAwait(false), "other container untouched");
                }
            }));

            cases.Add(Case("T-PXSEL-08", "Keyspace notifications for a write after PEPPERX.SELECT resp<n> are those of SELECT n", async (server, ct) =>
            {
                using (RespPushClient admin = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient sub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("+OK\r\n", await admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "K$").ConfigureAwait(false), "enable");
                    try
                    {
                        await sub.CommandAsync("SUBSCRIBE", "__keyspace@4__:ks").ConfigureAwait(false);
                        Check.Equal("+OK\r\n", await c.CommandAsync("PEPPERX.SELECT", "resp4").ConfigureAwait(false), "select resp4 by name");
                        Check.Equal("+OK\r\n", await c.CommandAsync("SET", "ks", "v").ConfigureAwait(false), "write");
                        string message = await sub.ReadAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                        Check.Equal("*3\r\n$7\r\nmessage\r\n$17\r\n__keyspace@4__:ks\r\n$3\r\nset\r\n", message, "notification on database 4's channel");
                    }
                    finally
                    {
                        await admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "").ConfigureAwait(false);
                    }
                }
            }));

            cases.Add(Case("T-PXSEL-09", "The command table lists PEPPERX.SELECT with its arity, flags, and docs", async (server, ct) =>
            {
                using (RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string info = await c.CommandAsync("COMMAND", "INFO", "PEPPERX.SELECT").ConfigureAwait(false);
                    Check.True(info.StartsWith("*1\r\n*10\r\n$14\r\npepperx.select\r\n:2\r\n", StringComparison.Ordinal), "name and arity: " + info);
                    Check.True(info.Contains("+fast\r\n", StringComparison.Ordinal) && info.Contains("+loading\r\n", StringComparison.Ordinal) && info.Contains("+stale\r\n", StringComparison.Ordinal), "flags: " + info);
                    Check.True(info.Contains("+@connection\r\n", StringComparison.Ordinal) && info.Contains("+@fast\r\n", StringComparison.Ordinal), "ACL categories: " + info);
                    string list = await c.CommandAsync("COMMAND", "LIST", "FILTERBY", "PATTERN", "pepperx.*").ConfigureAwait(false);
                    Check.Equal("*4\r\n$21\r\npepperx.scriptcontext\r\n$21\r\npepperx.scriptdenials\r\n$14\r\npepperx.select\r\n$23\r\npepperx.snapshot.select\r\n", String.Concat("*4\r\n", String.Join(String.Empty, list.Substring(4).Split("\r\n").Chunk(2).Where(pair => pair.Length == 2).OrderBy(pair => pair[1], StringComparer.Ordinal).Select(pair => pair[0] + "\r\n" + pair[1] + "\r\n"))), "COMMAND LIST");
                    string acl = await c.CommandAsync("COMMAND", "LIST", "FILTERBY", "ACLCAT", "connection").ConfigureAwait(false);
                    Check.True(acl.Contains("$14\r\npepperx.select\r\n", StringComparison.Ordinal), "ACLCAT connection");
                    string docs = await c.CommandAsync("COMMAND", "DOCS", "pepperx.select").ConfigureAwait(false);
                    Check.True(docs.Contains("$7\r\nsummary\r\n", StringComparison.Ordinal) && docs.Contains("$9\r\ncontainer\r\n", StringComparison.Ordinal), "COMMAND DOCS: " + docs);
                    Check.Equal("-ERR The command has no key arguments\r\n", await c.CommandAsync("COMMAND", "GETKEYS", "PEPPERX.SELECT", "images").ConfigureAwait(false), "no keys");
                }
            }));

            cases.Add(Case("T-PXSEL-10", "A StackExchange.Redis client switches among 1,000 containers on one connection", async (server, ct) =>
            {
                ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture));
                options.AbortOnConnectFail = false;
                options.ConnectTimeout = 15000;
                options.SyncTimeout = 30000;
                options.AsyncTimeout = 30000;
                // StackExchange.Redis treats any command it does not know as one that may change the database, and
                // sends SELECT <db> before the next database-bound command, which would return the connection to
                // database 0. A client that selects containers by name takes SELECT out of its command map.
                options.CommandMap = CommandMap.Create(new HashSet<string> { "SELECT" }, false);
                using (ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false))
                {
                    IDatabase db = redis.GetDatabase();
                    const int count = 1000;
                    for (int i = 0; i < count; i++)
                    {
                        RedisResult selected = await db.ExecuteAsync("PEPPERX.SELECT", ContainerName(i)).ConfigureAwait(false);
                        Check.Equal("OK", selected.ToString(), "select " + i);
                        Check.True(await db.StringSetAsync("key", "value-" + i).ConfigureAwait(false), "set " + i);
                        await db.ListRightPushAsync("list", i).ConfigureAwait(false);
                    }
                    for (int i = count - 1; i >= 0; i--)
                    {
                        await db.ExecuteAsync("PEPPERX.SELECT", ContainerName(i)).ConfigureAwait(false);
                        Check.Equal("value-" + i, (string?)await db.StringGetAsync("key").ConfigureAwait(false), "read back " + i);
                        Check.Equal(1L, await db.ListLengthAsync("list").ConfigureAwait(false), "one element in " + i);
                    }

                    // A pipeline that alternates containers keeps each write in its own container.
                    List<Task> pipeline = new List<Task>();
                    for (int i = 0; i < 100; i++)
                    {
                        pipeline.Add(db.ExecuteAsync("PEPPERX.SELECT", ContainerName(i)));
                        pipeline.Add(db.StringIncrementAsync("counter"));
                    }
                    await Task.WhenAll(pipeline).ConfigureAwait(false);
                    for (int i = 0; i < 100; i++)
                    {
                        await db.ExecuteAsync("PEPPERX.SELECT", ContainerName(i)).ConfigureAwait(false);
                        Check.Equal("1", (string?)await db.StringGetAsync("counter").ConfigureAwait(false), "counter in " + i);
                    }
                    string clientInfo = (await db.ExecuteAsync("CLIENT", "INFO").ConfigureAwait(false)).ToString();
                    Check.True(clientInfo.Contains(" container=" + ContainerName(99) + " ", StringComparison.Ordinal), "CLIENT INFO names the last container: " + clientInfo);
                    Check.Equal(1L, redis.GetCounters().Interactive.SocketCount, "one interactive connection");
                }
                Check.Equal(HttpStatusCode.OK, await ContainerStatusAsync(server, ContainerName(0), ct).ConfigureAwait(false), "first container exists");
                Check.Equal(HttpStatusCode.OK, await ContainerStatusAsync(server, ContainerName(999), ct).ConfigureAwait(false), "last container exists");
            }));

            return new TestSuiteDescriptor(SuiteId, "PEPPERX.SELECT: select a RESP container by name", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<RestTestServer, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, ct).ConfigureAwait(false))
                {
                    await body(server, ct).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        private static string ContainerName(int index)
        {
            return "sel-" + index.ToString("D4", CultureInfo.InvariantCulture);
        }

        private static async Task<HttpStatusCode> ContainerStatusAsync(RestTestServer server, string name, CancellationToken ct)
        {
            using (HttpResponseMessage response = await server.Client.GetAsync("/v1.0/containers/" + name, ct).ConfigureAwait(false))
            {
                return response.StatusCode;
            }
        }

        private static long Integer(string wire)
        {
            return Int64.Parse(wire.Substring(1, wire.IndexOf('\r') - 1), CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
