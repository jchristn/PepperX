namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-BLK: blocking commands over RESP (D11, M12-04), per target, with two-node cases in Durable. Redis-comparable
    /// behavior runs as multi-connection parity scripts against the reference Redis; scale, cleanup, shutdown,
    /// <c>CLIENT UNBLOCK</c>, and cross-node wake-ups check PepperX directly. Keys live in database 9.
    /// </summary>
    public static class RespBlockingSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not apply on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-BLK-35", "Two-node case (Durable only)" },
            { "T-BLK-36", "Two-node case (Durable only)" },
            { "T-BLK-37", "Two-node case (Durable only)" },
            { "T-BLK-38", "Two-node case (Durable only)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "RespBlocking";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            Parity(cases, "T-BLK-01", "BLPOP, BRPOP, and BLMPOP serve at once when data exists", @"
a RPUSH {p}l a b c d
a BLPOP {p}l 0
a BRPOP {p}l 0
a BLMPOP 0 1 {p}l LEFT COUNT 5
a BLPOP {p}none {p}l 0.1
");
            Parity(cases, "T-BLK-02", "BZPOPMIN, BZPOPMAX, and XREAD BLOCK serve at once when data exists", @"
a ZADD {p}z 1 a 2 b 3 c
a BZPOPMIN {p}z 0
a BZPOPMAX {p}z 0
a XADD {p}x 1-1 f v
a XREAD BLOCK 0 STREAMS {p}x 0
");
            Parity(cases, "T-BLK-03", "A blocked BLPOP is served by a later push", @"
a SEND BLPOP {p}l 0
a QUIET
b RPUSH {p}l v
a READ
b LLEN {p}l
");
            Parity(cases, "T-BLK-04", "A blocked BLPOP is served by another connection's EXEC, with the final state", @"
a SEND BLPOP {p}l 0
a QUIET
b MULTI
b RPUSH {p}l x
b RPUSH {p}l y
b LPOP {p}l
b EXEC
a READ
b LRANGE {p}l 0 -1
");
            Parity(cases, "T-BLK-05", "Timeouts reply a null array (list and sorted-set forms)", @"
a SEND BLPOP {p}l 0.1
a READ
a SEND BZPOPMIN {p}z 0.1
a READ
a SEND BLMPOP 0.1 1 {p}l LEFT
a READ
a SEND BLMOVE {p}l {p}m LEFT LEFT 0.1
a READ
");
            Parity(cases, "T-BLK-06", "Timeouts reply a null array (stream forms)", @"
a XADD {p}x 1-1 f v
a XGROUP CREATE {p}x g $
a SEND XREAD BLOCK 100 STREAMS {p}x $
a READ
a SEND XREADGROUP GROUP g c BLOCK 100 STREAMS {p}x >
a READ
");
            Parity(cases, "T-BLK-07", "Fractional timeouts", @"
a SEND BLPOP {p}l 0.05
a READ
a SEND BRPOP {p}l 0.001
a READ
a SEND BZPOPMAX {p}z .2
a READ
");
            Parity(cases, "T-BLK-08", "A zero timeout waits until served", @"
a SEND BRPOP {p}l 0
SLEEP 400
a QUIET
b LPUSH {p}l v
a READ
");
            Parity(cases, "T-BLK-09", "Negative and malformed timeouts are errors", @"
a BLPOP {p}l -1
a BZPOPMIN {p}z -0.5
a BLPOP {p}l abc
a XREAD BLOCK -1 STREAMS {p}x $
a BLMPOP -1 1 {p}l LEFT
a BLPOP {p}l inf
");
            Parity(cases, "T-BLK-10", "Several keys: the first key with data serves, in key order", @"
a RPUSH {p}b x
a RPUSH {p}c y
a BLPOP {p}a {p}b {p}c 0
a SEND BLPOP {p}d {p}e 0
a QUIET
b RPUSH {p}e z
a READ
");
            Parity(cases, "T-BLK-11", "Waiters are served in arrival order", @"
a SEND BLPOP {p}l 0
a QUIET
b SEND BLPOP {p}l 0
b QUIET
c SEND BLPOP {p}l 0
c QUIET
d RPUSH {p}l 1
a READ
d RPUSH {p}l 2
b READ
d RPUSH {p}l 3
c READ
");
            Parity(cases, "T-BLK-12", "One push of several elements serves several waiters", @"
a SEND BLPOP {p}l 0
a QUIET
b SEND BRPOP {p}l 0
b QUIET
c SEND BLPOP {p}l 0
c QUIET
d RPUSH {p}l 1 2 3 4
a READ
b READ
c READ
d LRANGE {p}l 0 -1
");
            cases.Add(Pepper("T-BLK-13", "A disconnected waiter is removed and blocked_clients counts down", async (server, p, ct) =>
            {
                using (RespPushClient check = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                {
                    long before = InfoField(await check.CommandAsync("INFO", "clients").ConfigureAwait(false), "blocked_clients");
                    using (RespPushClient a = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                    {
                        await a.SendAsync("BLPOP", p + "l", "0").ConfigureAwait(false);
                        Check.True(await TestWait.UntilAsync(async () => InfoField(await check.CommandAsync("INFO", "clients").ConfigureAwait(false), "blocked_clients") == before + 1, ct).ConfigureAwait(false), "counted while blocked");
                        string list = await check.CommandAsync("CLIENT", "LIST").ConfigureAwait(false);
                        Check.True(list.Contains("flags=b") && list.Contains("cmd=blpop"), "CLIENT LIST shows the b flag");
                    }
                    Check.True(await TestWait.UntilAsync(async () => InfoField(await check.CommandAsync("INFO", "clients").ConfigureAwait(false), "blocked_clients") == before, ct).ConfigureAwait(false), "released on disconnect");
                    await check.CommandAsync("RPUSH", p + "l", "v").ConfigureAwait(false);
                    Check.Equal(":1\r\n", await check.CommandAsync("LLEN", p + "l").ConfigureAwait(false), "the push was not consumed by the gone waiter");
                }
            }));
            cases.Add(Pepper("T-BLK-13D", "Commands that arrive as the client hangs up leave nothing of the connection", async (server, p, ct) =>
            {
                // A command read while the connection closes must either run or be dropped, and the connection's state released.
                byte[] frame = Encoding.ASCII.GetBytes("*2\r\n$9\r\nSUBSCRIBE\r\n$" + (p.Length + 1) + "\r\n" + p + "c\r\n");
                List<Task> clients = new List<Task>();
                for (int n = 0; n < 32; n++)
                {
                    clients.Add(Task.Run(async () =>
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                            {
                                await a.SendRawAsync(frame).ConfigureAwait(false);
                            }
                        }
                    }, ct));
                }

                await Task.WhenAll(clients).ConfigureAwait(false);
                using (RespPushClient check = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string none = "*2\r\n$" + (p.Length + 1) + "\r\n" + p + "c\r\n:0\r\n";
                    Check.True(await TestWait.UntilAsync(async () => await check.CommandAsync("PUBSUB", "NUMSUB", p + "c").ConfigureAwait(false) == none, ct, TimeSpan.FromSeconds(20)).ConfigureAwait(false), "no subscription is left: " + await check.CommandAsync("PUBSUB", "NUMSUB", p + "c").ConfigureAwait(false));
                }
            }));
            cases.Add(Pepper("T-BLK-13B", "Commands behind the wait of a client that left do not run, and nothing is left of its connection", async (server, p, ct) =>
            {
                using (RespPushClient check = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                {
                    for (int i = 0; i < 20; i++)
                    {
                        using (RespPushClient a = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                        {
                            await a.CommandAsync("CLIENT", "SETNAME", p + "gone").ConfigureAwait(false);
                            await a.SendAsync("BLPOP", p + "l", "0").ConfigureAwait(false);
                            await a.SendAsync("SET", p + "b", "x").ConfigureAwait(false);
                            await a.SendAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                            Check.True(await TestWait.UntilAsync(async () => InfoField(await check.CommandAsync("INFO", "clients").ConfigureAwait(false), "blocked_clients") > 0, ct).ConfigureAwait(false), "blocked");
                        }
                    }

                    Check.True(await TestWait.UntilAsync(async () => !(await check.CommandAsync("CLIENT", "LIST").ConfigureAwait(false)).Contains("name=" + p + "gone", StringComparison.Ordinal), ct).ConfigureAwait(false), "connections left: " + await check.CommandAsync("CLIENT", "LIST").ConfigureAwait(false));
                    Check.Equal("*2\r\n$" + (p.Length + 1) + "\r\n" + p + "c\r\n:0\r\n", await check.CommandAsync("PUBSUB", "NUMSUB", p + "c").ConfigureAwait(false), "no subscription is left");
                    Check.Equal(":0\r\n", await check.CommandAsync("EXISTS", p + "b").ConfigureAwait(false), "not run");
                    await check.CommandAsync("SELECT", "0").ConfigureAwait(false);
                    Check.Equal(":0\r\n", await check.CommandAsync("EXISTS", p + "b").ConfigureAwait(false), "not run in database 0 either");
                }
            }));
            cases.Add(Pepper("T-BLK-13C", "Commands behind a script of a client that left still run, in the database that the client selected", async (server, p, ct) =>
            {
                using (RespPushClient check = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                {
                    using (RespPushClient a = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                    {
                        await a.CommandAsync("CLIENT", "SETNAME", p + "gone").ConfigureAwait(false);
                        string script = "redis.call('SET','" + p + "s','1') while true do end";
                        await a.SendAsync("EVAL", script, "0").ConfigureAwait(false);
                        await a.SendAsync("SET", p + "b", "x").ConfigureAwait(false);
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    }

                    Check.True(await TestWait.UntilAsync(async () => await check.CommandAsync("EXISTS", p + "b").ConfigureAwait(false) == ":1\r\n", ct).ConfigureAwait(false), "run in database 9");
                    Check.True(await TestWait.UntilAsync(async () => !(await check.CommandAsync("CLIENT", "LIST").ConfigureAwait(false)).Contains("name=" + p + "gone", StringComparison.Ordinal), ct).ConfigureAwait(false), "nothing is left");
                    await check.CommandAsync("SELECT", "0").ConfigureAwait(false);
                    Check.Equal(":0\r\n", await check.CommandAsync("EXISTS", p + "b").ConfigureAwait(false), "not in database 0");
                }
            }));
            Parity(cases, "T-BLK-14", "BLMOVE waits and moves to the destination", @"
a SEND BLMOVE {p}src {p}dst LEFT RIGHT 0
a QUIET
b RPUSH {p}src a b
a READ
b LRANGE {p}src 0 -1
b LRANGE {p}dst 0 -1
a BLMOVE {p}src {p}dst RIGHT LEFT 0
b LRANGE {p}dst 0 -1
");
            Parity(cases, "T-BLK-15", "BRPOPLPUSH waits, and a wrong-type destination is an error when served", @"
a SEND BRPOPLPUSH {p}src {p}dst 0
a QUIET
b RPUSH {p}src a
a READ
b SET {p}bad x
a SEND BRPOPLPUSH {p}src2 {p}bad 0
a QUIET
b RPUSH {p}src2 v
a READ
b LRANGE {p}src2 0 -1
");
            Parity(cases, "T-BLK-16", "BLMPOP waits on several keys with COUNT", @"
a SEND BLMPOP 0 2 {p}l1 {p}l2 RIGHT COUNT 2
a QUIET
b RPUSH {p}l2 a b c
a READ
b LRANGE {p}l2 0 -1
");
            Parity(cases, "T-BLK-17", "BZPOPMIN at once", @"
a ZADD {p}z 3 c 1 a 2 b
a BZPOPMIN {p}z {p}other 0
a BZPOPMIN {p}none {p}z 0
");
            Parity(cases, "T-BLK-18", "BZPOPMIN waits", @"
a SEND BZPOPMIN {p}z 0
a QUIET
b ZADD {p}z 2 b 1 a
a READ
b ZRANGE {p}z 0 -1 WITHSCORES
");
            Parity(cases, "T-BLK-19", "BZPOPMAX at once", @"
a ZADD {p}z 3 c 1 a 2 b
a BZPOPMAX {p}z 0
a BZPOPMAX {p}z 0
");
            Parity(cases, "T-BLK-20", "BZPOPMAX waits", @"
a SEND BZPOPMAX {p}z1 {p}z2 0
a QUIET
b ZADD {p}z2 1 a 5 e
a READ
");
            Parity(cases, "T-BLK-21", "BZMPOP at once", @"
a ZADD {p}z 1 a 2 b 3 c
a BZMPOP 0 1 {p}z MIN COUNT 2
a BZMPOP 0 2 {p}none {p}z MAX
");
            Parity(cases, "T-BLK-22", "BZMPOP waits", @"
a SEND BZMPOP 0 2 {p}z1 {p}z2 MAX COUNT 10
a QUIET
b ZADD {p}z1 1 a 2 b
a READ
");
            Parity(cases, "T-BLK-23", "A key deleted while blocked: the waiter keeps waiting until a push", @"
a SEND BLPOP {p}l 0
a QUIET
b DEL {p}l
b SET {p}l str
b DEL {p}l
a QUIET
b RPUSH {p}l v
a READ
");
            Parity(cases, "T-BLK-24", "A key renamed onto the blocked key serves the waiter", @"
a SEND BLPOP {p}l 0
a QUIET
b RPUSH {p}other v
b RENAME {p}other {p}l
a READ
b EXISTS {p}l
");
            Parity(cases, "T-BLK-25", "A key that becomes another type and expires leaves the waiter to time out", @"
a SEND BLPOP {p}l 1
a QUIET
b SET {p}l str PX 100
a READ
b EXISTS {p}l
");
            Parity(cases, "T-BLK-26", "Wrong type at call time is an immediate error", @"
a SET {p}s v
a BLPOP {p}s 0
a BZPOPMIN {p}s 0
a XREAD BLOCK 0 STREAMS {p}s $
a BLMPOP 0 1 {p}s LEFT
");
            Parity(cases, "T-BLK-27", "XREAD BLOCK with $ is served by a later XADD", @"
a XADD {p}x 1-1 f v
a SEND XREAD BLOCK 0 STREAMS {p}x $
a QUIET
b XADD {p}x 2-1 g w
a READ
");
            Parity(cases, "T-BLK-28", "XREAD BLOCK with + returns the last entry, and waits on an empty stream", @"
a XADD {p}x 1-1 f v
a XADD {p}x 2-1 f w
a XREAD BLOCK 0 STREAMS {p}x +
a SEND XREAD BLOCK 0 STREAMS {p}y +
a QUIET
b XADD {p}y 5-1 h z
a READ
");
            Parity(cases, "T-BLK-29", "XREAD BLOCK over several streams is served by whichever gets an entry", @"
a XADD {p}x1 1-1 f v
a SEND XREAD COUNT 10 BLOCK 0 STREAMS {p}x1 {p}x2 $ $
a QUIET
b XADD {p}x2 3-1 f v
a READ
");
            Parity(cases, "T-BLK-30", "XREADGROUP BLOCK with > is served by a later XADD and records the pending entry", @"
a XGROUP CREATE {p}x g $ MKSTREAM
a SEND XREADGROUP GROUP g c BLOCK 0 STREAMS {p}x >
a QUIET
b XADD {p}x 1-1 f v
a READ
b XPENDING {p}x g
");
            Parity(cases, "T-BLK-31", "XREADGROUP BLOCK: the group destroyed or the stream deleted while blocked", @"
a XGROUP CREATE {p}x g $ MKSTREAM
a SEND XREADGROUP GROUP g c BLOCK 0 STREAMS {p}x >
a QUIET
b XGROUP DESTROY {p}x g
a READ
a XGROUP CREATE {p}y g $ MKSTREAM
a SEND XREADGROUP GROUP g c BLOCK 0 STREAMS {p}y >
a QUIET
b DEL {p}y
a READ
");

            cases.Add(Pepper("T-BLK-32", "A producer and consumers move 100,000 items with no loss or duplicate", async (server, p, ct) =>
            {
                const int items = 100000;
                const int consumers = 4;
                ConcurrentDictionary<int, int> seen = new ConcurrentDictionary<int, int>();
                List<Task> tasks = new List<Task>();
                for (int c = 0; c < consumers; c++)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        using (RespPushClient consumer = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                        {
                            while (true)
                            {
                                string reply = await consumer.CommandAsync("BLMPOP", "2", "1", p + "q", "LEFT", "COUNT", "100").ConfigureAwait(false);
                                if (reply == "*-1\r\n") return;
                                foreach (string line in reply.Split("\r\n"))
                                {
                                    if (line.StartsWith("i", StringComparison.Ordinal)) seen.AddOrUpdate(Int32.Parse(line.Substring(1), CultureInfo.InvariantCulture), 1, (k, v) => v + 1);
                                }
                            }
                        }
                    }, ct));
                }
                using (RespPushClient producer = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                {
                    for (int i = 0; i < items; i += 500)
                    {
                        List<string> push = new List<string> { "RPUSH", p + "q" };
                        for (int j = i; j < i + 500; j++) push.Add("i" + j);
                        await producer.CommandAsync(push.ToArray()).ConfigureAwait(false);
                    }
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                Check.Equal(items, seen.Count, "every item consumed");
                foreach (KeyValuePair<int, int> pair in seen) if (pair.Value != 1) Check.Equal(1, pair.Value, "item " + pair.Key + " once");
            }));

            cases.Add(Pepper("T-BLK-33", "10,000 clients blocked at once are all served", async (server, p, ct) =>
            {
                // .NET on macOS caps a process at 10,240 descriptors, and this process holds both ends of every connection.
                int clients = OperatingSystem.IsMacOS() ? 4500 : 10000;
                List<RawResp> waiters = new List<RawResp>();
                try
                {
                    byte[][] blpop = new byte[][] { Bytes("BLPOP"), Bytes(p + "l"), Bytes("0") };
                    for (int i = 0; i < clients; i++)
                    {
                        RawResp w = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                        waiters.Add(w);
                        try { await w.CommandAsync("SELECT", "9").ConfigureAwait(false); } catch (Exception ex) { throw new Exception("connection " + i + ": " + ex.Message, ex); }
                    }
                    foreach (RawResp w in waiters) await w.SendAsync(blpop).ConfigureAwait(false);
                    using (RespPushClient check = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                    {
                        Check.True(await TestWait.UntilAsync(async () => InfoField(await check.CommandAsync("INFO", "clients").ConfigureAwait(false), "blocked_clients") >= clients, ct, TimeSpan.FromSeconds(120)).ConfigureAwait(false), "all blocked");
                        for (int i = 0; i < clients; i += 1000)
                        {
                            List<string> push = new List<string> { "RPUSH", p + "l" };
                            for (int j = i; j < i + 1000; j++) push.Add("v" + j);
                            await check.CommandAsync(push.ToArray()).ConfigureAwait(false);
                        }
                    }
                    HashSet<string> values = new HashSet<string>(StringComparer.Ordinal);
                    foreach (RawResp w in waiters) values.Add(await w.ReadAsync().ConfigureAwait(false));
                    Check.Equal(clients, values.Count, "each waiter got a different element");
                }
                finally
                {
                    foreach (RawResp w in waiters) w.Dispose();
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-BLK-34", "T-BLK-34: Shutdown releases blocked clients", async ct =>
            {
                RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, ct).ConfigureAwait(false);
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.SendAsync("BLPOP", "shutdown", "0").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await a.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "blocked");
                    Task disposing = server.DisposeAsync().AsTask();
                    Task done = await Task.WhenAny(disposing, Task.Delay(TimeSpan.FromSeconds(30), ct)).ConfigureAwait(false);
                    Check.True(done == disposing, "shutdown did not wait on the blocked client");
                    string frame = await a.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    Check.True(frame == RespPushClient.Closed || a.IsClosed, "the connection closed: " + frame);
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(TwoNode("T-BLK-35", "A list waiter on node B is served by a push on node A", "BLPOP {k} 0", new[] { "RPUSH", "{k}", "v" }, "*2\r\n$1\r\nk\r\n$1\r\nv\r\n"));
            cases.Add(TwoNode("T-BLK-36", "A sorted-set waiter on node B is served by a ZADD on node A", "BZPOPMIN {k} 0", new[] { "ZADD", "{k}", "1", "m" }, "*3\r\n$1\r\nk\r\n$1\r\nm\r\n$1\r\n1\r\n"));
            cases.Add(TwoNode("T-BLK-37", "A stream waiter on node B is served by an XADD on node A", "XREAD BLOCK 0 STREAMS {k} $", new[] { "XADD", "{k}", "1-1", "f", "v" }, "*1\r\n*2\r\n$1\r\nk\r\n*1\r\n*2\r\n$3\r\n1-1\r\n*2\r\n$1\r\nf\r\n$1\r\nv\r\n"));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-BLK-38", "T-BLK-38: Two waiters on different nodes and one push: exactly one is served (2N)", async ct =>
            {
                await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
                using (RespPushClient a = await Db9Async(cluster.RespPortA, ct).ConfigureAwait(false))
                using (RespPushClient b = await Db9Async(cluster.RespPortB, ct).ConfigureAwait(false))
                using (RespPushClient pusher = await Db9Async(cluster.RespPortA, ct).ConfigureAwait(false))
                {
                    await a.SendAsync("BLPOP", "k", "3").ConfigureAwait(false);
                    await b.SendAsync("BLPOP", "k", "3").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await b.ReadAsync(TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false), "both blocked");
                    await pusher.CommandAsync("RPUSH", "k", "only").ConfigureAwait(false);
                    string ra = await a.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    string rb = await b.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    int served = (ra.Contains("only") ? 1 : 0) + (rb.Contains("only") ? 1 : 0);
                    Check.Equal(1, served, "exactly one served: " + ra + " / " + rb);
                    Check.True(ra == "*-1\r\n" || rb == "*-1\r\n", "the other timed out");
                    Check.Equal(":0\r\n", await pusher.CommandAsync("EXISTS", "k").ConfigureAwait(false), "the element was consumed once");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            Parity(cases, "T-BLK-39", "Parity: BLMOVE rotation onto itself while blocked", @"
a SEND BLMOVE {p}l {p}l LEFT RIGHT 0
a QUIET
b RPUSH {p}l a b c
a READ
b LRANGE {p}l 0 -1
");
            Parity(cases, "T-BLK-40", "Parity: a waiter on two kinds of key served by the first that fits", @"
a SEND BZPOPMIN {p}z1 {p}z2 0
a QUIET
b RPUSH {p}z1 notazset
b ZADD {p}z2 1 m
a READ
");
            Parity(cases, "T-BLK-41", "Parity: SET over a list key a waiter watches, then a push", @"
a RPUSH {p}seed x
a LPOP {p}seed
a SEND BRPOP {p}l 0
a QUIET
b MULTI
b RPUSH {p}l a
b DEL {p}l
b EXEC
a QUIET
b RPUSH {p}l b
a READ
");
            Parity(cases, "T-BLK-42", "Parity: blocking replies in RESP3 (null, pairs) and in RESP2", @"
a SEND BLPOP {p}l 0.05
a READ
a SEND BZPOPMIN {p}z 0.05
a READ
a ZADD {p}z 1.5 m
a BZPOPMIN {p}z 0
a SEND XREAD BLOCK 50 STREAMS {p}x 0
a READ
");
            Parity(cases, "T-BLK-43", "Parity: LMPOP and ZMPOP after a blocked BLMPOP and BZMPOP", @"
a SEND BLMPOP 0 1 {p}l LEFT COUNT 2
a QUIET
b RPUSH {p}l a b c
a READ
b LMPOP 1 {p}l LEFT
b SEND BZMPOP 0 1 {p}z MIN
b QUIET
c ZADD {p}z 1 a 2 b
b READ
c ZMPOP 1 {p}z MIN
");
            Parity(cases, "T-BLK-44", "Parity: XREAD BLOCK with COUNT and an entry id cursor", @"
a XADD {p}x 1-1 a 1
a XADD {p}x 2-1 b 2
a XREAD COUNT 1 BLOCK 0 STREAMS {p}x 1-1
a SEND XREAD COUNT 5 BLOCK 0 STREAMS {p}x 2-1
a QUIET
b XADD {p}x 3-1 c 3
a READ
");
            Parity(cases, "T-BLK-45", "Parity: XREADGROUP BLOCK with a pending id cursor does not block", @"
a XADD {p}x 1-1 f v
a XGROUP CREATE {p}x g 0
a XREADGROUP GROUP g c STREAMS {p}x >
a XREADGROUP GROUP g c BLOCK 0 STREAMS {p}x 0
a XREADGROUP GROUP g c2 BLOCK 0 STREAMS {p}x 0
");
            Parity(cases, "T-BLK-46", "Parity: a waiter's client disconnect does not consume a later push", @"
a SEND BLPOP {p}l 0
a QUIET
a CLOSE
b SEND BLPOP {p}l 0
b QUIET
c RPUSH {p}l v
b READ
c LLEN {p}l
");
            Parity(cases, "T-BLK-47", "Parity: TS.READ BLOCK served by TS.ADD and timing out with the samples it has", @"
a TS.CREATE {p}ts
a TS.ADD {p}ts 1 1
a SEND TS.READ {p}ts - BLOCK 100 3
a READ
a SEND TS.READ {p}ts 2 BLOCK 0 1
a QUIET
b TS.ADD {p}ts 5 5
a READ
");
            Parity(cases, "T-BLK-48", "Parity: TS.READ BLOCK flushed by DEL, a missing key, a negative BLOCK, and inside MULTI", @"
a TS.CREATE {p}ts
a SEND TS.READ {p}ts 9 BLOCK 0 1
a QUIET
b DEL {p}ts
a READ
a TS.READ {p}none - BLOCK 50 1
a TS.READ {p}ts - BLOCK -1 1
a TS.CREATE {p}ts
a MULTI
a TS.READ {p}ts - BLOCK 100 1
a EXEC
");
            cases.Add(Pepper("T-BLK-49", "CLIENT UNBLOCK with TIMEOUT and ERROR, and for a client not blocked", async (server, p, ct) =>
            {
                using (RespPushClient a = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient b = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                {
                    string id = (await a.CommandAsync("CLIENT", "ID").ConfigureAwait(false)).Substring(1).TrimEnd('\r', '\n');
                    Check.Equal(":0\r\n", await b.CommandAsync("CLIENT", "UNBLOCK", id).ConfigureAwait(false), "not blocked");
                    await a.SendAsync("BLPOP", p + "l", "0").ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(async () => await b.CommandAsync("CLIENT", "UNBLOCK", id).ConfigureAwait(false) == ":1\r\n", ct).ConfigureAwait(false), "unblocked");
                    Check.Equal("*-1\r\n", await a.ReadAsync().ConfigureAwait(false), "TIMEOUT replies the timeout null");
                    await a.SendAsync("BZPOPMIN", p + "z", "0").ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(async () => await b.CommandAsync("CLIENT", "UNBLOCK", id, "ERROR").ConfigureAwait(false) == ":1\r\n", ct).ConfigureAwait(false), "unblocked with ERROR");
                    Check.Equal("-UNBLOCKED client unblocked via CLIENT UNBLOCK\r\n", await a.ReadAsync().ConfigureAwait(false), "ERROR form");
                    Check.Equal("-ERR CLIENT UNBLOCK reason should be TIMEOUT or ERROR\r\n", await b.CommandAsync("CLIENT", "UNBLOCK", id, "BOGUS").ConfigureAwait(false), "bad reason");
                    Check.Equal("+PONG\r\n", await a.CommandAsync("PING").ConfigureAwait(false), "usable afterwards");
                }
            }));
            Parity(cases, "T-BLK-50", "Parity: CLIENT UNBLOCK argument errors", @"
a CLIENT UNBLOCK
a CLIENT UNBLOCK notanumber
a CLIENT UNBLOCK 999999999
a CLIENT UNBLOCK 999999999 TIMEOUT
");

            return new TestSuiteDescriptor(SuiteId, "RESP blocking commands (T-BLK)", cases);
        }

        #endregion

        #region Private-Methods

        private static void Parity(List<TestCaseDescriptor> cases, string id, string name, string script)
        {
            cases.Add(MultiConnectionScript.Case(SuiteId, id, id + ": " + name, script));
        }

        private static TestCaseDescriptor Pepper(string id, string name, Func<RestTestServer, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "blk" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
                try
                {
                    await body(server, prefix, ct).ConfigureAwait(false);
                }
                finally
                {
                    try
                    {
                        using (RespPushClient c = await Db9Async(server.RespPort, ct).ConfigureAwait(false))
                        {
                            await c.CommandAsync("DEL", prefix + "l", prefix + "q", prefix + "z").ConfigureAwait(false);
                        }
                    }
                    catch (Exception)
                    {
                        // Cleanup is best effort.
                    }
                }
            }, skipReason: skip);
        }

        private static TestCaseDescriptor TwoNode(string id, string name, string blocking, string[] write, string expected)
        {
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name + " (2N)", async ct =>
            {
                await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
                using (RespPushClient waiter = await Db9Async(cluster.RespPortB, ct).ConfigureAwait(false))
                using (RespPushClient writer = await Db9Async(cluster.RespPortA, ct).ConfigureAwait(false))
                {
                    await waiter.SendAsync(blocking.Replace("{k}", "k", StringComparison.Ordinal).Split(' ')).ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false), "blocked");
                    string[] cmd = new string[write.Length];
                    for (int i = 0; i < write.Length; i++) cmd[i] = write[i].Replace("{k}", "k", StringComparison.Ordinal);
                    await writer.CommandAsync(cmd).ConfigureAwait(false);
                    Check.Equal(expected, await waiter.ReadAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), "served across nodes");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static async Task<RespPushClient> Db9Async(int port, CancellationToken ct)
        {
            RespPushClient c = await RespPushClient.ConnectAsync(port, ct).ConfigureAwait(false);
            await c.CommandAsync("SELECT", "9").ConfigureAwait(false);
            return c;
        }

        private static long InfoField(string info, string field)
        {
            foreach (string line in info.Split("\r\n"))
            {
                if (line.StartsWith(field + ":", StringComparison.Ordinal)) return Int64.Parse(line.Substring(field.Length + 1), CultureInfo.InvariantCulture);
            }
            return -1;
        }

        private static byte[] Bytes(string text)
        {
            return System.Text.Encoding.UTF8.GetBytes(text);
        }

        #endregion
    }
}
