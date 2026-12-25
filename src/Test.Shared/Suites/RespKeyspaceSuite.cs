namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Server.Api.Resp;
    using Touchstone.Core;

    /// <summary>
    /// T-KSN: keyspace notifications (D19, M12-03) over RESP, per target. Event names are Redis 8.12.1's, captured from
    /// a private reference instance (the shared reference Redis is never reconfigured); the full captured stream is
    /// the fixture <c>Fixtures/keyspace/redis_keyspace_KEAn.txt</c>. Cases use database 13, which no other suite uses,
    /// and flush it first; the probe restores <c>notify-keyspace-events</c> to empty afterwards.
    /// </summary>
    public static class RespKeyspaceSuite
    {
        #region Internal-Members

        /// <summary>
        /// Name of the scripts made of the event fixture. Their keys have no prefix of their own, so other suites cannot run them.
        /// </summary>
        internal const string FixtureScript = "ksn";

        #endregion

        #region Public-Members

        /// <summary>
        /// Cases that do not apply on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-KSN-32", "Two-node case (Durable only)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "RespKeyspace";
        private const int Db = 13;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-KSN-01", "Notifications are off by default", null, async (p, server, ct) =>
            {
                using (RespPushClient admin = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("*2\r\n$22\r\nnotify-keyspace-events\r\n$0\r\n\r\n", await admin.CommandAsync("CONFIG", "GET", "notify-keyspace-events").ConfigureAwait(false), "empty by default");
                }
                await p.Commands.CommandAsync("SET", "k", "v").ConfigureAwait(false);
                await p.Commands.CommandAsync("LPUSH", "l", "a").ConfigureAwait(false);
                Expect(await p.EventsAsync().ConfigureAwait(false), "no events");
            }));

            cases.Add(Case("T-KSN-02", "K alone publishes keyspace channels only", "K$l", async (p, server, ct) =>
            {
                await p.Commands.CommandAsync("SET", "k", "v").ConfigureAwait(false);
                await p.Commands.CommandAsync("RPUSH", "l", "a").ConfigureAwait(false);
                Expect(await p.EventsAsync().ConfigureAwait(false), "keyspace only", "KS k set", "KS l rpush");
            }));

            cases.Add(Case("T-KSN-03", "E alone publishes keyevent channels only", "E$l", async (p, server, ct) =>
            {
                await p.Commands.CommandAsync("SET", "k", "v").ConfigureAwait(false);
                await p.Commands.CommandAsync("RPUSH", "l", "a").ConfigureAwait(false);
                Expect(await p.EventsAsync().ConfigureAwait(false), "keyevent only", "KE set k", "KE rpush l");
            }));

            AddClassCase(cases, "T-KSN-04", "g", "generic", "KE expire s", "KE del l");
            AddClassCase(cases, "T-KSN-05", "$", "string", "KE set s", "KE append s");
            AddClassCase(cases, "T-KSN-06", "l", "list", "KE lpush l", "KE lpush l");
            AddClassCase(cases, "T-KSN-07", "s", "set", "KE sadd st");
            AddClassCase(cases, "T-KSN-08", "h", "hash", "KE hset h");
            AddClassCase(cases, "T-KSN-09", "z", "sorted set", "KE zadd z");
            AddClassCase(cases, "T-KSN-10", "t", "stream", "KE xadd x");
            AddClassCase(cases, "T-KSN-11", "d", "module", "KE json.set j", "KE ts.create ts");
            AddClassCase(cases, "T-KSN-12", "n", "new", "KE new s", "KE new l", "KE new l", "KE new st", "KE new h", "KE new z", "KE new x", "KE new j", "KE new ts");

            cases.Add(Case("T-KSN-13", "x gates expired events", "Ex", async (p, server, ct) =>
            {
                await p.Commands.CommandAsync("SET", "k", "v", "PX", "20").ConfigureAwait(false);
                await p.Commands.CommandAsync("SET", "other", "v").ConfigureAwait(false);
                List<string> seen = await p.WaitForAsync("KE expired k", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                Expect(seen, "only expired", "KE expired k");
            }));

            cases.Add(Case("T-KSN-14", "A is the alias Redis defines, and CONFIG GET prints Redis's canonical form", null, async (p, server, ct) =>
            {
                using (RespPushClient admin = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string[][] cases2 = new string[][]
                    {
                        new[] { "KEA", "AKE" },
                        new[] { "Kg$lshzxetd", "g$lshzxetdK" },
                        new[] { "KEAnmoc", "AnocKEm" },
                        new[] { "E$", "$E" },
                        new[] { "K$lE", "$lKE" },
                        new[] { "", "" }
                    };
                    foreach (string[] pair in cases2)
                    {
                        Check.Equal("+OK\r\n", await admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", pair[0]).ConfigureAwait(false), "set " + pair[0]);
                        string reply = await admin.CommandAsync("CONFIG", "GET", "notify-keyspace-events").ConfigureAwait(false);
                        Check.True(reply.EndsWith("$" + pair[1].Length + "\r\n" + pair[1] + "\r\n", StringComparison.Ordinal), pair[0] + " reads back as " + pair[1] + ": " + reply);
                    }
                    Check.Equal("-ERR CONFIG SET failed (possibly related to argument 'notify-keyspace-events') - Invalid event class character. Use 'Ag$lshzxeKEtmdnocaSTIV'.\r\n",
                        await admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "Q").ConfigureAwait(false), "invalid class");
                }
            }));

            cases.Add(Case("T-KSN-15", "String event names", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("SET", "s", "v", "EX", "100").ConfigureAwait(false), "SET EX", "KS s set", "KE set s", "KS s expire", "KE expire s");
                Expect(await p.RunAsync("SET", "s", "w", "KEEPTTL").ConfigureAwait(false), "SET KEEPTTL", "KS s set", "KE set s");
                Expect(await p.RunAsync("SET", "s", "w", "NX").ConfigureAwait(false), "SET NX no-op");
                Expect(await p.RunAsync("APPEND", "s", "x").ConfigureAwait(false), "APPEND", "KS s append", "KE append s");
                Expect(await p.RunAsync("SETRANGE", "s", "0", "y").ConfigureAwait(false), "SETRANGE", "KS s setrange", "KE setrange s");
                Expect(await p.RunAsync("INCR", "n").ConfigureAwait(false), "INCR", "KS n incrby", "KE incrby n");
                Expect(await p.RunAsync("DECRBY", "n", "3").ConfigureAwait(false), "DECRBY", "KS n incrby", "KE incrby n");
                Expect(await p.RunAsync("INCRBYFLOAT", "f", "1.5").ConfigureAwait(false), "INCRBYFLOAT", "KS f incrbyfloat", "KE incrbyfloat f");
                Expect(await p.RunAsync("SETBIT", "b", "3", "1").ConfigureAwait(false), "SETBIT", "KS b setbit", "KE setbit b");
                Expect(await p.RunAsync("BITOP", "OR", "bo", "b", "b").ConfigureAwait(false), "BITOP", "KS bo set", "KE set bo");
                Expect(await p.RunAsync("PFADD", "hl", "a").ConfigureAwait(false), "PFADD", "KS hl pfadd", "KE pfadd hl");
                Expect(await p.RunAsync("GETDEL", "s").ConfigureAwait(false), "GETDEL", "KS s del", "KE del s");
            }));

            cases.Add(Case("T-KSN-16", "Generic key event names", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("SET", "a", "1").ConfigureAwait(false);
                Expect(await p.RunAsync("EXPIRE", "a", "100").ConfigureAwait(false), "EXPIRE", "KS a expire", "KE expire a");
                Expect(await p.RunAsync("PERSIST", "a").ConfigureAwait(false), "PERSIST", "KS a persist", "KE persist a");
                Expect(await p.RunAsync("RENAME", "a", "b").ConfigureAwait(false), "RENAME", "KS a rename_from", "KE rename_from a", "KS b rename_to", "KE rename_to b");
                Expect(await p.RunAsync("COPY", "b", "c").ConfigureAwait(false), "COPY", "KS c copy_to", "KE copy_to c");
                Expect(await p.RunAsync("EXPIRE", "c", "-1").ConfigureAwait(false), "EXPIRE in the past deletes", "KS c del", "KE del c");
                Expect(await p.RunAsync("DEL", "b", "nosuch").ConfigureAwait(false), "DEL", "KS b del", "KE del b");
                await p.RunAsync("SET", "m", "1").ConfigureAwait(false);
                Expect(await p.RunAsync("MOVE", "m", "12").ConfigureAwait(false), "MOVE leaves this database", "KS m move_from", "KE move_from m");
                Expect(await p.RunAsync("FLUSHDB").ConfigureAwait(false), "FLUSHDB is silent");
                using (RespPushClient db12 = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await db12.CommandAsync("SELECT", "12").ConfigureAwait(false);
                    await db12.CommandAsync("DEL", "m").ConfigureAwait(false);
                }
            }));

            cases.Add(Case("T-KSN-17", "List event names, with LMOVE notifying the push before the pop", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("RPUSH", "l", "a", "b", "c").ConfigureAwait(false), "RPUSH", "KS l rpush", "KE rpush l");
                Expect(await p.RunAsync("LSET", "l", "0", "x").ConfigureAwait(false), "LSET", "KS l lset", "KE lset l");
                Expect(await p.RunAsync("LMOVE", "l", "l2", "LEFT", "RIGHT").ConfigureAwait(false), "LMOVE", "KS l2 rpush", "KE rpush l2", "KS l lpop", "KE lpop l");
                Expect(await p.RunAsync("LTRIM", "l", "0", "0").ConfigureAwait(false), "LTRIM", "KS l ltrim", "KE ltrim l");
                Expect(await p.RunAsync("LMPOP", "1", "l", "LEFT").ConfigureAwait(false), "LMPOP empties", "KS l lpop", "KE lpop l", "KS l del", "KE del l");
                Expect(await p.RunAsync("LPOP", "nolist").ConfigureAwait(false), "LPOP of a missing key is silent");
            }));

            cases.Add(Case("T-KSN-18", "Set event names", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("SADD", "st", "a", "b").ConfigureAwait(false), "SADD", "KS st sadd", "KE sadd st");
                Expect(await p.RunAsync("SREM", "st", "a").ConfigureAwait(false), "SREM", "KS st srem", "KE srem st");
                Expect(await p.RunAsync("SMOVE", "st", "st2", "b").ConfigureAwait(false), "SMOVE", "KS st srem", "KE srem st", "KS st del", "KE del st", "KS st2 sadd", "KE sadd st2");
                Expect(await p.RunAsync("SUNIONSTORE", "su", "st2").ConfigureAwait(false), "SUNIONSTORE", "KS su sunionstore", "KE sunionstore su");
                Expect(await p.RunAsync("SDIFFSTORE", "su", "nosuch").ConfigureAwait(false), "SDIFFSTORE empty", "KS su del", "KE del su");
            }));

            cases.Add(Case("T-KSN-19", "Hash event names", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("HSET", "h", "a", "1", "b", "2").ConfigureAwait(false), "HSET", "KS h hset", "KE hset h");
                Expect(await p.RunAsync("HINCRBY", "h", "a", "1").ConfigureAwait(false), "HINCRBY", "KS h hincrby", "KE hincrby h");
                Expect(await p.RunAsync("HINCRBYFLOAT", "h", "a", "1.5").ConfigureAwait(false), "HINCRBYFLOAT", "KS h hincrbyfloat", "KE hincrbyfloat h");
                Expect(await p.RunAsync("HDEL", "h", "a").ConfigureAwait(false), "HDEL", "KS h hdel", "KE hdel h");
                Expect(await p.RunAsync("HGETDEL", "h", "FIELDS", "1", "b").ConfigureAwait(false), "HGETDEL empties", "KS h hdel", "KE hdel h", "KS h del", "KE del h");
            }));

            cases.Add(Case("T-KSN-20", "Sorted-set and geo event names", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("ZADD", "z", "1", "a", "2", "b").ConfigureAwait(false), "ZADD", "KS z zadd", "KE zadd z");
                Expect(await p.RunAsync("ZINCRBY", "z", "1", "a").ConfigureAwait(false), "ZINCRBY", "KS z zincr", "KE zincr z");
                Expect(await p.RunAsync("ZREM", "z", "a").ConfigureAwait(false), "ZREM", "KS z zrem", "KE zrem z");
                Expect(await p.RunAsync("ZMPOP", "1", "z", "MIN").ConfigureAwait(false), "ZMPOP empties", "KS z zpopmin", "KE zpopmin z", "KS z del", "KE del z");
                Expect(await p.RunAsync("GEOADD", "g", "13.361389", "38.115556", "Palermo").ConfigureAwait(false), "GEOADD", "KS g zadd", "KE zadd g");
                Expect(await p.RunAsync("GEOSEARCHSTORE", "gs", "g", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km").ConfigureAwait(false), "GEOSEARCHSTORE", "KS gs geosearchstore", "KE geosearchstore gs");
            }));

            cases.Add(Case("T-KSN-21", "Stream event names", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("XADD", "x", "1-1", "f", "v").ConfigureAwait(false), "XADD", "KS x xadd", "KE xadd x");
                Expect(await p.RunAsync("XADD", "x", "2-1", "f", "v").ConfigureAwait(false), "XADD again", "KS x xadd", "KE xadd x");
                Expect(await p.RunAsync("XDEL", "x", "1-1").ConfigureAwait(false), "XDEL", "KS x xdel", "KE xdel x");
                Expect(await p.RunAsync("XTRIM", "x", "MAXLEN", "0").ConfigureAwait(false), "XTRIM", "KS x xtrim", "KE xtrim x");
                Expect(await p.RunAsync("XSETID", "x", "5-5").ConfigureAwait(false), "XSETID", "KS x xsetid", "KE xsetid x");
            }));

            cases.Add(Case("T-KSN-22", "Module event names: JSON and time series; RedisBloom and vector sets notify only new", "KEAn", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("JSON.SET", "j", "$", "{\"a\":1}").ConfigureAwait(false), "JSON.SET", "KS j new", "KE new j", "KS j json.set", "KE json.set j");
                Expect(await p.RunAsync("JSON.NUMINCRBY", "j", "$.a", "1").ConfigureAwait(false), "JSON.NUMINCRBY", "KS j json.numincrby", "KE json.numincrby j");
                Expect(await p.RunAsync("JSON.DEL", "j", "$").ConfigureAwait(false), "JSON.DEL root", "KS j json.del", "KE json.del j");
                Expect(await p.RunAsync("TS.CREATE", "ts").ConfigureAwait(false), "TS.CREATE", "KS ts new", "KE new ts", "KS ts ts.create", "KE ts.create ts");
                Expect(await p.RunAsync("TS.MADD", "ts", "1", "1", "ts", "2", "2").ConfigureAwait(false), "TS.MADD per sample", "KS ts ts.add", "KE ts.add ts", "KS ts ts.add", "KE ts.add ts");
                Expect(await p.RunAsync("BF.ADD", "bf", "a").ConfigureAwait(false), "BF.ADD creates", "KS bf new", "KE new bf");
                Expect(await p.RunAsync("BF.ADD", "bf", "b").ConfigureAwait(false), "BF.ADD again is silent");
                Expect(await p.RunAsync("CF.ADD", "cf", "a").ConfigureAwait(false), "CF.ADD creates", "KS cf new", "KE new cf");
                Expect(await p.RunAsync("CMS.INITBYDIM", "cms", "10", "2").ConfigureAwait(false), "CMS creates", "KS cms new", "KE new cms");
                Expect(await p.RunAsync("CMS.INCRBY", "cms", "a", "1").ConfigureAwait(false), "CMS.INCRBY is silent");
                Expect(await p.RunAsync("TOPK.RESERVE", "tk", "3").ConfigureAwait(false), "TOPK creates", "KS tk new", "KE new tk");
                Expect(await p.RunAsync("TDIGEST.CREATE", "td").ConfigureAwait(false), "TDIGEST creates", "KS td new", "KE new td");
                Expect(await p.RunAsync("TDIGEST.MERGE", "td2", "1", "td").ConfigureAwait(false), "TDIGEST.MERGE", "KS td2 new", "KE new td2");
                Expect(await p.RunAsync("TDIGEST.MERGE", "td2", "1", "td").ConfigureAwait(false), "TDIGEST.MERGE replaces", "KS td2 new", "KE new td2");
                Expect(await p.RunAsync("VADD", "v", "VALUES", "2", "1", "2", "e1").ConfigureAwait(false), "VADD creates", "KS v new", "KE new v");
                Expect(await p.RunAsync("VREM", "v", "e1").ConfigureAwait(false), "VREM of the last element is silent");
                Expect(await p.RunAsync("BF.ADD", "bf2", "a").ConfigureAwait(false), "BF.ADD", "KS bf2 new", "KE new bf2");
                Expect(await p.RunAsync("DEL", "bf2").ConfigureAwait(false), "DEL", "KS bf2 del", "KE del bf2");
            }));

            cases.Add(Case("T-KSN-23", "Lazy expiry notifies expired when a read finds the key past its time", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("SET", "k", "v", "PX", "30").ConfigureAwait(false);
                await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(60), ct).ConfigureAwait(false);
                await p.Commands.CommandAsync("GET", "k").ConfigureAwait(false);
                List<string> seen = await p.WaitForAsync("KE expired k", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                Check.True(seen.Contains("KS k expired") && seen.Contains("KE expired k"), "expired: " + String.Join(", ", seen));
            }));

            cases.Add(Case("T-KSN-24", "Active expiry (and the Durable sweeper) notifies expired without a read", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("SET", "k", "v", "PX", "30").ConfigureAwait(false);
                await p.RunAsync("HSET", "h", "f", "v").ConfigureAwait(false);
                await p.RunAsync("HPEXPIRE", "h", "30", "FIELDS", "1", "f").ConfigureAwait(false);
                List<string> seen = await p.WaitForAsync("KE expired k", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                Check.True(seen.Contains("KE expired k"), "key expired: " + String.Join(", ", seen));
                if (!seen.Contains("KE del h")) seen.AddRange(await p.WaitForAsync("KE del h", TimeSpan.FromSeconds(30)).ConfigureAwait(false));
                int hexpired = seen.IndexOf("KE hexpired h");
                int del = seen.IndexOf("KE del h");
                Check.True(hexpired >= 0 && del > hexpired, "hexpired then del: " + String.Join(", ", seen));
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-KSN-25", "T-KSN-25: Eviction notifies evicted (Memory)", async ct =>
            {
                if (TestTarget.Current != TestTargetEnum.Memory) return;
                await using (RestTestServer server = await MemoryRespServer.StartAsync(16L * 1024 * 1024, "allkeys-lru", ct).ConfigureAwait(false))
                await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(server.RespPort, Db, "KEe", ct).ConfigureAwait(false))
                {
                    string mb = new string('x', 1024 * 1024);
                    for (int i = 0; i < 40; i++) await p.Commands.CommandAsync("SET", "k" + i, mb).ConfigureAwait(false);
                    List<string> seen = await p.WaitForAsync("KE evicted k0", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                    Check.True(seen.Contains("KS k0 evicted") && seen.Contains("KE evicted k0"), "evicted: " + String.Join(", ", seen));
                }
            }));

            cases.Add(Case("T-KSN-26", "A REST write notifies like a RESP write", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("SET", "seed", "v").ConfigureAwait(false);
                HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/resp13/object?key=rest", new ByteArrayContent(Encoding.UTF8.GetBytes("hello")), ct).ConfigureAwait(false);
                Check.True(put.IsSuccessStatusCode, "REST put " + (int)put.StatusCode);
                Expect(await p.EventsAsync().ConfigureAwait(false), "REST write", "KS rest set", "KE set rest");
                HttpResponseMessage del = await server.Client.DeleteAsync("/v1.0/containers/resp13/object?key=rest", ct).ConfigureAwait(false);
                Check.True(del.IsSuccessStatusCode, "REST delete " + (int)del.StatusCode);
                Expect(await p.EventsAsync().ConfigureAwait(false), "REST delete", "KS rest del", "KE del rest");
            }));

            cases.Add(Case("T-KSN-27", "An S3 write notifies like a RESP write", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("SET", "seed", "v").ConfigureAwait(false);
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "resp13", Key = "s3key", ContentBody = "payload" }, ct).ConfigureAwait(false);
                    Expect(await p.EventsAsync().ConfigureAwait(false), "S3 write", "KS s3key set", "KE set s3key");
                    await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "resp13", Key = "s3key" }, ct).ConfigureAwait(false);
                    Expect(await p.EventsAsync().ConfigureAwait(false), "S3 delete", "KS s3key del", "KE del s3key");
                }
            }));

            cases.Add(Case("T-KSN-28", "The database index comes from the container mapping", "KEA", async (p, server, ct) =>
            {
                using (RespPushClient other = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient sub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await sub.CommandAsync("PSUBSCRIBE", "__keyevent@12__:*").ConfigureAwait(false);
                    await other.CommandAsync("SELECT", "12").ConfigureAwait(false);
                    await other.CommandAsync("SET", "ksn28", "v").ConfigureAwait(false);
                    string frame = await sub.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    Check.Equal("ksn28", KeyspaceProbe.Describe(frame)?.Substring("KE set ".Length), "event in db 12: " + frame);
                    Expect(await p.EventsAsync().ConfigureAwait(false), "nothing in db 13");
                    await other.CommandAsync("DEL", "ksn28").ConfigureAwait(false);
                }
            }));

            cases.Add(Case("T-KSN-29", "A container no database maps to is silent", "KEA", async (p, server, ct) =>
            {
                string name = "ksn" + Guid.NewGuid().ToString("N").Substring(0, 10);
                using (RespPushClient sub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await sub.CommandAsync("PSUBSCRIBE", "__key*__:*").ConfigureAwait(false);
                    await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
                    try
                    {
                        HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/" + name + "/object?key=k", new ByteArrayContent(Encoding.UTF8.GetBytes("v")), ct).ConfigureAwait(false);
                        Check.True(put.IsSuccessStatusCode, "REST put");
                        Check.Equal(0, (await sub.DrainAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false)).Count, "no notification");
                    }
                    finally
                    {
                        await server.Client.DeleteAsync("/v1.0/containers/" + name + "/object?key=k", ct).ConfigureAwait(false);
                        await server.Client.DeleteAsync("/v1.0/containers/" + name, ct).ConfigureAwait(false);
                    }
                }
            }));

            cases.Add(Case("T-KSN-30", "CONFIG SET changes the flags at runtime", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("SET", "k", "v").ConfigureAwait(false), "on", "KS k set", "KE set k");
                using (RespPushClient admin = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "").ConfigureAwait(false);
                    await p.Commands.CommandAsync("SET", "k", "w").ConfigureAwait(false);
                    Check.Equal(0, (await p.Subscriber.DrainAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false)).Count, "off");
                    await admin.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "KEA").ConfigureAwait(false);
                }
                Expect(await p.RunAsync("SET", "k", "x").ConfigureAwait(false), "on again", "KS k set", "KE set k");

                // PUT /v1.0/admin/settings changes the same flags live (M13-04 reports Resp.NotifyKeyspaceEvents as live).
                await PutSettingsAsync(server, "{\"RespNotifyKeyspaceEvents\":\"\"}", ct).ConfigureAwait(false);
                await p.Commands.CommandAsync("SET", "k", "y").ConfigureAwait(false);
                Check.Equal(0, (await p.Subscriber.DrainAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false)).Count, "off through the settings API");
                await PutSettingsAsync(server, "{\"RespNotifyKeyspaceEvents\":\"KEA\"}", ct).ConfigureAwait(false);
                Expect(await p.RunAsync("SET", "k", "z").ConfigureAwait(false), "on through the settings API", "KS k set", "KE set k");
            }));

            cases.Add(Case("T-KSN-31", "n notifies new before the event of the write that creates a key", "KEAn", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("SET", "k", "v").ConfigureAwait(false), "SET creates", "KS k new", "KE new k", "KS k set", "KE set k");
                Expect(await p.RunAsync("SET", "k", "w").ConfigureAwait(false), "SET overwrites", "KS k set", "KE set k");
                Expect(await p.RunAsync("HSET", "h", "f", "v").ConfigureAwait(false), "HSET creates", "KS h new", "KE new h", "KS h hset", "KE hset h");
                Expect(await p.RunAsync("RENAME", "k", "k2").ConfigureAwait(false), "RENAME", "KS k2 new", "KE new k2", "KS k rename_from", "KE rename_from k", "KS k2 rename_to", "KE rename_to k2");
                Expect(await p.RunAsync("COPY", "h", "h2").ConfigureAwait(false), "COPY", "KS h2 new", "KE new h2", "KS h2 copy_to", "KE copy_to h2");
            }));

            cases.Add(Case("T-KSN-49", "A Renamed event (a file or folder moved in the entry tree, FP3.10) notifies like RENAME, once for a folder", "KEAn", async (p, server, ct) =>
            {
                await p.RunAsync("SET", "seed", "v").ConfigureAwait(false);
                string containerId;
                using (HttpResponseMessage read = await server.Client.GetAsync("/v1.0/containers/resp13", ct).ConfigureAwait(false))
                using (JsonDocument body = JsonDocument.Parse(await read.Content.ReadAsStringAsync(ct).ConfigureAwait(false)))
                    containerId = body.RootElement.GetProperty("Id").GetString()!;
                server.Server.Events!.Publish(new ObjectEvent { EventType = ObjectEventTypeEnum.Renamed, ContainerId = containerId, ContainerName = "resp13", Key = "docs/final/", PreviousKey = "docs/draft/" });
                Expect(await p.EventsAsync().ConfigureAwait(false), "a folder rename", "KS docs/final/ new", "KE new docs/final/", "KS docs/draft/ rename_from", "KE rename_from docs/draft/", "KS docs/final/ rename_to", "KE rename_to docs/final/");
                List<ObjectEvent> split = RespKeyspaceNotifier.SplitRename(new ObjectEvent { EventType = ObjectEventTypeEnum.Renamed, Key = "b", PreviousKey = "a" });
                Check.Equal("a rename_from b rename_to", split[0].Key + " " + split[0].Command + " " + split[1].Key + " " + split[1].Command, "the two keys of a rename");
                Check.Equal(0, RespKeyspaceNotifier.SplitRename(new ObjectEvent { EventType = ObjectEventTypeEnum.Written, Key = "b" }).Count, "not a rename");
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-KSN-32", "T-KSN-32: A write on one node notifies a subscriber on the other (2N)", async ct =>
            {
                await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SELECT", "13").ConfigureAwait(false);
                    await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(cluster.RespPortB, Db, "KEA", ct).ConfigureAwait(false))
                    {
                        await a.CommandAsync("SET", "warm", "v").ConfigureAwait(false);
                        List<string> warm = await p.WaitForAsync("KE set warm", TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                        Check.True(warm.Contains("KE set warm"), "the first remote event arrives: " + String.Join(", ", warm));
                        await a.CommandAsync("SET", "k", "v").ConfigureAwait(false);
                        await a.CommandAsync("LPUSH", "l", "x").ConfigureAwait(false);
                        List<string> seen = await p.WaitForAsync("KE lpush l", TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                        Expect(seen, "events from node A on node B", "KS k set", "KE set k", "KS l lpush", "KE lpush l");
                        Expect(await p.RunAsync("SET", "own", "v").ConfigureAwait(false), "a local write once (no echo)", "KS own set", "KE set own");
                    }
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(Case("T-KSN-33", "The captured event stream matches Redis 8.12.1 command by command (fixture)", "KEAn", async (p, server, ct) =>
            {
                List<KeyValuePair<string, List<string>>> fixture = Fixture();
                Check.True(fixture.Count > 200, "fixture loaded: " + fixture.Count);
                foreach (KeyValuePair<string, List<string>> step in fixture)
                {
                    RedisScript parsed = RedisScript.Parse(FixtureScript, step.Key);
                    byte[][] args = parsed.Steps[0].Resolve(String.Empty);
                    List<string> actual = await p.RunAsync(args).ConfigureAwait(false);
                    Check.Equal(String.Join(" | ", step.Value), String.Join(" | ", actual), step.Key);
                }
            }));

            cases.Add(Case("T-KSN-34", "Hash field expiry events: hexpire, hpersist, and hdel for a time in the past", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("HSET", "h", "a", "1", "b", "2", "c", "3").ConfigureAwait(false);
                Expect(await p.RunAsync("HEXPIRE", "h", "100", "FIELDS", "2", "a", "b").ConfigureAwait(false), "HEXPIRE", "KS h hexpire", "KE hexpire h");
                Expect(await p.RunAsync("HPERSIST", "h", "FIELDS", "1", "a").ConfigureAwait(false), "HPERSIST", "KS h hpersist", "KE hpersist h");
                Expect(await p.RunAsync("HPERSIST", "h", "FIELDS", "1", "c").ConfigureAwait(false), "HPERSIST with nothing to persist is silent");
                Expect(await p.RunAsync("HEXPIRE", "h", "0", "FIELDS", "1", "b").ConfigureAwait(false), "HEXPIRE 0", "KS h hdel", "KE hdel h");
            }));

            cases.Add(Case("T-KSN-35", "HSETEX and HGETEX notify hset then hexpire, and hexpire or hpersist", "KEA", async (p, server, ct) =>
            {
                Expect(await p.RunAsync("HSETEX", "h", "EX", "100", "FIELDS", "1", "a", "1").ConfigureAwait(false), "HSETEX EX", "KS h hset", "KE hset h", "KS h hexpire", "KE hexpire h");
                Expect(await p.RunAsync("HSETEX", "h", "FIELDS", "1", "b", "2").ConfigureAwait(false), "HSETEX", "KS h hset", "KE hset h");
                Expect(await p.RunAsync("HGETEX", "h", "PERSIST", "FIELDS", "1", "a").ConfigureAwait(false), "HGETEX PERSIST", "KS h hpersist", "KE hpersist h");
                Expect(await p.RunAsync("HGETEX", "h", "EX", "50", "FIELDS", "1", "a").ConfigureAwait(false), "HGETEX EX", "KS h hexpire", "KE hexpire h");
            }));

            cases.Add(Case("T-KSN-36", "Field expiry notifies hexpired, and del when the hash empties", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("HSET", "h", "a", "1").ConfigureAwait(false);
                await p.RunAsync("HPEXPIRE", "h", "30", "FIELDS", "1", "a").ConfigureAwait(false);
                List<string> seen = await p.WaitForAsync("KE del h", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                Expect(seen, "hexpired then del", "KS h hexpired", "KE hexpired h", "KS h del", "KE del h");
            }));

            cases.Add(Case("T-KSN-37", "Consumer-group events: create, setid, createconsumer, delconsumer, destroy", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("XADD", "x", "1-1", "f", "v").ConfigureAwait(false);
                Expect(await p.RunAsync("XGROUP", "CREATE", "x", "g", "0").ConfigureAwait(false), "CREATE", "KS x xgroup-create", "KE xgroup-create x");
                Expect(await p.RunAsync("XGROUP", "SETID", "x", "g", "0").ConfigureAwait(false), "SETID", "KS x xgroup-setid", "KE xgroup-setid x");
                Expect(await p.RunAsync("XGROUP", "CREATECONSUMER", "x", "g", "c").ConfigureAwait(false), "CREATECONSUMER", "KS x xgroup-createconsumer", "KE xgroup-createconsumer x");
                Expect(await p.RunAsync("XGROUP", "CREATECONSUMER", "x", "g", "c").ConfigureAwait(false), "existing consumer is silent");
                Expect(await p.RunAsync("XGROUP", "DELCONSUMER", "x", "g", "c").ConfigureAwait(false), "DELCONSUMER", "KS x xgroup-delconsumer", "KE xgroup-delconsumer x");
                Expect(await p.RunAsync("XGROUP", "DESTROY", "x", "g").ConfigureAwait(false), "DESTROY", "KS x xgroup-destroy", "KE xgroup-destroy x");
                Expect(await p.RunAsync("XGROUP", "CREATE", "nos", "g2", "$", "MKSTREAM").ConfigureAwait(false), "MKSTREAM", "KS nos xgroup-create", "KE xgroup-create nos");
            }));

            cases.Add(Case("T-KSN-38", "XREADGROUP creating a consumer notifies xgroup-createconsumer, a known consumer nothing", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("XADD", "x", "1-1", "f", "v").ConfigureAwait(false);
                await p.RunAsync("XADD", "x", "2-1", "f", "v").ConfigureAwait(false);
                await p.RunAsync("XGROUP", "CREATE", "x", "g", "0").ConfigureAwait(false);
                Expect(await p.RunAsync("XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "x", ">").ConfigureAwait(false), "new consumer", "KS x xgroup-createconsumer", "KE xgroup-createconsumer x");
                Expect(await p.RunAsync("XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "x", ">").ConfigureAwait(false), "known consumer");
                Expect(await p.RunAsync("XACK", "x", "g", "1-1").ConfigureAwait(false), "XACK is silent");
            }));

            cases.Add(Case("T-KSN-39", "XCLAIM and XAUTOCLAIM create their consumer (and notify) even when nothing is claimed", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("XADD", "x", "1-1", "f", "v").ConfigureAwait(false);
                await p.RunAsync("XGROUP", "CREATE", "x", "g", "0").ConfigureAwait(false);
                Expect(await p.RunAsync("XCLAIM", "x", "g", "c1", "0", "9-9").ConfigureAwait(false), "XCLAIM", "KS x xgroup-createconsumer", "KE xgroup-createconsumer x");
                Expect(await p.RunAsync("XAUTOCLAIM", "x", "g", "c2", "0", "0").ConfigureAwait(false), "XAUTOCLAIM", "KS x xgroup-createconsumer", "KE xgroup-createconsumer x");
                Expect(await p.RunAsync("XCLAIM", "x", "g", "c1", "0", "9-9").ConfigureAwait(false), "known consumer");
                string consumers = await p.Commands.CommandAsync("XINFO", "CONSUMERS", "x", "g").ConfigureAwait(false);
                Check.True(consumers.StartsWith("*2\r\n", StringComparison.Ordinal) && consumers.Contains("c1") && consumers.Contains("c2"), "both consumers exist: " + consumers);
            }));

            cases.Add(Case("T-KSN-40", "Time-series rule and delete events name source and destination", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("TS.CREATE", "src").ConfigureAwait(false);
                await p.RunAsync("TS.CREATE", "dst").ConfigureAwait(false);
                Expect(await p.RunAsync("TS.CREATERULE", "src", "dst", "AGGREGATION", "avg", "10").ConfigureAwait(false), "CREATERULE", "KS src ts.createrule:src", "KE ts.createrule:src src", "KS dst ts.createrule:dest", "KE ts.createrule:dest dst");
                Expect(await p.RunAsync("TS.DELETERULE", "src", "dst").ConfigureAwait(false), "DELETERULE", "KS src ts.deleterule:src", "KE ts.deleterule:src src", "KS dst ts.deleterule:dest", "KE ts.deleterule:dest dst");
                Expect(await p.RunAsync("TS.ALTER", "src", "RETENTION", "100").ConfigureAwait(false), "ALTER", "KS src ts.alter", "KE ts.alter src");
                Expect(await p.RunAsync("TS.INCRBY", "src", "1", "TIMESTAMP", "5").ConfigureAwait(false), "INCRBY", "KS src ts.incrby", "KE ts.incrby src");
                Expect(await p.RunAsync("TS.DEL", "src", "0", "10").ConfigureAwait(false), "TS.DEL", "KS src ts.del", "KE ts.del src");
            }));

            cases.Add(Case("T-KSN-41", "RESTORE notifies new and restore, REPLACE notifies new again, and a past TTL notifies del (as Redis 8.12.1)", "KEAn", async (p, server, ct) =>
            {
                await p.RunAsync("SET", "s", "v").ConfigureAwait(false);
                await p.RunAsync("HSET", "h", "f", "v").ConfigureAwait(false);
                byte[] stringPayload = Payload(await p.Commands.CommandAsync("DUMP", "s").ConfigureAwait(false));
                byte[] hashPayload = Payload(await p.Commands.CommandAsync("DUMP", "h").ConfigureAwait(false));
                Expect(await p.RunAsync(Args("RESTORE", "r", "0", stringPayload)).ConfigureAwait(false), "RESTORE a string", "KS r new", "KE new r", "KS r restore", "KE restore r");
                Expect(await p.RunAsync(Args("RESTORE", "r", "0", hashPayload, "REPLACE")).ConfigureAwait(false), "RESTORE REPLACE with a hash", "KS r new", "KE new r", "KS r restore", "KE restore r");
                Expect(await p.RunAsync(Args("RESTORE", "r", "1", stringPayload, "REPLACE", "ABSTTL")).ConfigureAwait(false), "RESTORE REPLACE with a past TTL", "KS r del", "KE del r");
                Expect(await p.RunAsync(Args("RESTORE", "r2", "0", hashPayload)).ConfigureAwait(false), "RESTORE a hash", "KS r2 new", "KE new r2", "KS r2 restore", "KE restore r2");
            }));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-KSN-42", "T-KSN-42: FT.* commands notify nothing themselves; FT.DROPINDEX DD notifies del per document (as Redis 8.12.1)", async ct =>
            {
                // Redis keeps indexes in database 0, so this case uses database 0 with keys and an index of its own.
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
                string ix = "ksn42-" + tag;
                string d1 = "ksn42:" + tag + ":1";
                string d2 = "ksn42:" + tag + ":2";
                await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(server.RespPort, 0, "KEAn", ct).ConfigureAwait(false))
                {
                    try
                    {
                        await p.RunAsync("HSET", d1, "t", "hello").ConfigureAwait(false);
                        await p.RunAsync("HSET", d2, "t", "world").ConfigureAwait(false);
                        Expect(await p.RunAsync("FT.CREATE", ix, "PREFIX", "1", "ksn42:" + tag + ":", "SCHEMA", "t", "TEXT").ConfigureAwait(false), "FT.CREATE");
                        Expect(await p.RunAsync("FT.SEARCH", ix, "hello").ConfigureAwait(false), "FT.SEARCH");
                        Expect(await p.RunAsync("FT.ALIASADD", ix + "-al", ix).ConfigureAwait(false), "FT.ALIASADD");
                        Expect(await p.RunAsync("FT.DICTADD", ix + "-dd", "a").ConfigureAwait(false), "FT.DICTADD");
                        Expect(await p.RunAsync("FT.SYNUPDATE", ix, "g", "a", "b").ConfigureAwait(false), "FT.SYNUPDATE");
                        Expect(await p.RunAsync("FT.ALTER", ix, "SCHEMA", "ADD", "n", "NUMERIC").ConfigureAwait(false), "FT.ALTER");
                        List<string> dropped = await p.RunAsync("FT.DROPINDEX", ix, "DD").ConfigureAwait(false);
                        dropped.Sort(StringComparer.Ordinal);
                        Check.Equal(":0\r\n", await p.Commands.CommandAsync("EXISTS", d1, d2).ConfigureAwait(false), "FT.DROPINDEX DD deleted the documents");
                        Check.Equal("KE del " + d1 + " | KE del " + d2 + " | KS " + d1 + " del | KS " + d2 + " del", String.Join(" | ", dropped), "FT.DROPINDEX DD");
                    }
                    finally
                    {
                        await p.Commands.CommandAsync("FT.DROPINDEX", ix).ConfigureAwait(false);
                        await p.Commands.CommandAsync("FT.DICTDEL", ix + "-dd", "a").ConfigureAwait(false);
                        await p.Commands.CommandAsync("DEL", d1, d2).ConfigureAwait(false);
                    }
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(Case("T-KSN-43", "Member expiry notifies sexpired, and del when the set empties; the Deleted event is named del (as Redis 8.12.1)", "KEA", async (p, server, ct) =>
            {
                using (ObjectEventSubscription sub = server.Server.Events!.Subscribe(new ObjectEventFilter { KeyPrefix = "ksn43", ValueTypes = new List<ValueTypeEnum> { ValueTypeEnum.Set } }))
                {
                    await p.RunAsync("SADD", "ksn43s", "a").ConfigureAwait(false);
                    await p.RunAsync("SPEXPIRE", "ksn43s", "30", "MEMBERS", "1", "a").ConfigureAwait(false);
                    List<string> seen = await p.WaitForAsync("KE del ksn43s", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                    Expect(seen, "sexpired then del", "KS ksn43s sexpired", "KE sexpired ksn43s", "KS ksn43s del", "KE del ksn43s");
                    await ExpectExpiryEventsAsync(sub, "ksn43s", "sexpired").ConfigureAwait(false);
                }
            }));

            cases.Add(Case("T-KSN-44", "Field expiry that empties a hash publishes Modified hexpired then Deleted named del", "KEA", async (p, server, ct) =>
            {
                using (ObjectEventSubscription sub = server.Server.Events!.Subscribe(new ObjectEventFilter { KeyPrefix = "ksn44", ValueTypes = new List<ValueTypeEnum> { ValueTypeEnum.Hash } }))
                {
                    await p.RunAsync("HSET", "ksn44h", "a", "1").ConfigureAwait(false);
                    await p.RunAsync("HPEXPIRE", "ksn44h", "30", "FIELDS", "1", "a").ConfigureAwait(false);
                    await p.WaitForAsync("KE del ksn44h", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                    await ExpectExpiryEventsAsync(sub, "ksn44h", "hexpired").ConfigureAwait(false);
                }
            }));

            cases.Add(Case("T-KSN-45", "A command that meets expired fields or members notifies hexpired or sexpired, then del when the value empties (as Redis 8.12.1)", "KEA", async (p, server, ct) =>
            {
                await p.RunAsync("HSET", "h1", "a", "1").ConfigureAwait(false);
                await p.RunAsync("HSET", "h2", "a", "1").ConfigureAwait(false);
                await p.RunAsync("SADD", "s1", "a").ConfigureAwait(false);
                await p.RunAsync("SADD", "s2", "a").ConfigureAwait(false);
                await p.RunAsync("HPEXPIRE", "h1", "50", "FIELDS", "1", "a").ConfigureAwait(false);
                await p.RunAsync("HPEXPIRE", "h2", "50", "FIELDS", "1", "a").ConfigureAwait(false);
                await p.RunAsync("SPEXPIRE", "s1", "50", "MEMBERS", "1", "a").ConfigureAwait(false);
                await p.RunAsync("SPEXPIRE", "s2", "50", "MEMBERS", "1", "a").ConfigureAwait(false);
                await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(300), ct).ConfigureAwait(false);

                // Whether the command or the sweeper removes them first, the names and their order are the same.
                List<string> seen = await p.RunAsync("HGETDEL", "h1", "FIELDS", "1", "a").ConfigureAwait(false);
                seen.AddRange(await p.RunAsync("HRANDFIELD", "h2").ConfigureAwait(false));
                seen.AddRange(await p.RunAsync("SPOP", "s1").ConfigureAwait(false));
                seen.AddRange(await p.RunAsync("SADD", "s2", "b").ConfigureAwait(false));
                Check.Equal("hexpired del", KeyEvents(seen, "h1"), "HGETDEL of the expired last field: " + String.Join(", ", seen));
                Check.Equal("hexpired del", KeyEvents(seen, "h2"), "HRANDFIELD on a hash whose fields all expired: " + String.Join(", ", seen));
                Check.Equal("sexpired del", KeyEvents(seen, "s1"), "SPOP on a set whose members all expired: " + String.Join(", ", seen));
                Check.Equal("sexpired del sadd", KeyEvents(seen, "s2"), "SADD over a set whose members all expired: " + String.Join(", ", seen));
                Check.Equal(seen.Count, 2 * (KeyEvents(seen, "h1") + " " + KeyEvents(seen, "h2") + " " + KeyEvents(seen, "s1") + " " + KeyEvents(seen, "s2")).Split(' ').Length, "keyspace and keyevent pairs only: " + String.Join(", ", seen));
            }));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-KSN-46", "T-KSN-46: Lazily expired set members notify only when a command names them or works on the whole set; reads stay silent (as Redis 8.12.1)", async ct =>
            {
                if (TestTarget.Current == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable()) return;
                // Active expiry (Memory) and the sweeper (Durable) would remove the members first and notify; this
                // server leaves expired members to the commands, as Redis with active expiry off does.
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
                {
                    s.Storage.Memory.ActiveExpiryIntervalMs = 10000;
                    s.Expiry.SweeperEnabled = false;
                }, ct).ConfigureAwait(false))
                await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(server.RespPort, Db, "KEA", ct).ConfigureAwait(false))
                {
                    // Expected keyevent names per key, captured from Redis 8.12.1 (DEBUG SET-ACTIVE-EXPIRE 0). "Partly"
                    // is s = {m, n, o} with m and o expired, u = {m, n}; "all" is s = {m, o} with both expired; "one" is
                    // s = {m} with m expired.
                    string[][] script = new string[][]
                    {
                        new[] { "partly", "SISMEMBER s n", "s=" },
                        new[] { "partly", "SISMEMBER s m", "s=sexpired" },
                        new[] { "partly", "SMISMEMBER s m o", "s=sexpired sexpired" },
                        new[] { "partly", "SMISMEMBER s m m", "s=sexpired" },
                        new[] { "partly", "SMEMBERS s", "s=" },
                        new[] { "partly", "SCARD s", "s=" },
                        new[] { "partly", "SSCAN s 0", "s=" },
                        new[] { "partly", "SINTER s u", "s=" },
                        new[] { "partly", "SUNION s u", "s=" },
                        new[] { "partly", "SDIFF s u", "s=" },
                        new[] { "partly", "SINTERCARD 2 s u", "s=" },
                        new[] { "partly", "EXISTS s", "s=" },
                        new[] { "partly", "TYPE s", "s=" },
                        new[] { "partly", "STTL s MEMBERS 1 m", "s=" },
                        new[] { "partly", "SPERSIST s MEMBERS 1 m", "s=" },
                        new[] { "partly", "SRANDMEMBER s", "s=sexpired" },
                        new[] { "partly", "SRANDMEMBER s -5", "s=sexpired" },
                        new[] { "partly", "SPOP s 5", "s=sexpired spop del" },
                        new[] { "partly", "SADD s m o", "s=sexpired sadd" },
                        new[] { "partly", "SADD s n", "s=sexpired" },
                        new[] { "partly", "SREM s m o", "s=srem" },
                        new[] { "partly", "SREM s m n", "s=srem" },
                        new[] { "partly", "SMOVE s t m", "s=sexpired", "t=" },
                        new[] { "partly", "SMOVE s t n", "s=srem", "t=sadd" },
                        new[] { "partly", "SINTERSTORE d s u", "s=sexpired", "d=sinterstore" },
                        new[] { "all", "SISMEMBER s m", "s=sexpired" },
                        new[] { "all", "SMISMEMBER s m o", "s=sexpired del" },
                        new[] { "all", "SCARD s", "s=" },
                        new[] { "all", "SMEMBERS s", "s=" },
                        new[] { "all", "SADD s m o", "s=sexpired del sadd" },
                        new[] { "all", "SREM s m o", "s=srem del" },
                        new[] { "all", "SREM s m", "s=srem" },
                        new[] { "all", "SMOVE s t m", "s=sexpired", "t=" },
                        new[] { "all", "SRANDMEMBER s -3", "s=sexpired del" },
                        new[] { "all", "SPOP s 1", "s=sexpired del" },
                        new[] { "all", "SUNIONSTORE d s", "s=sexpired del", "d=" },
                        new[] { "one", "SISMEMBER s m", "s=del" },
                        new[] { "one", "SMOVE s t m", "s=del", "t=" },
                        new[] { "one", "SCARD s", "s=" },
                    };

                    List<string> failures = new List<string>();
                    foreach (string[] step in script)
                    {
                        await p.Commands.CommandAsync("DEL", "s", "t", "d", "u").ConfigureAwait(false);
                        if (step[0] == "partly")
                        {
                            await p.Commands.CommandAsync("SADD", "s", "m", "n", "o").ConfigureAwait(false);
                            await p.Commands.CommandAsync("SADD", "u", "m", "n").ConfigureAwait(false);
                            await p.Commands.CommandAsync("SPEXPIRE", "s", "40", "MEMBERS", "2", "m", "o").ConfigureAwait(false);
                        }
                        else if (step[0] == "all")
                        {
                            await p.Commands.CommandAsync("SADD", "s", "m", "o").ConfigureAwait(false);
                            await p.Commands.CommandAsync("SPEXPIRE", "s", "40", "MEMBERS", "2", "m", "o").ConfigureAwait(false);
                        }
                        else
                        {
                            await p.Commands.CommandAsync("SADD", "s", "m").ConfigureAwait(false);
                            await p.Commands.CommandAsync("SPEXPIRE", "s", "40", "MEMBERS", "1", "m").ConfigureAwait(false);
                        }

                        await p.EventsAsync().ConfigureAwait(false);
                        await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(100), ct).ConfigureAwait(false);
                        List<string> seen = await p.RunAsync(step[1].Split(' ')).ConfigureAwait(false);
                        for (int i = 2; i < step.Length; i++)
                        {
                            string key = step[i].Substring(0, step[i].IndexOf('='));
                            string expected = step[i].Substring(key.Length + 1);
                            string actual = KeyEvents(seen, key);
                            if (actual != expected) failures.Add(step[0] + " " + step[1] + " on " + key + ": expected [" + expected + "], got [" + actual + "]");
                        }
                    }

                    Check.True(failures.Count == 0, String.Join("; ", failures));

                    // SREM counts expired members it names, as Redis does.
                    await p.Commands.CommandAsync("DEL", "s").ConfigureAwait(false);
                    await p.Commands.CommandAsync("SADD", "s", "m", "n", "o").ConfigureAwait(false);
                    await p.Commands.CommandAsync("SPEXPIRE", "s", "40", "MEMBERS", "2", "m", "o").ConfigureAwait(false);
                    await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(100), ct).ConfigureAwait(false);
                    Check.Equal(":2\r\n", await p.Commands.CommandAsync("SREM", "s", "m", "n", "z").ConfigureAwait(false), "SREM of an expired and a live member");
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-KSN-47", "T-KSN-47: Lazily expired hash fields notify only when a command names them; whole-hash reads stay silent (as Redis 8.12.1)", async ct =>
            {
                if (TestTarget.Current == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable()) return;
                // Active expiry (Memory) and the sweeper (Durable) would remove the fields first and notify; this
                // server leaves expired fields to the commands, as Redis with active expiry off does.
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
                {
                    s.Storage.Memory.ActiveExpiryIntervalMs = 10000;
                    s.Expiry.SweeperEnabled = false;
                }, ct).ConfigureAwait(false))
                await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(server.RespPort, Db, "KEA", ct).ConfigureAwait(false))
                {
                    // Expected keyevent names per key, captured from Redis 8.12.1 (DEBUG SET-ACTIVE-EXPIRE 0). "Partly"
                    // is h = {a, b, c} with a and c expired; "all" is h = {a, c} with both expired; "one" is h = {a}
                    // with a expired.
                    string[][] script = new string[][]
                    {
                        new[] { "partly", "HGET h b", "h=" },
                        new[] { "partly", "HGET h a", "h=hexpired" },
                        new[] { "partly", "HMGET h a c", "h=hexpired" },
                        new[] { "partly", "HEXISTS h a", "h=hexpired" },
                        new[] { "partly", "HSTRLEN h a", "h=hexpired" },
                        new[] { "partly", "HGETALL h", "h=" },
                        new[] { "partly", "HKEYS h", "h=" },
                        new[] { "partly", "HVALS h", "h=" },
                        new[] { "partly", "HLEN h", "h=" },
                        new[] { "partly", "HSCAN h 0", "h=" },
                        new[] { "partly", "HTTL h FIELDS 1 a", "h=" },
                        new[] { "partly", "EXISTS h", "h=" },
                        new[] { "partly", "TYPE h", "h=" },
                        new[] { "partly", "HRANDFIELD h", "h=hexpired" },
                        new[] { "partly", "HGETDEL h FIELDS 2 a c", "h=hexpired" },
                        new[] { "partly", "HGETDEL h FIELDS 1 a", "h=hexpired" },
                        new[] { "partly", "HGETEX h FIELDS 2 a c", "h=hexpired" },
                        new[] { "partly", "HINCRBY h a 1", "h=hexpired hincrby" },
                        new[] { "partly", "HINCRBYFLOAT h a 1", "h=hexpired hincrbyfloat" },
                        new[] { "partly", "HSETNX h a 5", "h=hexpired hset" },
                        new[] { "partly", "HSET h a 9", "h=hset" },
                        new[] { "partly", "HDEL h a", "h=hdel" },
                        new[] { "partly", "HDEL h a c", "h=hdel" },
                        new[] { "partly", "HGETDEL h FIELDS 3 a b c", "h=hexpired hdel del" },
                        new[] { "all", "HGET h a", "h=hexpired" },
                        new[] { "all", "HMGET h a c", "h=hexpired del" },
                        new[] { "all", "HGETALL h", "h=" },
                        new[] { "all", "HLEN h", "h=" },
                        new[] { "all", "HGETDEL h FIELDS 2 a c", "h=hexpired del" },
                        new[] { "all", "HGETDEL h FIELDS 1 a", "h=hexpired" },
                        new[] { "all", "HGETEX h FIELDS 2 a c", "h=hexpired del" },
                        new[] { "all", "HRANDFIELD h", "h=hexpired del" },
                        new[] { "all", "HDEL h a", "h=hdel" },
                        new[] { "all", "HDEL h a c", "h=hdel del" },
                        new[] { "all", "HINCRBY h a 1", "h=hexpired hincrby" },
                        new[] { "all", "HSET h a 9", "h=hset" },
                        new[] { "one", "HGET h a", "h=del" },
                        new[] { "one", "HMGET h a", "h=del" },
                        new[] { "one", "HEXISTS h a", "h=del" },
                        new[] { "one", "HSTRLEN h a", "h=del" },
                        new[] { "one", "HINCRBY h a 1", "h=del hincrby" },
                        new[] { "one", "HSETNX h a 5", "h=del hset" },
                        new[] { "one", "HGETDEL h FIELDS 1 a", "h=hexpired del" },
                        new[] { "one", "HGETEX h FIELDS 1 a", "h=hexpired del" },
                        new[] { "one", "HGETALL h", "h=" },
                        new[] { "one", "HSET h a 5", "h=hset" },
                    };

                    List<string> failures = new List<string>();
                    foreach (string[] step in script)
                    {
                        await p.Commands.CommandAsync("DEL", "h").ConfigureAwait(false);
                        if (step[0] == "partly")
                        {
                            await p.Commands.CommandAsync("HSET", "h", "a", "1", "b", "2", "c", "3").ConfigureAwait(false);
                            await p.Commands.CommandAsync("HPEXPIRE", "h", "40", "FIELDS", "2", "a", "c").ConfigureAwait(false);
                        }
                        else if (step[0] == "all")
                        {
                            await p.Commands.CommandAsync("HSET", "h", "a", "1", "c", "3").ConfigureAwait(false);
                            await p.Commands.CommandAsync("HPEXPIRE", "h", "40", "FIELDS", "2", "a", "c").ConfigureAwait(false);
                        }
                        else
                        {
                            await p.Commands.CommandAsync("HSET", "h", "a", "1").ConfigureAwait(false);
                            await p.Commands.CommandAsync("HPEXPIRE", "h", "40", "FIELDS", "1", "a").ConfigureAwait(false);
                        }

                        await p.EventsAsync().ConfigureAwait(false);
                        await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(100), ct).ConfigureAwait(false);
                        List<string> seen = await p.RunAsync(step[1].Split(' ')).ConfigureAwait(false);
                        for (int i = 2; i < step.Length; i++)
                        {
                            string key = step[i].Substring(0, step[i].IndexOf('='));
                            string expected = step[i].Substring(key.Length + 1);
                            string actual = KeyEvents(seen, key);
                            if (actual != expected) failures.Add(step[0] + " " + step[1] + " on " + key + ": expected [" + expected + "], got [" + actual + "]");
                        }
                    }

                    Check.True(failures.Count == 0, String.Join("; ", failures));

                    // HDEL counts expired fields it names, as Redis does.
                    await p.Commands.CommandAsync("DEL", "h").ConfigureAwait(false);
                    await p.Commands.CommandAsync("HSET", "h", "a", "1", "b", "2", "c", "3").ConfigureAwait(false);
                    await p.Commands.CommandAsync("HPEXPIRE", "h", "40", "FIELDS", "2", "a", "c").ConfigureAwait(false);
                    await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(100), ct).ConfigureAwait(false);
                    Check.Equal(":2\r\n", await p.Commands.CommandAsync("HDEL", "h", "a", "b", "z").ConfigureAwait(false), "HDEL of an expired and a live field");
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-KSN-48", "T-KSN-48: HSET and the HEXPIRE family treat an expired field not yet removed as present: replies, events, and the field afterwards, in RESP2 and RESP3 (as Redis 8.12.1)", async ct =>
            {
                if (TestTarget.Current == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable()) return;
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
                {
                    s.Storage.Memory.ActiveExpiryIntervalMs = 10000;
                    s.Expiry.SweeperEnabled = false;
                }, ct).ConfigureAwait(false))
                await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(server.RespPort, Db, "KEA", ct).ConfigureAwait(false))
                {
                    // Captured from Redis 8.12.1 (DEBUG SET-ACTIVE-EXPIRE 0): shape, command, reply, keyevent names,
                    // then HGET h a afterwards (null when the field is gone or still expired). "Partly" is
                    // h = {a, b, c} with a and c expired; "one" is h = {a} with a expired. HSET overwrites an expired
                    // field without counting it as new; the HEXPIRE family revives it (1), deletes it (2), or compares
                    // its past expiry (NX and LT reply 0); HPERSIST and HTTL see it as missing (-2).
                    string[][] script = new string[][]
                    {
                        new[] { "partly", "HSET h a 9", ":0", "hset", "9" },
                        new[] { "partly", "HSET h a 9 d 1", ":1", "hset", "9" },
                        new[] { "partly", "HSET h a 9 c 8", ":0", "hset", "9" },
                        new[] { "partly", "HSET h a 8 a 9", ":0", "hset", "9" },
                        new[] { "partly", "HMSET h a 9", "+OK", "hset", "9" },
                        new[] { "one", "HSET h a 9", ":0", "hset", "9" },
                        new[] { "one", "HSET h a 9 d 1", ":1", "hset", "9" },
                        new[] { "partly", "HEXPIRE h 100 FIELDS 1 a", "*1 :1", "hexpire", "1" },
                        new[] { "partly", "HEXPIRE h 100 FIELDS 2 a c", "*2 :1 :1", "hexpire", "1" },
                        new[] { "partly", "HEXPIRE h 100 FIELDS 2 a z", "*2 :1 :-2", "hexpire", "1" },
                        new[] { "partly", "HEXPIRE h 100 NX FIELDS 1 a", "*1 :0", "", null! },
                        new[] { "partly", "HEXPIRE h 100 XX FIELDS 1 a", "*1 :1", "hexpire", "1" },
                        new[] { "partly", "HEXPIRE h 100 GT FIELDS 1 a", "*1 :1", "hexpire", "1" },
                        new[] { "partly", "HEXPIRE h 100 LT FIELDS 1 a", "*1 :0", "", null! },
                        new[] { "partly", "HPEXPIRE h 100000 FIELDS 1 a", "*1 :1", "hexpire", "1" },
                        new[] { "partly", "HEXPIREAT h 9999999999 FIELDS 1 a", "*1 :1", "hexpire", "1" },
                        new[] { "partly", "HPEXPIREAT h 9999999999000 FIELDS 1 a", "*1 :1", "hexpire", "1" },
                        new[] { "partly", "HEXPIRE h 0 FIELDS 1 a", "*1 :2", "hdel", null! },
                        new[] { "partly", "HEXPIRE h 0 FIELDS 2 a c", "*2 :2 :2", "hdel", null! },
                        new[] { "partly", "HEXPIREAT h 1 FIELDS 1 a", "*1 :2", "hdel", null! },
                        new[] { "partly", "HPERSIST h FIELDS 1 a", "*1 :-2", "", null! },
                        new[] { "partly", "HTTL h FIELDS 1 a", "*1 :-2", "", null! },
                        new[] { "partly", "HPTTL h FIELDS 1 a", "*1 :-2", "", null! },
                        new[] { "partly", "HEXPIRETIME h FIELDS 1 a", "*1 :-2", "", null! },
                        new[] { "partly", "HPEXPIRETIME h FIELDS 1 a", "*1 :-2", "", null! },
                        new[] { "one", "HEXPIRE h 100 FIELDS 1 a", "*1 :1", "hexpire", "1" },
                        new[] { "one", "HEXPIRE h 100 FIELDS 2 a z", "*2 :1 :-2", "hexpire", "1" },
                        new[] { "one", "HEXPIRE h 100 LT FIELDS 1 a", "*1 :0", "", null! },
                        new[] { "one", "HEXPIRE h 0 FIELDS 1 a", "*1 :2", "hdel del", null! },
                        new[] { "one", "HPERSIST h FIELDS 1 a", "*1 :-2", "", null! },
                    };

                    List<string> failures = new List<string>();
                    foreach (int protocol in new[] { 2, 3 })
                    {
                        await p.Commands.CommandAsync("HELLO", protocol.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        foreach (string[] step in script)
                        {
                            await p.Commands.CommandAsync("DEL", "h").ConfigureAwait(false);
                            if (step[0] == "partly")
                            {
                                await p.Commands.CommandAsync("HSET", "h", "a", "1", "b", "2", "c", "3").ConfigureAwait(false);
                                await p.Commands.CommandAsync("HPEXPIRE", "h", "40", "FIELDS", "2", "a", "c").ConfigureAwait(false);
                            }
                            else
                            {
                                await p.Commands.CommandAsync("HSET", "h", "a", "1").ConfigureAwait(false);
                                await p.Commands.CommandAsync("HPEXPIRE", "h", "40", "FIELDS", "1", "a").ConfigureAwait(false);
                            }

                            await p.EventsAsync().ConfigureAwait(false);
                            await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(100), ct).ConfigureAwait(false);
                            string label = "RESP" + protocol + " " + step[0] + " " + step[1];
                            string reply = await p.Commands.CommandAsync(step[1].Split(' ')).ConfigureAwait(false);
                            string expectedReply = step[2].Replace(" ", "\r\n", StringComparison.Ordinal) + "\r\n";
                            if (reply != expectedReply) failures.Add(label + ": reply " + reply.Replace("\r\n", " ", StringComparison.Ordinal).Trim() + ", expected " + step[2]);
                            string events = KeyEvents(await p.EventsAsync().ConfigureAwait(false), "h");
                            if (events != step[3]) failures.Add(label + ": events [" + events + "], expected [" + step[3] + "]");
                            string value = await p.Commands.CommandAsync("HGET", "h", "a").ConfigureAwait(false);
                            string expectedValue = step[4] == null
                                ? (protocol == 3 ? "_\r\n" : "$-1\r\n")
                                : "$" + step[4].Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + step[4] + "\r\n";
                            if (value != expectedValue) failures.Add(label + ": HGET h a " + value.Replace("\r\n", " ", StringComparison.Ordinal).Trim() + ", expected " + (step[4] ?? "null"));
                        }
                    }

                    Check.True(failures.Count == 0, String.Join("; ", failures));
                }
            }));

            return new TestSuiteDescriptor(SuiteId, "RESP keyspace notifications (T-KSN)", cases);
        }

        #endregion

        #region Private-Methods

        private static void AddClassCase(List<TestCaseDescriptor> cases, string id, string flag, string what, params string[] expected)
        {
            cases.Add(Case(id, "Class " + flag + " gates " + what + " events", "E" + flag, async (p, server, ct) =>
            {
                string[][] script = new string[][]
                {
                    new[] { "SET", "s", "v" },
                    new[] { "APPEND", "s", "w" },
                    new[] { "EXPIRE", "s", "100" },
                    new[] { "LPUSH", "l", "a" },
                    new[] { "DEL", "l" },
                    new[] { "LPUSH", "l", "a" },
                    new[] { "SADD", "st", "a" },
                    new[] { "HSET", "h", "f", "v" },
                    new[] { "ZADD", "z", "1", "a" },
                    new[] { "XADD", "x", "1-1", "f", "v" },
                    new[] { "JSON.SET", "j", "$", "1" },
                    new[] { "TS.CREATE", "ts" }
                };
                foreach (string[] cmd in script) await p.Commands.CommandAsync(cmd).ConfigureAwait(false);
                Expect(await p.EventsAsync().ConfigureAwait(false), "only " + what, expected);
            }));
        }

        private static byte[] Payload(string bulk)
        {
            int nl = bulk.IndexOf("\r\n", StringComparison.Ordinal);
            int length = Int32.Parse(bulk.Substring(1, nl - 1), CultureInfo.InvariantCulture);
            return Encoding.Latin1.GetBytes(bulk.Substring(nl + 2, length));
        }

        private static byte[][] Args(string command, string key, string ttl, byte[] payload, params string[] options)
        {
            byte[][] args = new byte[4 + options.Length][];
            args[0] = Encoding.UTF8.GetBytes(command);
            args[1] = Encoding.UTF8.GetBytes(key);
            args[2] = Encoding.UTF8.GetBytes(ttl);
            args[3] = payload;
            for (int i = 0; i < options.Length; i++) args[4 + i] = Encoding.UTF8.GetBytes(options[i]);
            return args;
        }

        private static TestCaseDescriptor Case(string id, string name, string? flags, Func<KeyspaceProbe, RestTestServer, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(server.RespPort, Db, flags ?? String.Empty, ct).ConfigureAwait(false))
                {
                    await p.Commands.CommandAsync("FLUSHDB").ConfigureAwait(false);
                    await p.Subscriber.DrainAsync(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
                    try
                    {
                        await body(p, server, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await p.Commands.CommandAsync("FLUSHDB").ConfigureAwait(false);
                    }
                }
            }, skipReason: skip);
        }

        private static async Task PutSettingsAsync(RestTestServer server, string json, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "/v1.0/admin/settings"))
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                HttpResponseMessage response = await server.Client.SendAsync(request, ct).ConfigureAwait(false);
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.True(response.IsSuccessStatusCode && text.Contains("Resp.NotifyKeyspaceEvents", StringComparison.Ordinal), "settings PUT applied live: " + text);
            }
        }

        /// <summary>
        /// The keyevent names published for one key, in order, separated by spaces.
        /// </summary>
        private static string KeyEvents(List<string> events, string key)
        {
            List<string> names = new List<string>();
            foreach (string line in events)
            {
                if (!line.StartsWith("KE ", StringComparison.Ordinal) || !line.EndsWith(" " + key, StringComparison.Ordinal)) continue;
                names.Add(line.Substring(3, line.Length - 4 - key.Length));
            }
            return String.Join(" ", names);
        }

        /// <summary>
        /// Expect Modified with the expiry event name, then Deleted named del, for one key.
        /// </summary>
        private static async Task ExpectExpiryEventsAsync(ObjectEventSubscription sub, string key, string expiredName)
        {
            List<string> seen = new List<string>();
            while (true)
            {
                ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub).ConfigureAwait(false);
                if (evt == null) break;
                if (evt.Key != key) continue;
                seen.Add(evt.EventType + ":" + (evt.Command ?? "(null)"));
                if (evt.EventType == ObjectEventTypeEnum.Deleted) break;
            }
            Check.True(seen.Count >= 2 && seen[seen.Count - 2] == "Modified:" + expiredName && seen[seen.Count - 1] == "Deleted:del", "Modified " + expiredName + " then Deleted del: " + String.Join(", ", seen));
        }

        private static void Expect(List<string> actual, string what, params string[] expected)
        {
            Check.Equal(String.Join(" | ", expected), String.Join(" | ", actual), what);
        }

        private static List<KeyValuePair<string, List<string>>> Fixture()
        {
            List<KeyValuePair<string, List<string>>> steps = new List<KeyValuePair<string, List<string>>>();
            Assembly assembly = typeof(RespKeyspaceSuite).Assembly;
            using (Stream? stream = assembly.GetManifestResourceStream("Fixtures/keyspace/redis_keyspace_KEAn.txt"))
            {
                if (stream == null) throw new InvalidOperationException("keyspace fixture missing");
                using (StreamReader reader = new StreamReader(stream))
                {
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        if (line.StartsWith("> ", StringComparison.Ordinal)) steps.Add(new KeyValuePair<string, List<string>>(line.Substring(2), new List<string>()));
                        else steps[steps.Count - 1].Value.Add(line);
                    }
                }
            }
            return steps;
        }

        #endregion
    }
}
