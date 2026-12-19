namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Host;
    using Touchstone.Core;

    /// <summary>
    /// <c>EVAL</c>, <c>EVALSHA</c>, their read-only forms, and <c>SCRIPT</c> over RESP (E6, E7, E9), compared with Redis where it
    /// can answer the same question.
    /// </summary>
    public static class RespScriptSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that Memory mode skips.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-EVAL-44", "Durable only (PostgreSQL locks)" },
            { "T-EVAL-45", "Durable only (key locks)" },
            { "T-EVAL-20", "Durable only (two nodes)" },
            { "T-EVAL-21", "Durable only (two nodes)" },
            { "T-EVAL-22", "Durable only (rollback)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "RespScript";
        private const string Busy = "BUSY Redis is busy running a script. You can only call SCRIPT KILL or SHUTDOWN NOSAVE.\r\n";
        private const string Endless = "while true do end";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            Parity(cases, "T-EVAL-01", "Parity: arguments of EVAL and EVALSHA", @"
a EVAL
a EVAL x
a EVAL 'return 1'
a EVAL 'return 1' 0 a b
a EVAL 'return 1' 1
a EVAL 'return 1' -1
a EVAL 'return 1' x
a EVAL 'return 1' 1.5
a EVAL 'return 1' 99999999999999999999
a EVAL 'return 1' "" 1""
a EVAL 'bad syntax' -1
a EVAL 'bad syntax here' 0
a EVAL '' 0
a EVAL 'return {KEYS[1], KEYS[2], ARGV[1], #KEYS, #ARGV}' 2 a b c d
a EVALSHA x 0
a EVALSHA ffffffffffffffffffffffffffffffffffffffff 0
a EVALSHA ffffffffffffffffffffffffffffffffffffffff -1
a EVALSHA ffffffffffffffffffffffffffffffffffffffff 5
a EVALSHA zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz 0
a EVALSHA_RO abc 0
");
            Parity(cases, "T-EVAL-02", "Parity: SCRIPT LOAD, EXISTS, FLUSH, and EVALSHA", @"
a SCRIPT
a SCRIPT LOAD
a SCRIPT LOAD 'return 1'
a SCRIPT LOAD 'return 1' x
a SCRIPT LOAD 'bad syn'
a SCRIPT LOAD ""#!lua name=x\nreturn 1""
a EVALSHA e0e1f9fabfc9d4800c877a703b823ac0578ff8db 0
a EVALSHA E0E1F9FABFC9D4800C877A703B823AC0578FF8DB 0 x
a SCRIPT EXISTS
a SCRIPT EXISTS e0e1f9fabfc9d4800c877a703b823ac0578ff8db E0E1F9FABFC9D4800C877A703B823AC0578FF8DB nope
a SCRIPT FLUSH x
a SCRIPT FLUSH async
a SCRIPT EXISTS e0e1f9fabfc9d4800c877a703b823ac0578ff8db
a EVALSHA e0e1f9fabfc9d4800c877a703b823ac0578ff8db 0
a SCRIPT FLUSH sync
a SCRIPT FLUSH sync x
a SCRIPT FLUSH
a SCRIPT KILL
a SCRIPT DEBUG no
a SCRIPT DEBUG x
a SCRIPT DEBUG
a SCRIPT HELP
a SCRIPT nope
");
            Parity(cases, "T-EVAL-03", "Parity: read-only forms and flags", @"
a EVAL_RO 'return redis.call(""set"", KEYS[1], 1)' 1 {p}a
a EVAL_RO 'return redis.call(""get"", KEYS[1])' 1 {p}a
a EVAL_RO ""#!lua\nreturn 1"" 0
a EVAL_RO ""#!lua flags=no-writes\nreturn 1"" 0
a EVAL ""#!lua flags=no-writes\nreturn redis.call('set', 'a', 1)"" 0
a EVAL ""#!lua flags=what\nreturn 1"" 0
a SCRIPT LOAD 'return redis.call(""set"", KEYS[1], 1)'
a EVALSHA_RO d8f2fad9f8e86a53d2a6ebd960b33c4972cacc37 1 {p}a
");
            Parity(cases, "T-EVAL-04", "Parity: COMMAND and CONFIG know scripts", @"
a COMMAND INFO eval eval_ro evalsha evalsha_ro script|load script|kill
a COMMAND DOCS eval eval_ro evalsha evalsha_ro
a COMMAND GETKEYS eval 'return 1' 2 a b c
a COMMAND GETKEYS eval 'return 1' 0 a
a COMMAND GETKEYSANDFLAGS eval 'return 1' 1 a b
a COMMAND GETKEYSANDFLAGS eval_ro 'return 1' 1 a b
a CONFIG GET lua-time-limit
a CONFIG GET lua*
a CONFIG GET busy-reply-threshold
a CONFIG SET lua-time-limit 1234
a CONFIG GET busy*
a CONFIG SET lua-time-limit -1
a CONFIG SET lua-time-limit x
a CONFIG SET busy-reply-threshold 5000 lua-time-limit 1
a CONFIG SET busy-reply-threshold 5000
");
            Parity(cases, "T-EVAL-05", "Parity: scripts in MULTI", @"
a SCRIPT FLUSH
a MULTI
a SET {p}a 1
a EVAL 'return {redis.call(""incr"", KEYS[1]), redis.call(""get"", KEYS[1])}' 1 {p}a
a EVAL 'redis.call(""incr"", KEYS[1]) return redis.call(""lpush"", KEYS[1], 1)' 1 {p}a
a EVAL 'bad syntax' 0
a EVALSHA ffffffffffffffffffffffffffffffffffffffff 0
a EVAL 'return 1' -1
a GET {p}a
a EXEC
a MULTI
a EVAL x
a EXEC
a WATCH {p}a
b EVAL 'return redis.call(""incr"", KEYS[1])' 1 {p}a
a MULTI
a EVAL 'return 1' 0
a EXEC
a MULTI
a EVAL 'return redis.call(""select"", 5)' 0
a EVAL 'return redis.call(""get"", KEYS[1])' 1 {p}a
a EXEC
");
            Parity(cases, "T-EVAL-06", "Parity: SCRIPT LOAD and EVALSHA in one MULTI", @"
a SCRIPT FLUSH
a MULTI
a EVALSHA e0e1f9fabfc9d4800c877a703b823ac0578ff8db 0
a SCRIPT LOAD 'return 1'
a EVALSHA e0e1f9fabfc9d4800c877a703b823ac0578ff8db 0
a EVAL 'return 2' 0
a EVALSHA 7f923f79fe76194c868d7e1d0820de36700eb649 0
a EXEC
a EVALSHA e0e1f9fabfc9d4800c877a703b823ac0578ff8db 0
a MULTI
a SCRIPT FLUSH
a EVALSHA e0e1f9fabfc9d4800c877a703b823ac0578ff8db 0
a EXEC
");
            Parity(cases, "T-EVAL-07", "Parity: PUBLISH in a script", @"
b SEND SUBSCRIBE {p}ch
b READ
c SEND PSUBSCRIBE {p}c*
c READ
a EVAL 'return {redis.call(""publish"", KEYS[1], ""one""), redis.call(""publish"", KEYS[1], ""two"")}' 1 {p}ch
b READ
b READ
c READ
c READ
a EVAL 'redis.call(""publish"", KEYS[1], ""three"") return redis.call(""nosuch"")' 1 {p}ch
b READ
a MULTI
a EVAL 'return redis.call(""publish"", KEYS[1], ""four"")' 1 {p}ch
a EXEC
b READ
b QUIET
");
            Parity(cases, "T-EVAL-08", "Parity: blocked clients and scripts", @"
b SEND BLPOP {p}l 0
SLEEP 200
a EVAL 'redis.call(""rpush"", KEYS[1], ""x"") return redis.call(""lpop"", KEYS[1])' 1 {p}l
b QUIET
a EVAL 'redis.call(""rpush"", KEYS[1], ""y"", ""z"") return redis.call(""llen"", KEYS[1])' 1 {p}l
b READ
a LRANGE {p}l 0 -1
a EVAL 'return redis.call(""blpop"", KEYS[1], 0)' 1 {p}none
a EVAL 'redis.call(""xadd"", KEYS[1], ""1-1"", ""a"", ""b"") return redis.call(""xread"", ""block"", ""0"", ""streams"", KEYS[1], ""$"")' 1 {p}x
");
            Parity(cases, "T-EVAL-09", "Parity: replies in RESP2 and RESP3, and database selection", @"
a EVAL 'return {1, 2.9, ""x"", false, true, {ok=""fine""}, {err=""My error""}, {1, nil, 3}}' 0
a EVAL 'redis.setresp(3) return {true, false, {double=1.5}, {map={a=1}}, {set={a=true}}, {big_number=""123""}}' 0
a EVAL 'return redis.error_reply(""MY"")' 0
a EVAL 'redis.call(""hset"", KEYS[1], ""f"", ""v"") return redis.call(""hgetall"", KEYS[1])' 1 {p}h
a EVAL 'redis.call(""select"", 4) return redis.call(""set"", KEYS[1], ""four"")' 1 {p}s
a GET {p}s
a SELECT 4
a GET {p}s
a DEL {p}s
");
            Parity(cases, "T-EVAL-10", "Parity: SCRIPT KILL", @"
a CONFIG SET busy-reply-threshold 200
b SEND EVAL ""local a = 1\nwhile true do end"" 0
SLEEP 500
a SCRIPT KILL
b READ
b SEND EVAL 'while true do pcall(function() while true do end end) end' 0
SLEEP 500
a SCRIPT KILL
b READ
a SCRIPT KILL
a GET {p}a
a CONFIG SET busy-reply-threshold 5000
");

            Parity(cases, "T-EVAL-19", "Parity: keyspace notifications of a script", @"
a CONFIG SET notify-keyspace-events KEA
b SEND SUBSCRIBE __keyspace@9__:{p}a __keyspace@9__:{p}b
b READ
b READ
a EVAL 'redis.call(""set"", KEYS[1], 1) redis.call(""incr"", KEYS[1]) redis.call(""rename"", KEYS[1], KEYS[2]) redis.call(""expire"", KEYS[2], 100) return redis.call(""del"", KEYS[2])' 2 {p}a {p}b
b READ
b READ
b READ
b READ
b READ
b READ
a EVAL 'redis.call(""set"", KEYS[1], 1) return redis.call(""incr"", KEYS[1], ""x"")' 1 {p}a
b READ
b QUIET
a MULTI
a SET {p}a 1
a LPUSH {p}b x
a SET {p}a 2
a DEL {p}b
a EXEC
b READ
b READ
b READ
b READ
b QUIET
a CONFIG SET notify-keyspace-events """"
");

            cases.Add(Pepper("T-EVAL-11", "BUSY answers in Memory mode, waiting in Durable mode, and other containers are not affected", BusyAsync));
            cases.Add(Pepper("T-EVAL-12", "SCRIPT KILL after a write: refused in Memory mode, undone in Durable mode", KillAfterWriteAsync));
            cases.Add(Pepper("T-EVAL-13", "A script ends when its client disconnects, unless it has writes that Memory mode cannot undo", DisconnectAsync));
            cases.Add(Pepper("T-EVAL-14", "Time, memory, and command limits answer an error and leave the connection usable", LimitsAsync));
            cases.Add(Pepper("T-EVAL-15", "INFO counts scripts and the commands in them", InfoAsync));
            cases.Add(Pepper("T-EVAL-16", "Counters in scripts and plain commands from many connections end exact", CountersAsync));
            cases.Add(Pepper("T-EVAL-17", "The cache keeps its limit and loaded scripts", CacheAsync));
            cases.Add(Pepper("T-EVAL-18", "A script stopped at its limit inside MULTI", LimitInMultiAsync));
            cases.Add(Pepper("T-EVAL-23", "A client that leaves during EXEC never leaves half a transaction", DisconnectInMultiAsync));
            cases.Add(Pepper("T-EVAL-24", "Metrics by outcome and one span, without script text, keys, or arguments", TelemetryAsync));
            cases.Add(Pepper("T-EVAL-25", "A script without a time limit", NoTimeLimitAsync));
            cases.Add(Pepper("T-EVAL-26", "Each write of a script keeps a version in a versioned container", VersionedAsync));
            cases.Add(Pepper("T-EVAL-40", "Error codes that scripts make up are limited, and other text is not kept", ErrorCodesAsync));
            cases.Add(Pepper("T-EVAL-41", "The cache counts nested functions", NestedSizeAsync));
            cases.Add(Pepper("T-EVAL-42", "The time limit and SCRIPT KILL stop a loop of slow commands", SlowCommandsAsync));
            cases.Add(Pepper("T-EVAL-43", "The scripts of one transaction share one time limit, and a kill stops them all", TransactionLimitAsync));
            cases.Add(Pepper("T-EVAL-44", "One script cannot use all of PostgreSQL's locks", LockShareAsync));
            cases.Add(Pepper("T-EVAL-45", "A script that waits for a lock gives up its slot when the client leaves", AbandonAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-EVAL-46", "T-EVAL-46: Log messages, replies, and compiled scripts of a transaction have limits", AccountingAsync));
            cases.Add(Pepper("T-EVAL-20", "A script loaded on one node runs on the other, and a flush reaches both", TwoNodesAsync));
            cases.Add(Pepper("T-EVAL-21", "SCRIPT KILL on one node stops a script on the other", KillOnOtherNodeAsync));
            cases.Add(Pepper("T-EVAL-22", "A message of a script that is undone is never sent", UndonePublishAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-EVAL-30", "T-EVAL-30: With scripts off every script command is unknown", OffAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-EVAL-31", "T-EVAL-31: Slots: limits, turns between scopes, waiting time, and cancellation", AdmissionAsync));

            return new TestSuiteDescriptor(SuiteId, "Scripts over RESP (T-EVAL)", cases);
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
                await body(server, "eval" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":", ct).ConfigureAwait(false);
            }, skipReason: skip);
        }

        private static async Task<RespPushClient> ConnectAsync(int port, CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "9").ConfigureAwait(false);
            return client;
        }

        private static async Task BusyAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient runner = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using RespPushClient elsewhere = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using RespPushClient killer = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await elsewhere.CommandAsync("SELECT", "8").ConfigureAwait(false);
            await other.CommandAsync("SET", p + "k", "v").ConfigureAwait(false);
            await elsewhere.CommandAsync("GET", p + "k").ConfigureAwait(false);
            await killer.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "300").ConfigureAwait(false);
            try
            {
                await runner.SendAsync("EVAL", "redis.call('get', KEYS[1]) " + Endless, "1", p + "k").ConfigureAwait(false);
                await Task.Delay(500, token).ConfigureAwait(false);
                Stopwatch watch = Stopwatch.StartNew();
                for (int i = 0; i < 50; i++) Check.Equal("$-1\r\n", await elsewhere.CommandAsync("GET", p + "none").ConfigureAwait(false), "another database answers");
                Check.True(watch.ElapsedMilliseconds < 2000, "another database is not slowed: " + watch.ElapsedMilliseconds + " ms");

                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    Check.Equal("-" + Busy, await other.CommandAsync("GET", p + "k").ConfigureAwait(false), "GET");
                    Check.Equal("-" + Busy, await other.CommandAsync("DBSIZE").ConfigureAwait(false), "DBSIZE");
                    Check.Equal("-" + Busy, await other.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "EVAL");
                    await other.CommandAsync("MULTI").ConfigureAwait(false);
                    await other.CommandAsync("GET", p + "k").ConfigureAwait(false);
                    Check.Equal("-EXECABORT Transaction discarded because of: " + Busy, await other.CommandAsync("EXEC").ConfigureAwait(false), "EXEC");
                    Check.Equal("-ERR EXEC without MULTI\r\n", await other.CommandAsync("EXEC").ConfigureAwait(false), "the transaction is over");
                }
                else
                {
                    Check.Equal("$-1\r\n", await other.CommandAsync("GET", p + "other").ConfigureAwait(false), "another key answers");
                    await other.SendAsync("GET", p + "k").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await other.ReadAsync(TimeSpan.FromMilliseconds(300), token).ConfigureAwait(false), "the script's key waits");
                }

                Check.True(watch.ElapsedMilliseconds < 10000, "the busy answers come at once: " + watch.ElapsedMilliseconds + " ms");
                Check.Equal("+OK\r\n", await killer.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), "kill");
                string killed = await runner.ReadAsync().ConfigureAwait(false);
                Check.True(killed.StartsWith("-ERR Script killed by user with SCRIPT KILL...", StringComparison.Ordinal), "the reply of the script: " + killed);
                if (TestTarget.Current == TestTargetEnum.Durable) Check.Equal("$1\r\nv\r\n", await other.ReadAsync().ConfigureAwait(false), "the waiting read");
                Check.Equal("$1\r\nv\r\n", await other.CommandAsync("GET", p + "k").ConfigureAwait(false), "free again");
            }
            finally
            {
                await killer.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "5000").ConfigureAwait(false);
            }
        }

        private static async Task KillAfterWriteAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient runner = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using RespPushClient killer = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await killer.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "200").ConfigureAwait(false);
            try
            {
                await runner.SendAsync("EVAL", "redis.call('set', KEYS[1], 'v') local t = redis.call('time')[1] for i = 1, 6e7 do end return 'end'", "1", p + "k").ConfigureAwait(false);
                await Task.Delay(350, token).ConfigureAwait(false);
                string reply = await killer.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false);
                string end = await runner.ReadAsync().ConfigureAwait(false);
                string value = await killer.CommandAsync("GET", p + "k").ConfigureAwait(false);
                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    Check.True(reply.StartsWith("-UNKILLABLE Sorry the script already executed write commands", StringComparison.Ordinal), "reply " + reply);
                    Check.Equal("$3\r\nend\r\n", end, "the script went on");
                    Check.Equal("$1\r\nv\r\n", value, "its write");
                }
                else
                {
                    Check.Equal("+OK\r\n", reply, "killed");
                    Check.True(end.StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "reply " + end);
                    Check.Equal("$-1\r\n", value, "its write is undone");
                }
            }
            finally
            {
                await killer.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "5000").ConfigureAwait(false);
            }
        }

        private static async Task DisconnectAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient other = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using (RespPushClient runner = await ConnectAsync(server.RespPort, token).ConfigureAwait(false))
            {
                await runner.SendAsync("EVAL", (TestTarget.Current == TestTargetEnum.Memory ? "redis.call('get', KEYS[1]) " : "redis.call('set', KEYS[1], 'v') ") + Endless, "1", p + "k").ConfigureAwait(false);
                await Task.Delay(300, token).ConfigureAwait(false);
            }
            Stopwatch watch = Stopwatch.StartNew();
            await other.CommandAsync("SET", p + "k", "after").ConfigureAwait(false);
            Check.True(watch.ElapsedMilliseconds < 4000, "the key is free after " + watch.ElapsedMilliseconds + " ms");
        }

        private static async Task DisconnectInMultiAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient other = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using (RespPushClient runner = await ConnectAsync(server.RespPort, token).ConfigureAwait(false))
            {
                await runner.CommandAsync("MULTI").ConfigureAwait(false);
                await runner.CommandAsync("SET", p + "a", "1").ConfigureAwait(false);
                await runner.CommandAsync("EVAL", Endless, "0").ConfigureAwait(false);
                await runner.CommandAsync("SET", p + "b", "1").ConfigureAwait(false);
                await runner.SendAsync("EXEC").ConfigureAwait(false);
                await Task.Delay(300, token).ConfigureAwait(false);
            }
            string expected = TestTarget.Current == TestTargetEnum.Memory ? ":2\r\n" : ":0\r\n";
            for (int i = 0; i < 40; i++)
            {
                if (await other.CommandAsync("EXISTS", p + "a", p + "b").ConfigureAwait(false) == expected) break;
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            Check.Equal(expected, await other.CommandAsync("EXISTS", p + "a", p + "b").ConfigureAwait(false), "all or nothing");
        }

        private static async Task TelemetryAsync(RestTestServer server, string p, CancellationToken token)
        {
            using TelemetryCapture capture = new TelemetryCapture();
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string text = "local " + p.Replace(":", String.Empty, StringComparison.Ordinal) + " = 1 redis.call('set', KEYS[1], ARGV[1]) return 1";
            await client.CommandAsync("EVAL", text, "1", p + "secretkey", p + "secretargument").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "return redis.call('nosuch')", "0").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "while true do redis.call('ping') end", "0").ConfigureAwait(false);
            await client.CommandAsync("EVALSHA", new string('f', 40), "0").ConfigureAwait(false);
            foreach (string outcome in new string[] { "completed", "error", "command_limit" }) Check.True(capture.Sum("pepperx.script.runs", "pepperx.outcome", outcome) >= 1, outcome);
            Check.True(capture.Sum("pepperx.script.cache.lookups", "pepperx.outcome", "miss") >= 1, "a miss");
            Check.True(capture.Sum("pepperx.script.commands") >= 100001, "commands");
            Check.True(capture.Of("pepperx.script.wait.duration").Count >= 3, "waits");
            Check.True(capture.Of("pepperx.script.compile.duration").Count >= 3, "compilations");
            string sha = ScriptHost.Sha(Encoding.UTF8.GetBytes(text));
            bool found = false;
            foreach (Activity span in capture.Spans)
            {
                if (span.OperationName == "script.execute" && String.Equals(span.GetTagItem("pepperx.script.sha") as string, sha, StringComparison.Ordinal)) found = true;
                foreach (KeyValuePair<string, object?> tag in span.TagObjects)
                {
                    string value = Convert.ToString(tag.Value, CultureInfo.InvariantCulture) ?? String.Empty;
                    Check.False(value.Contains("secretargument", StringComparison.Ordinal) || value.Contains("redis.call", StringComparison.Ordinal), span.OperationName + " holds " + tag.Key);
                    if (span.OperationName == "script.execute") Check.False(value.Contains("secretkey", StringComparison.Ordinal), "the span holds a key");
                }
            }
            Check.True(found, "the script's span");
        }

        private static async Task VersionedAsync(RestTestServer server, string p, CancellationToken token)
        {
            string name = p.Replace(":", String.Empty, StringComparison.Ordinal);
            await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"), token).ConfigureAwait(false);
            try
            {
                using HttpResponseMessage enabled = await server.Client.PutAsync("/v1.0/containers/" + name + "/versioning", new StringContent("{\"State\":\"Enabled\"}", Encoding.UTF8, "application/json"), token).ConfigureAwait(false);
                Check.True(enabled.IsSuccessStatusCode, "versioning: " + enabled.StatusCode);
                using RespPushClient client = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
                Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SELECT", name).ConfigureAwait(false), "select");
                Check.Equal(":1\r\n", await client.CommandAsync("EVAL", "for i = 1, 3 do redis.call('set', KEYS[1], i) end return redis.call('del', KEYS[1])", "1", "k").ConfigureAwait(false), "the script");
                using JsonDocument versions = JsonDocument.Parse(await server.Client.GetStringAsync("/v1.0/containers/" + name + "/versions", token).ConfigureAwait(false));
                Check.Equal(4, versions.RootElement.GetProperty("Versions").GetArrayLength(), "three values and a delete marker");
            }
            finally
            {
                await server.Client.DeleteAsync("/v1.0/containers/" + name + "?force=true", token).ConfigureAwait(false);
            }
        }

        private static async Task NoTimeLimitAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.MaxDurationMs = 0, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            Check.Equal(":1\r\n", await client.CommandAsync("EVAL", "for i = 1, 1e6 do end redis.call('set', KEYS[1], 1) return 1", "1", p + "k").ConfigureAwait(false), "runs");
        }

        private static async Task LimitsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string memory = await client.CommandAsync("EVAL", "local t = {} while true do t[#t + 1] = ('x'):rep(1000) .. #t end", "0").ConfigureAwait(false);
            Check.True(memory.StartsWith("-ERR Script stopped: it used more than 67108864 bytes of memory.", StringComparison.Ordinal), memory);
            string commands = await client.CommandAsync("EVAL", "while true do pcall(redis.call, 'ping') end", "0").ConfigureAwait(false);
            Check.True(commands.StartsWith("-ERR Script stopped: it called more than 100000 commands.", StringComparison.Ordinal), commands);
            string size = await client.CommandAsync("EVAL", "--" + new string('x', 1024 * 1024), "0").ConfigureAwait(false);
            Check.True(size.StartsWith("-ERR the script has 1048578 bytes; the limit is 1048576", StringComparison.Ordinal), size);
            Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "still usable");
        }

        private static async Task InfoAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false);
            await client.CommandAsync("CONFIG", "RESETSTAT").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "for i = 1, 3 do redis.call('set', KEYS[1], i) end redis.pcall('get') return 1", "1", p + "k").ConfigureAwait(false);
            string info = await client.CommandAsync("INFO", "commandstats").ConfigureAwait(false);
            Check.True(info.Contains("cmdstat_eval:calls=1,", StringComparison.Ordinal), "the script: " + info);
            Check.True(info.Contains("cmdstat_set:calls=3,", StringComparison.Ordinal), "its commands: " + info);
            Check.True(info.Contains("cmdstat_get:calls=0,usec=0,usec_per_call=0.00,rejected_calls=1", StringComparison.Ordinal), "a refused one: " + info);
            string memory = await client.CommandAsync("INFO", "memory").ConfigureAwait(false);
            Check.True(memory.Contains("number_of_cached_scripts:1\r\n", StringComparison.Ordinal), "cached scripts: " + memory);
            foreach (string field in new string[] { "used_memory_scripts", "used_memory_scripts_eval", "used_memory_vm_eval", "used_memory_lua", "number_of_functions", "number_of_libraries" })
                Check.True(memory.Contains("\r\n" + field + ":", StringComparison.Ordinal), field);
            Check.True((await client.CommandAsync("INFO", "stats").ConfigureAwait(false)).Contains("evicted_scripts:", StringComparison.Ordinal), "evicted_scripts");
            Check.True((await client.CommandAsync("EVAL", "return redis.call('info', 'server', 'keyspace', 'memory')", "0").ConfigureAwait(false)).Contains("redis_version", StringComparison.Ordinal), "INFO in a script");
        }

        private static async Task CountersAsync(RestTestServer server, string p, CancellationToken token)
        {
            const int clients = 16;
            const int rounds = 50;
            List<Task> tasks = new List<Task>();
            for (int c = 0; c < clients; c++)
            {
                int id = c;
                tasks.Add(Task.Run(async () =>
                {
                    using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
                    for (int i = 0; i < rounds; i++)
                    {
                        string reply = id % 2 == 0
                            ? await client.CommandAsync("EVAL", "local v = tonumber(redis.call('get', KEYS[1]) or 0) return redis.call('set', KEYS[1], v + 1)", "1", p + "n").ConfigureAwait(false)
                            : await client.CommandAsync("INCR", p + "n").ConfigureAwait(false);
                        Check.False(reply.StartsWith('-'), reply);
                    }
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            using RespPushClient check = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            Check.Equal("$3\r\n" + (clients * rounds).ToString(CultureInfo.InvariantCulture) + "\r\n", await check.CommandAsync("GET", p + "n").ConfigureAwait(false), "no update is lost");
        }

        private static async Task CacheAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false);
            string loaded = Bulk(await client.CommandAsync("SCRIPT", "LOAD", "return 'loaded'").ConfigureAwait(false));
            string first = "return 'first'";
            await client.CommandAsync("EVAL", first, "0").ConfigureAwait(false);
            for (int i = 0; i < 520; i++) await client.CommandAsync("EVAL", "return " + i.ToString(CultureInfo.InvariantCulture), "0").ConfigureAwait(false);
            Check.Equal("$6\r\nloaded\r\n", await client.CommandAsync("EVALSHA", loaded, "0").ConfigureAwait(false), "a loaded script stays");
            Check.True((await client.CommandAsync("EVALSHA", ScriptHost.Sha(Encoding.UTF8.GetBytes(first)), "0").ConfigureAwait(false)).StartsWith("-NOSCRIPT", StringComparison.Ordinal), "the oldest one is gone");
            Check.Equal(":519\r\n", await client.CommandAsync("EVALSHA", ScriptHost.Sha(Encoding.UTF8.GetBytes("return 519")), "0").ConfigureAwait(false), "the newest one stays");
            await client.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false);
        }

        private static async Task LimitInMultiAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            await client.CommandAsync("SET", p + "a", "1").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "redis.call('set', KEYS[1], 1) while true do redis.call('ping') end", "1", p + "b").ConfigureAwait(false);
            await client.CommandAsync("SET", p + "c", "1").ConfigureAwait(false);
            string reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
            string exists = await client.CommandAsync("EXISTS", p + "a", p + "b", p + "c").ConfigureAwait(false);
            if (TestTarget.Current == TestTargetEnum.Memory)
            {
                Check.True(reply.StartsWith("*3\r\n+OK\r\n-ERR Script stopped: it called more than 100000 commands.", StringComparison.Ordinal), "replies: " + reply);
                Check.Equal(":3\r\n", exists, "writes stay");
            }
            else
            {
                Check.True(reply.StartsWith("-EXECABORT Transaction discarded because of: Script stopped: it called more than 100000 commands.", StringComparison.Ordinal), "reply: " + reply);
                Check.Equal(":0\r\n", exists, "everything is undone");
            }
            Check.Equal("+OK\r\n", await client.CommandAsync("SET", p + "a", "2").ConfigureAwait(false), "the connection works");
        }

        private static async Task<RestTestServer> OwnAsync(Action<PepperX.Core.Settings.PepperXSettings>? configure, CancellationToken token)
        {
            return await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, configure, token).ConfigureAwait(false);
        }

        private static async Task ErrorCodesAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await OwnAsync(null, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            for (int i = 0; i < 200; i++) await client.CommandAsync("EVAL", "return {err=ARGV[1]}", "0", "CODE" + i.ToString(CultureInfo.InvariantCulture) + " text").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "return {err=ARGV[1]}", "0", "customer-123-45-6789 text").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "return {err=string.rep('A', 8000000) .. ' text'}", "0").ConfigureAwait(false);
            await client.CommandAsync("SET", p + "s", "v").ConfigureAwait(false);
            await client.CommandAsync("LPUSH", p + "s", "v").ConfigureAwait(false);
            string info = await client.CommandAsync("INFO", "errorstats").ConfigureAwait(false);
            Check.True(info.Contains("errorstat_CODE1:count=1", StringComparison.Ordinal), "a custom code is counted");
            Check.True(info.Contains("errorstat_WRONGTYPE:count=1", StringComparison.Ordinal), "the server's codes have no limit");
            Check.True(info.Contains("errorstat_OTHER:count=", StringComparison.Ordinal) && !info.Contains("customer", StringComparison.Ordinal), "other text is not shown");
            Check.True(info.Length < 10000, "size: " + info.Length);
        }

        private static async Task NestedSizeAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await OwnAsync(settings => settings.Resp.Scripting.MaxCacheBytes = 8L * 1024 * 1024, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            string body = "\nreturn (function() " + String.Concat(System.Linq.Enumerable.Repeat("do local f=function()end end ", 10000)) + "end)()";
            string reply = String.Empty;
            int loaded = 0;
            while (loaded < 20)
            {
                reply = await client.CommandAsync("SCRIPT", "LOAD", "--" + loaded.ToString(CultureInfo.InvariantCulture) + body).ConfigureAwait(false);
                if (reply.StartsWith('-')) break;
                loaded++;
            }
            if (TestTarget.Current == TestTargetEnum.Durable)
            {
                // The database has the texts, and the node drops compiled scripts that were not used for long.
                Check.Equal(20, loaded, "texts: " + reply);
                return;
            }
            Check.True(loaded > 0 && loaded < 8 && reply.StartsWith("-ERR there is no room for another script", StringComparison.Ordinal), loaded + " scripts, then " + reply.Substring(0, Math.Min(80, reply.Length)));
        }

        private static async Task SlowCommandsAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await OwnAsync(settings => { settings.Resp.Scripting.MaxDurationMs = 1000; settings.Resp.Scripting.BusyReplyThresholdMs = 200; }, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            using RespPushClient killer = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("EVAL", "for j = 1, 20 do local t = {} for i = 1, 1000 do t[i] = 'item' .. (i * j) end redis.call('rpush', KEYS[1], unpack(t)) end", "1", p + "l").ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            string reply = await client.CommandAsync("EVAL", "while true do redis.call('sort', KEYS[1], 'alpha', 'limit', 0, 1) end", "1", p + "l").ConfigureAwait(false);
            Check.True(reply.StartsWith("-ERR Script stopped: it ran longer than 1000 ms.", StringComparison.Ordinal), reply);
            Check.True(watch.ElapsedMilliseconds < 3000, "stopped after " + watch.ElapsedMilliseconds + " ms");

            own.Settings!.Resp.Scripting.MaxDurationMs = 30000;
            await client.SendAsync("EVAL", "while true do pcall(redis.call, 'sort_ro', KEYS[1], 'alpha', 'limit', 0, 1) end", "1", p + "l").ConfigureAwait(false);
            await Task.Delay(600, token).ConfigureAwait(false);
            watch.Restart();
            Check.Equal("+OK\r\n", await killer.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), "kill");
            Check.True((await client.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "killed");
            Check.True(watch.ElapsedMilliseconds < 2000, "killed after " + watch.ElapsedMilliseconds + " ms");
        }

        private static async Task TransactionLimitAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await OwnAsync(settings => { settings.Resp.Scripting.MaxDurationMs = 1000; settings.Resp.Scripting.BusyReplyThresholdMs = 200; }, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            using RespPushClient killer = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            for (int round = 0; round < 2; round++)
            {
                await client.CommandAsync("MULTI").ConfigureAwait(false);
                for (int i = 0; i < 10; i++) await client.CommandAsync("EVAL", Endless, "0").ConfigureAwait(false);
                await client.CommandAsync("SET", p + "last", "v").ConfigureAwait(false);
                Stopwatch watch = Stopwatch.StartNew();
                await client.SendAsync("EXEC").ConfigureAwait(false);
                if (round == 1)
                {
                    await Task.Delay(600, token).ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await killer.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), "kill");
                }
                string reply = await client.ReadAsync().ConfigureAwait(false);
                Check.True(watch.ElapsedMilliseconds < 3000, "ended after " + watch.ElapsedMilliseconds + " ms");
                string reason = round == 0 ? "Script stopped: it ran longer than 1000 ms." : "Script killed by user with SCRIPT KILL...";
                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    Check.Equal(11, reply.Split(reason).Length, "each script answers: " + reply);
                    Check.True(reply.EndsWith("+OK\r\n", StringComparison.Ordinal), "the command after them runs");
                }
                else Check.True(reply.StartsWith("-EXECABORT Transaction discarded because of: " + reason, StringComparison.Ordinal), reply);
                own.Settings!.Resp.Scripting.MaxDurationMs = 30000;
            }
        }

        private static async Task LockShareAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            const string many = "redis.call('set', KEYS[1], 'v') local n = 0 while true do local t = {} for i = 1, 1000 do t[i] = KEYS[1] .. (n + i) end n = n + 1000 pcall(redis.call, 'exists', unpack(t)) end";
            string reply = await client.CommandAsync("EVAL", many, "1", p + "k").ConfigureAwait(false);
            Check.True(reply.StartsWith("-ERR the script locked more keys than PostgreSQL has room for", StringComparison.Ordinal), reply);
            Check.Equal("$-1\r\n", await client.CommandAsync("GET", p + "k").ConfigureAwait(false), "undone");
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            await client.CommandAsync("SET", p + "m", "v").ConfigureAwait(false);
            await client.CommandAsync("EVAL", many, "1", p + "k").ConfigureAwait(false);
            reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
            Check.True(reply.StartsWith("-ERR the script locked more keys", StringComparison.Ordinal), "in MULTI: " + reply);
            Check.Equal("$-1\r\n", await client.CommandAsync("GET", p + "m").ConfigureAwait(false), "the transaction is undone");
            for (int i = 0; i < 5; i++) Check.Equal(":1\r\n", await client.CommandAsync("EVAL", "redis.call('set', KEYS[1], 1) return 1", "1", p + "k").ConfigureAwait(false), "the share is free again");
        }

        private static async Task AbandonAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using RestTestServer own = await OwnAsync(settings => settings.Resp.Scripting.MaxConcurrent = 4, token).ConfigureAwait(false);
            using RespPushClient runner = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            await runner.SendAsync("EVAL", "redis.call('set', KEYS[1], 1) " + Endless, "1", p + "k").ConfigureAwait(false);
            await Task.Delay(300, token).ConfigureAwait(false);
            for (int i = 0; i < 3; i++)
            {
                using RespPushClient gone = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
                await gone.SendAsync("EVAL", "return 1", "1", p + "k").ConfigureAwait(false);
                await Task.Delay(200, token).ConfigureAwait(false);
            }
            Stopwatch watch = Stopwatch.StartNew();
            Check.Equal(":1\r\n", await other.CommandAsync("EVAL", "return 1", "1", p + "free").ConfigureAwait(false), "a slot is free");
            Check.True(watch.ElapsedMilliseconds < 2500, "after " + watch.ElapsedMilliseconds + " ms");
        }

        private static async Task AccountingAsync(CancellationToken token)
        {
            ScriptLogLimit log = new ScriptLogLimit();
            int written = 0;
            for (int i = 0; i < 1000; i++) written += log.TryWrite(out long _) ? 1 : 0;
            Check.True(written >= 100 && written <= 300, "messages at once: " + written);
            await Task.Delay(1100, token).ConfigureAwait(false);
            Check.True(log.TryWrite(out long dropped) && dropped > 0, "dropped messages are reported");

            ScriptAdmission admission = new ScriptAdmission(4, 1000);
            ScriptReplyMemory replies = new ScriptReplyMemory();
            ScriptSlot slot = await admission.EnterAsync("a", 0, 100, TimeSpan.Zero, token).ConfigureAwait(false);
            replies.Add(admission, "a", 950);
            slot.Dispose();
            Task<ScriptSlot> next = admission.EnterAsync("a", 0, 100, TimeSpan.Zero, token);
            await Task.Delay(50, token).ConfigureAwait(false);
            Check.False(next.IsCompleted, "an unsent reply uses the memory");
            replies.Release();
            replies.Release();
            (await next.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false)).Dispose();
            Check.Equal(0L, admission.Memory.ReservedBytes, "replies are free");

            await using RestTestServer own = await OwnAsync(settings => { settings.Resp.Scripting.MaxMemoryBytes = 16L * 1024 * 1024; settings.Resp.Scripting.MaxTotalMemoryBytes = 16L * 1024 * 1024; }, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(own.RespPort, token).ConfigureAwait(false);
            string body = "\nreturn (function() " + String.Concat(System.Linq.Enumerable.Repeat("do local f=function()end end ", 1500)) + "end)()";
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            for (int i = 0; i < 60; i++) await client.CommandAsync("EVAL", "--" + i.ToString(CultureInfo.InvariantCulture) + body, "0").ConfigureAwait(false);
            string reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
            Check.True(reply.StartsWith("-EXECABORT Transaction discarded because of: BUSY", StringComparison.Ordinal), reply);
            for (int i = 0; i < 20; i++) Check.Equal("$1000000\r\n", (await client.CommandAsync("EVAL", "return ('x'):rep(1000000)", "0").ConfigureAwait(false)).Substring(0, 10), "memory comes back");
        }

        private static async Task TwoNodesAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, token).ConfigureAwait(false);
            using RespPushClient a = await ConnectAsync(cluster.RespPortA, token).ConfigureAwait(false);
            using RespPushClient b = await ConnectAsync(cluster.RespPortB, token).ConfigureAwait(false);
            string loaded = Bulk(await a.CommandAsync("SCRIPT", "LOAD", "return 'loaded'").ConfigureAwait(false));
            await a.CommandAsync("EVAL", "return 'evaluated'", "0").ConfigureAwait(false);
            string evaluated = ScriptHost.Sha(Encoding.UTF8.GetBytes("return 'evaluated'"));
            Check.Equal("$6\r\nloaded\r\n", await b.CommandAsync("EVALSHA", loaded, "0").ConfigureAwait(false), "loaded on the other node");
            Check.Equal("$9\r\nevaluated\r\n", await b.CommandAsync("EVALSHA", evaluated, "0").ConfigureAwait(false), "evaluated on the other node");
            await b.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false);
            Check.Equal("*1\r\n:0\r\n", await a.CommandAsync("SCRIPT", "EXISTS", loaded).ConfigureAwait(false), "EXISTS at once");
            for (int i = 0; i < 50; i++)
            {
                string reply = await a.CommandAsync("EVALSHA", loaded, "0").ConfigureAwait(false);
                if (reply.StartsWith("-NOSCRIPT", StringComparison.Ordinal)) return;
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            Check.True(false, "the flush reached the other node");
        }

        private static async Task KillOnOtherNodeAsync(RestTestServer server, string p, CancellationToken token)
        {
            await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, token).ConfigureAwait(false);
            using RespPushClient a = await ConnectAsync(cluster.RespPortA, token).ConfigureAwait(false);
            using RespPushClient b = await ConnectAsync(cluster.RespPortB, token).ConfigureAwait(false);
            await a.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "200").ConfigureAwait(false);
            await a.SendAsync("EVAL", Endless, "0").ConfigureAwait(false);
            await Task.Delay(600, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await b.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), "killed from the other node");
            Check.True((await a.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "stopped");
            Check.True((await b.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), "nothing left");
        }

        private static async Task UndonePublishAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using RespPushClient listener = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await listener.CommandAsync("SUBSCRIBE", p + "ch").ConfigureAwait(false);
            string stopped = await client.CommandAsync("EVAL", "redis.call('publish', KEYS[1], 'undone') while true do redis.call('ping') end", "1", p + "ch").ConfigureAwait(false);
            Check.True(stopped.StartsWith("-ERR Script stopped", StringComparison.Ordinal), stopped);
            Check.Equal(":1\r\n", await client.CommandAsync("EVAL", "return redis.call('publish', KEYS[1], 'kept')", "1", p + "ch").ConfigureAwait(false), "receivers");
            string message = await listener.ReadAsync().ConfigureAwait(false);
            Check.True(message.Contains("kept", StringComparison.Ordinal), "only the kept message arrives: " + message);
        }

        private static async Task OffAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, settings => settings.Resp.Scripting.Enabled = false, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            Check.Equal("-ERR unknown command 'EVAL', with args beginning with: 'return 1' '0' \r\n", await client.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "EVAL");
            Check.True((await client.CommandAsync("SCRIPT", "LOAD", "x").ConfigureAwait(false)).StartsWith("-ERR unknown command 'SCRIPT'", StringComparison.Ordinal), "SCRIPT");
            Check.Equal("*2\r\n$-1\r\n$-1\r\n", await client.CommandAsync("COMMAND", "INFO", "eval", "script").ConfigureAwait(false), "COMMAND INFO");
        }

        private static async Task AdmissionAsync(CancellationToken token)
        {
            ScriptAdmission admission = new ScriptAdmission(2, 1000);
            ScriptSlot first = await admission.EnterAsync(String.Empty, 0, 100, TimeSpan.Zero, token).ConfigureAwait(false);
            ScriptSlot second = await admission.EnterAsync(String.Empty, 0, 100, TimeSpan.Zero, token).ConfigureAwait(false);
            Task<ScriptSlot> a3 = admission.EnterAsync(String.Empty, 0, 100, TimeSpan.Zero, token);
            Task<ScriptSlot> a4 = admission.EnterAsync(String.Empty, 0, 100, TimeSpan.Zero, token);
            Task<ScriptSlot> b1 = admission.EnterAsync("b", 0, 100, TimeSpan.Zero, token);
            Check.Equal(2, admission.Running, "two at once");
            first.Dispose();
            first.Dispose();
            ScriptSlot third = await a3.ConfigureAwait(false);
            Check.False(a4.IsCompleted || b1.IsCompleted, "one slot for one end");
            second.Dispose();
            ScriptSlot other = await b1.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            Check.False(a4.IsCompleted, "the other scope has its turn");

            await Check.ThrowsAsync<PepperX.Core.Exceptions.ScriptBusyException>(() => admission.EnterAsync("c", 0, 100, TimeSpan.FromMilliseconds(50), token), "waited long enough").ConfigureAwait(false);
            using (CancellationTokenSource gone = new CancellationTokenSource())
            {
                Task<ScriptSlot> left = admission.EnterAsync("c", 0, 100, TimeSpan.Zero, gone.Token);
                gone.Cancel();
                await Check.ThrowsAsync<OperationCanceledException>(() => left, "canceled").ConfigureAwait(false);
            }

            third.Dispose();
            other.Dispose();
            (await a4.ConfigureAwait(false)).Dispose();
            Check.Equal(0, admission.Running, "all ended");
            Check.Equal(0L, admission.Memory.ReservedBytes, "memory is free");

            ScriptSlot limited = await admission.EnterAsync(String.Empty, 1, 100, TimeSpan.Zero, token).ConfigureAwait(false);
            Task<ScriptSlot> over = admission.EnterAsync(String.Empty, 1, 100, TimeSpan.Zero, token);
            ScriptSlot free = await admission.EnterAsync("b", 1, 900, TimeSpan.Zero, token).ConfigureAwait(false);
            Check.False(over.IsCompleted, "the scope's own limit");
            limited.Dispose();
            ScriptSlot next = await over.ConfigureAwait(false);
            next.Dispose();
            Task<ScriptSlot> large = admission.EnterAsync(String.Empty, 0, 200, TimeSpan.Zero, token);
            Check.False(large.IsCompleted, "no memory left");
            free.Dispose();
            (await large.ConfigureAwait(false)).Dispose();

            // One that gives up its place for a moment keeps its turn, and all its time in the queue counts toward one limit.
            ScriptAdmission single = new ScriptAdmission(1, 1000);
            ScriptSlot leaver = await single.EnterAsync("a", 0, 100, TimeSpan.FromMilliseconds(600), token).ConfigureAwait(false);
            Task<ScriptSlot> late1 = single.EnterAsync("a", 0, 100, TimeSpan.Zero, token);
            Task<ScriptSlot> late2 = single.EnterAsync("a", 0, 100, TimeSpan.Zero, token);
            Task back = leaver.LeaveWhileAsync(() => Task.CompletedTask, token);
            ScriptSlot early = await late1.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            early.Dispose();
            await back.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            Check.False(late2.IsCompleted, "the one that came back is first");
            long waited = Stopwatch.GetTimestamp();
            Func<Task> comesBack = async () =>
            {
                while (true)
                {
                    Task<ScriptSlot> between = late2.IsCompleted ? single.EnterAsync("b", 0, 100, TimeSpan.Zero, token) : late2;
                    Task returned = leaver.LeaveWhileAsync(() => Task.CompletedTask, token);
                    ScriptSlot held = await between.ConfigureAwait(false);
                    await Task.Delay(100, token).ConfigureAwait(false);
                    held.Dispose();
                    await returned.ConfigureAwait(false);
                }
            };
            await Check.ThrowsAsync<PepperX.Core.Exceptions.ScriptBusyException>(() => comesBack().WaitAsync(TimeSpan.FromSeconds(20), token), "queued too long in all").ConfigureAwait(false);
            Check.True(Stopwatch.GetElapsedTime(waited) < TimeSpan.FromSeconds(5), "in all " + Stopwatch.GetElapsedTime(waited).TotalMilliseconds + " ms");
            leaver.Dispose();
            Check.Equal(0, single.Running, "all ended after the last wait");

            List<Task> tasks = new List<Task>();
            int running = 0;
            int most = 0;
            for (int i = 0; i < 64; i++)
            {
                string scope = "s" + (i % 5).ToString(CultureInfo.InvariantCulture);
                tasks.Add(Task.Run(async () =>
                {
                    for (int n = 0; n < 200; n++)
                    {
                        using CancellationTokenSource sometimes = new CancellationTokenSource(Random.Shared.Next(1, 20));
                        try
                        {
                            using ScriptSlot slot = await admission.EnterAsync(scope, 0, 100, TimeSpan.Zero, sometimes.Token).ConfigureAwait(false);
                            int now = Interlocked.Increment(ref running);
                            if (now > most) most = now;
                            await Task.Yield();
                            Interlocked.Decrement(ref running);
                        }
                        catch (OperationCanceledException)
                        {
                            // Left the queue.
                        }
                    }
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            Check.True(most <= 2, "never more than two: " + most);

            ScriptAdmission shared = new ScriptAdmission(3, 1000);
            ScriptSlot one = await shared.EnterAsync("a", 0, 100, TimeSpan.Zero, token).ConfigureAwait(false);
            ScriptSlot two = await shared.EnterAsync("a", 8, 100, TimeSpan.Zero, token).ConfigureAwait(false);
            Task<ScriptSlot> greedy = shared.EnterAsync("a", 0, 100, TimeSpan.Zero, token);
            Check.False(greedy.IsCompleted, "a named scope leaves one slot");
            using (ScriptSlot modest = await shared.EnterAsync("b", 0, 100, TimeSpan.Zero, token).ConfigureAwait(false)) Check.Equal(3, shared.Running, "another scope gets it");
            Check.False(greedy.IsCompleted, "still not the greedy one");
            one.Dispose();
            (await greedy.ConfigureAwait(false)).Dispose();
            two.Dispose();

            ScriptAdmission only = new ScriptAdmission(1, 1000);
            (await only.EnterAsync("a", 0, 100, TimeSpan.Zero, token).ConfigureAwait(false)).Dispose();
            Check.Equal(0, admission.Running, "no slot is lost");
            Check.Equal(0L, admission.Memory.ReservedBytes, "no memory is lost");
        }

        private static string Bulk(string wire)
        {
            int eol = wire.IndexOf("\r\n", StringComparison.Ordinal);
            return wire.Substring(eol + 2, wire.Length - eol - 4);
        }

        #endregion
    }
}
