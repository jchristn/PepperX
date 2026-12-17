namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Settings;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// T-SCLU: scripts and function libraries on two nodes, with and without the notifications between them. Without them, what
    /// PostgreSQL holds must still be right on both nodes, and a command must not hang.
    /// </summary>
    public static class RespScriptClusterSuite
    {
        #region Private-Members

        private const string Suite = "RespScriptCluster";
        private const string Endless = "while true do end";
        private const string NoScript = "-NOSCRIPT No matching script. Please use EVAL.\r\n";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "RESP: scripts on two nodes", new List<TestCaseDescriptor>
            {
                Case("T-SCLU-01", "Load, run by SHA, and flush on two nodes", false, (cluster, deaf, a, b, ct) => ScriptsAsync(a, b, true)),
                Case("T-SCLU-02", "FUNCTION LOAD REPLACE, DELETE, and FLUSH are seen by the next call on the other node", false, (cluster, deaf, a, b, ct) => FunctionsAsync(a, b)),
                Case("T-SCLU-03", "SCRIPT KILL and FUNCTION KILL reach the other node", false, KillAsync),
                Case("T-SCLU-04", "A kill reaches a node whose heartbeat is configured to be slow", false, SlowHeartbeatAsync),
                Waiting("T-SCLU-05", "A script that waits for locks in any attempt ends at its time limit and by a kill, and leaves nothing behind", "EVAL"),
                Waiting("T-SCLU-06", "The same for a function", "FCALL"),
                Waiting("T-SCLU-07", "The same for scripts in MULTI", "MULTI"),
                Waiting("T-SCLU-08", "The same for functions in MULTI", "MULTI FCALL"),
                Case("T-SCLU-09", "A kill that answers OK undoes the script, whenever it comes, and any other answer leaves it alone", false, KillAtAnyTimeAsync),
                Case("T-SCLU-10", "A script whose commit failed can be killed while it waits to run again, not while it commits, and a client that left in between stops it", false, FailedCommitAsync),
                Case("T-SCLU-11", "Notifications blocked: load, run by SHA, and flush of a script the other node has not used", true, (cluster, deaf, a, b, ct) => ScriptsAsync(a, b, false)),
                Case("T-SCLU-12", "Notifications blocked: FUNCTION LOAD REPLACE, DELETE, and FLUSH are seen by the next call on the other node", true, (cluster, deaf, a, b, ct) => FunctionsAsync(a, b)),
                Case("T-SCLU-13", "Notifications blocked: a kill answers soon, and works on the node itself", true, BlockedKillAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, bool blocked, Func<TwoNodeCluster, DeafDatabaseProxy, RespPushClient, RespPushClient, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct =>
            {
                using DeafDatabaseProxy proxy = new DeafDatabaseProxy();
                await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(settings => Configure(settings, blocked ? proxy : null), ct).ConfigureAwait(false);
                using RespPushClient a = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false);
                using RespPushClient b = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false);
                await body(cluster, proxy, a, b, ct).ConfigureAwait(false);
                if (!blocked) return;
                // Functions need no notification at all, so make sure that this one is withheld.
                await a.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false);
                for (int i = 0; i < 100 && proxy.Dropped == 0; i++) await Task.Delay(50, ct).ConfigureAwait(false);
                Check.True(proxy.Dropped > 0, "node B would have been notified");
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static void Configure(PepperXSettings settings, DeafDatabaseProxy? proxy)
        {
            if (proxy == null || settings.Cluster.NodeId != "node-b") return;
            settings.Database.Hostname = "127.0.0.1";
            settings.Database.Port = proxy.Port;
        }

        private static async Task<string> LoadAsync(RespPushClient client, string script)
        {
            return RespWireNode.Parse(await client.CommandAsync("SCRIPT", "LOAD", script).ConfigureAwait(false)).Text;
        }

        private static async Task ScriptsAsync(RespPushClient a, RespPushClient b, bool notified)
        {
            string first = await LoadAsync(a, "return 'first'").ConfigureAwait(false);
            string second = await LoadAsync(b, "return 'second'").ConfigureAwait(false);
            string used = await LoadAsync(a, "return 'used'").ConfigureAwait(false);
            Check.Equal("$4\r\nused\r\n", await b.CommandAsync("EVALSHA", used, "0").ConfigureAwait(false), "loaded on A, run on B");
            Check.Equal("$6\r\nsecond\r\n", await a.CommandAsync("EVALSHA", second, "0").ConfigureAwait(false), "loaded on B, run on A");
            Check.Equal("*3\r\n:1\r\n:1\r\n:1\r\n", await b.CommandAsync("SCRIPT", "EXISTS", first, second, used).ConfigureAwait(false), "B knows all");

            Check.Equal("+OK\r\n", await a.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false), "flush on A");
            Check.Equal("*3\r\n:0\r\n:0\r\n:0\r\n", await b.CommandAsync("SCRIPT", "EXISTS", first, second, used).ConfigureAwait(false), "B knows none");
            Check.Equal(NoScript, await b.CommandAsync("EVALSHA", first, "0").ConfigureAwait(false), "a script that B never compiled");
            Check.Equal(NoScript, await a.CommandAsync("EVALSHA", second, "0").ConfigureAwait(false), "A itself");
            if (notified)
            {
                Stopwatch clock = Stopwatch.StartNew();
                while (await b.CommandAsync("EVALSHA", used, "0").ConfigureAwait(false) != NoScript)
                {
                    Check.True(clock.Elapsed < TimeSpan.FromSeconds(20), "B goes on with a flushed script");
                    await Task.Delay(50).ConfigureAwait(false);
                }
            }

            Check.Equal(first, await LoadAsync(a, "return 'first'").ConfigureAwait(false), "loaded again");
            Check.Equal("$5\r\nfirst\r\n", await b.CommandAsync("EVALSHA", first, "0").ConfigureAwait(false), "and run on B");
            Check.Equal("+OK\r\n", await b.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false), "flush on B");
            Check.Equal(NoScript, await b.CommandAsync("EVALSHA", used, "0").ConfigureAwait(false), "a flush on the node itself always counts");
            Check.Equal("*1\r\n:0\r\n", await a.CommandAsync("SCRIPT", "EXISTS", first).ConfigureAwait(false), "A sees B's flush");
        }

        private static async Task FunctionsAsync(RespPushClient a, RespPushClient b)
        {
            for (int i = 0; i < 30; i++)
            {
                RespPushClient writer = i % 2 == 0 ? a : b;
                RespPushClient reader = i % 2 == 0 ? b : a;
                string version = i.ToString(CultureInfo.InvariantCulture);
                string code = "#!lua name=lib\nredis.register_function('f', function() return " + version + " end)";
                Check.Equal("$3\r\nlib\r\n", await writer.CommandAsync("FUNCTION", "LOAD", "REPLACE", code).ConfigureAwait(false), "load " + version);
                Check.Equal(":" + version + "\r\n", await reader.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "the other node runs version " + version);
            }
            Check.Equal("+OK\r\n", await a.CommandAsync("FUNCTION", "DELETE", "lib").ConfigureAwait(false), "delete");
            Check.Equal("-ERR Function not found\r\n", await b.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "deleted on B");
            await b.CommandAsync("FUNCTION", "LOAD", "#!lua name=lib\nredis.register_function('f', function() return 'b' end)").ConfigureAwait(false);
            Check.Equal("$1\r\nb\r\n", await a.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "loaded on B");
            Check.Equal("+OK\r\n", await b.CommandAsync("FUNCTION", "FLUSH").ConfigureAwait(false), "flush");
            Check.Equal("-ERR Function not found\r\n", await a.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "flushed on A");
            Check.Equal("*0\r\n", await a.CommandAsync("FUNCTION", "LIST").ConfigureAwait(false), "no library");
        }

        #endregion

        #region Private-Methods-Kill

        private static async Task KillAsync(TwoNodeCluster cluster, DeafDatabaseProxy proxy, RespPushClient a, RespPushClient b, CancellationToken token)
        {
            await StartScriptAsync(a, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await b.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), "SCRIPT KILL on B");
            Check.True((await a.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "A's script stopped");

            await StartFunctionAsync(a, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await b.CommandAsync("FUNCTION", "KILL").ConfigureAwait(false), "FUNCTION KILL on B");
            Check.True((await a.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "A's function stopped");
            Check.True((await b.CommandAsync("FUNCTION", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), "nothing left");
        }

        private static async Task SlowHeartbeatAsync(TwoNodeCluster cluster, DeafDatabaseProxy proxy, RespPushClient a, RespPushClient b, CancellationToken token)
        {
            // The cluster's heartbeat is every 60 seconds; this is how the table looks 45 seconds after one.
            await using (NpgsqlConnection connection = new NpgsqlConnection(TestEnvironment.SettingsFor(cluster.DatabaseName).BuildConnectionString()))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                await using NpgsqlCommand command = new NpgsqlCommand("UPDATE nodes SET last_heartbeat_utc = now() - interval '45 seconds'", connection);
                Check.Equal(2, await command.ExecuteNonQueryAsync(token).ConfigureAwait(false), "nodes");
            }
            await StartScriptAsync(a, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await b.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), "SCRIPT KILL on B");
            Check.True((await a.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "A's script stopped");
        }

        private static async Task BlockedKillAsync(TwoNodeCluster cluster, DeafDatabaseProxy proxy, RespPushClient a, RespPushClient b, CancellationToken token)
        {
            using RespPushClient own = await RespPushClient.ConnectAsync(cluster.RespPortB, token).ConfigureAwait(false);
            await StartScriptAsync(b, token).ConfigureAwait(false);
            Stopwatch clock = Stopwatch.StartNew();
            Check.True((await a.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), "A has no answer from B");
            Check.True(clock.Elapsed < TimeSpan.FromSeconds(10), "A answered after " + clock.Elapsed);
            Check.Equal("+OK\r\n", await own.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), "on the node itself");
            Check.True((await b.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "stopped");

            await StartFunctionAsync(b, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await own.CommandAsync("FUNCTION", "KILL").ConfigureAwait(false), "FUNCTION KILL on the node itself");
            Check.True((await b.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script killed by user", StringComparison.Ordinal), "stopped");
        }

        private static async Task KillAtAnyTimeAsync(TwoNodeCluster cluster, DeafDatabaseProxy proxy, RespPushClient a, RespPushClient b, CancellationToken token)
        {
            using RespPushClient own = await RespPushClient.ConnectAsync(cluster.RespPortA, token).ConfigureAwait(false);
            cluster.SettingsA.Resp.Scripting.BusyReplyThresholdMs = 1;
            Random random = new Random(5);
            int killed = 0;
            int finished = 0;
            long value = 0;
            for (int i = 0; i < 300; i++)
            {
                if (i % 2 == 0)
                {
                    await a.SendAsync("EVAL", "for i = 1, 5 do redis.call('incr', KEYS[1]) end return redis.call('get', KEYS[1])", "1", "n").ConfigureAwait(false);
                }
                else
                {
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync("INCRBY", "n", "4").ConfigureAwait(false);
                    await a.CommandAsync("EVAL", "return redis.call('incr', KEYS[1])", "1", "n").ConfigureAwait(false);
                    await a.SendAsync("EXEC").ConfigureAwait(false);
                }
                Stopwatch clock = Stopwatch.StartNew();
                double at = random.NextDouble() * 12;
                while (clock.Elapsed.TotalMilliseconds < at) Thread.SpinWait(50);
                string answer = await (i % 5 == 0 ? b : own).CommandAsync("SCRIPT", "KILL").ConfigureAwait(false);
                string reply = await a.ReadAsync().WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                if (answer == "+OK\r\n")
                {
                    killed++;
                    Check.True(reply.Contains("Script killed by user", StringComparison.Ordinal), "round " + i + ", killed, but the reply is " + reply);
                }
                else
                {
                    finished++;
                    value += 5;
                    Check.False(reply.StartsWith('-'), "round " + i + ", the kill answered " + answer + ", but the reply is " + reply);
                }
                Check.Equal(value == 0 ? "$-1\r\n" : RespText(value), await own.CommandAsync("GET", "n").ConfigureAwait(false), "round " + i + ", after " + answer);
            }
            Check.True(killed > 10 && finished > 10, "killed " + killed + ", finished " + finished);
        }

        private static string RespText(long value)
        {
            string text = value.ToString(CultureInfo.InvariantCulture);
            return "$" + text.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + text + "\r\n";
        }

        private static async Task FailedCommitAsync(TwoNodeCluster cluster, DeafDatabaseProxy proxy, RespPushClient a, RespPushClient b, CancellationToken token)
        {
            cluster.SettingsA.Resp.Scripting.BusyReplyThresholdMs = 100;
            await a.CommandAsync("SET", "x", "0").ConfigureAwait(false);
            string container = Convert.ToString(await ScalarAsync(cluster, "SELECT container_id FROM extents WHERE state = 'Active' LIMIT 1", token).ConfigureAwait(false))!;
            string id = KeyLockOrder.LockId(container, "x").ToString(CultureInfo.InvariantCulture);
            // The first commit of each round takes a while and then fails.
            await ScalarAsync(cluster, "CREATE SEQUENCE commits; CREATE FUNCTION fail_once() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN "
                + "IF nextval('commits') = 1 THEN PERFORM pg_sleep(0.8); RAISE EXCEPTION 'injected' USING ERRCODE = '40001'; END IF; RETURN NULL; END $$; "
                + "CREATE CONSTRAINT TRIGGER fail_once AFTER INSERT OR UPDATE ON extents DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.object_key = 'x' AND NEW.state = 'Active') EXECUTE FUNCTION fail_once()", token).ConfigureAwait(false);

            long value = 0;
            foreach (bool multi in new bool[] { false, true })
            foreach (string how in new string[] { "finishes", "killed", "killed from the other node", "client leaves" })
            {
                string what = (multi ? "MULTI, " : String.Empty) + how + ": ";
                await ScalarAsync(cluster, "ALTER SEQUENCE commits RESTART", token).ConfigureAwait(false);
                await using NpgsqlConnection holder = new NpgsqlConnection(TestEnvironment.SettingsFor(cluster.DatabaseName).BuildConnectionString());
                await holder.OpenAsync(token).ConfigureAwait(false);
                using RespPushClient own = await RespPushClient.ConnectAsync(cluster.RespPortA, token).ConfigureAwait(false);
                if (multi) await own.CommandAsync("MULTI").ConfigureAwait(false);
                if (multi) await own.CommandAsync("EVAL", "return redis.call('incr', KEYS[1])", "1", "x").ConfigureAwait(false);
                if (multi) await own.SendAsync("EXEC").ConfigureAwait(false);
                else await own.SendAsync("EVAL", "return redis.call('incr', KEYS[1])", "1", "x").ConfigureAwait(false);
                for (int i = 0; i < 100 && Convert.ToInt64(await ScalarAsync(cluster, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep' AND query ILIKE 'commit%'", token).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0; i++) await Task.Delay(20, token).ConfigureAwait(false);

                // The threshold for a kill is over.
                await Task.Delay(150, token).ConfigureAwait(false);

                // It commits now. Its key goes to the holder next, so the second attempt has to wait.
                await using NpgsqlCommand hold = new NpgsqlCommand("SELECT pg_advisory_lock(" + id + ")", holder);
                Task held = hold.ExecuteNonQueryAsync(token);
                string early = await a.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false);
                Check.True(early.StartsWith("-NOTBUSY", StringComparison.Ordinal), what + "a kill during the commit answers " + early);
                Task<string> reply = own.ReadAsync();
                if (how == "client leaves") own.Dispose();
                await held.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                await Task.Delay(400, token).ConfigureAwait(false);
                if (how.StartsWith("killed", StringComparison.Ordinal))
                    Check.Equal("+OK\r\n", await (how == "killed" ? a : b).CommandAsync("SCRIPT", "KILL").ConfigureAwait(false), what + "a kill after the commit failed");
                await using (NpgsqlCommand release = new NpgsqlCommand("SELECT pg_advisory_unlock(" + id + ")", holder)) await release.ExecuteNonQueryAsync(token).ConfigureAwait(false);

                if (how == "client leaves")
                {
                    try { await reply.ConfigureAwait(false); } catch (Exception) { }
                    await Task.Delay(500, token).ConfigureAwait(false);
                }
                else
                {
                    string text = await reply.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                    if (how == "finishes") value++;
                    Check.Equal(how != "finishes", text.Contains("Script killed by user", StringComparison.Ordinal), what + "reply " + text);
                }
                Check.Equal(RespText(value), await a.CommandAsync("GET", "x").ConfigureAwait(false), what + "value");
                Check.True((await a.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), what + "nothing left to kill");
            }
        }

        private static TestCaseDescriptor Waiting(string id, string name, string how)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct =>
            {
                await using TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(settings =>
                {
                    settings.Resp.Scripting.MaxDurationMs = 1500;
                    settings.Resp.Scripting.BusyReplyThresholdMs = 200;
                    // A script that kept its slot would stop every other one.
                    settings.Resp.Scripting.MaxConcurrent = 1;
                }, ct).ConfigureAwait(false);
                using RespPushClient a = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false);
                using RespPushClient other = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false);
                using RespPushClient b = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false);
                foreach (string key in new string[] { "x", "y", "m" }) await a.CommandAsync("SET", key, "0").ConfigureAwait(false);
                const string code = "redis.call('incr', ARGV[1]) redis.call('incr', ARGV[2]) return 1";
                await a.CommandAsync("FUNCTION", "LOAD", "#!lua name=l\nredis.register_function('f', function(KEYS, ARGV) " + code + " end)").ConfigureAwait(false);
                string container = Convert.ToString(await ScalarAsync(cluster, "SELECT container_id FROM extents WHERE state = 'Active' LIMIT 1", ct).ConfigureAwait(false))!;
                bool ordered = KeyLockOrder.LockId(container, "x") < KeyLockOrder.LockId(container, "y");
                string low = ordered ? "x" : "y";
                string high = ordered ? "y" : "x";
                string kill = how.EndsWith("FCALL", StringComparison.Ordinal) ? "FUNCTION" : "SCRIPT";

                await using NpgsqlConnection holder = new NpgsqlConnection(TestEnvironment.SettingsFor(cluster.DatabaseName).BuildConnectionString());
                await holder.OpenAsync(ct).ConfigureAwait(false);
                await using (NpgsqlCommand hold = new NpgsqlCommand("SELECT pg_advisory_lock(" + KeyLockOrder.LockId(container, low).ToString(CultureInfo.InvariantCulture) + ")", holder)) await hold.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

                // A declared key is waited for before the first attempt; the other one is found by the first and waited for by the second.
                foreach (string declared in new string[] { "", low })
                foreach (RespPushClient? killer in new RespPushClient?[] { null, other, b })
                {
                    string what = how + ", declared '" + declared + "', " + (killer == null ? "time limit" : killer == b ? "killed from the other node" : "killed") + ": ";
                    List<string> call = new List<string> { how.EndsWith("FCALL", StringComparison.Ordinal) ? "FCALL" : "EVAL", how.EndsWith("FCALL", StringComparison.Ordinal) ? "f" : code };
                    if (declared.Length == 0) call.Add("0");
                    else call.AddRange(new string[] { "1", declared });
                    call.AddRange(new string[] { high, low });
                    Stopwatch clock = Stopwatch.StartNew();
                    if (how.StartsWith("MULTI", StringComparison.Ordinal))
                    {
                        await a.CommandAsync("MULTI").ConfigureAwait(false);
                        await a.CommandAsync("INCR", "m").ConfigureAwait(false);
                        await a.CommandAsync(call.ToArray()).ConfigureAwait(false);
                        clock.Restart();
                        await a.SendAsync("EXEC").ConfigureAwait(false);
                    }
                    else
                    {
                        await a.SendAsync(call.ToArray()).ConfigureAwait(false);
                    }

                    if (killer != null)
                    {
                        await Task.Delay(600, ct).ConfigureAwait(false);
                        Check.True((await killer.CommandAsync(kill == "SCRIPT" ? "FUNCTION" : "SCRIPT", "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), what + "the other kind of kill");
                        Check.Equal("+OK\r\n", await killer.CommandAsync(kill, "KILL").ConfigureAwait(false), what + "reply to the kill");
                    }
                    string reply = await a.ReadAsync().WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                    TimeSpan took = clock.Elapsed;
                    string expected = (how.StartsWith("MULTI", StringComparison.Ordinal) ? "-EXECABORT Transaction discarded because of: " : "-ERR ") + (killer == null ? "Script stopped: it ran longer than 1500 ms." : "Script killed by user with SCRIPT KILL...");
                    Check.True(reply.StartsWith(expected, StringComparison.Ordinal), what + "reply " + reply);
                    Check.True(took < TimeSpan.FromMilliseconds(killer == null ? 2500 : 1400) && (killer != null || took > TimeSpan.FromMilliseconds(1400)), what + "it ended after " + took.TotalMilliseconds + " ms");

                    Check.Equal(0L, await ScalarAsync(cluster, "SELECT count(*) FROM pg_locks l JOIN pg_stat_activity p ON p.pid = l.pid WHERE p.datname = current_database() AND l.locktype = 'advisory' AND l.objsubid = 1 AND l.pid <> " + holder.ProcessID + " AND (NOT l.granted OR ((l.classid::bigint << 32) | l.objid::bigint) IN (" + KeyLockOrder.LockId(container, low) + "," + KeyLockOrder.LockId(container, high) + "))", ct).ConfigureAwait(false), what + "locks left");
                    clock.Restart();
                    Check.Equal(":7\r\n", await other.CommandAsync("EVAL", "return 7", "0").ConfigureAwait(false), what + "the only slot is free");
                    Check.True(clock.Elapsed < TimeSpan.FromMilliseconds(700), what + "the slot came back after " + clock.Elapsed.TotalMilliseconds + " ms");
                    Check.Equal("$1\r\n0\r\n", await other.CommandAsync("GET", high).ConfigureAwait(false), what + "its write");
                    Check.Equal("$1\r\n0\r\n", await other.CommandAsync("GET", "m").ConfigureAwait(false), what + "the write of the transaction");
                    Check.True((await other.CommandAsync(kill, "KILL").ConfigureAwait(false)).StartsWith("-NOTBUSY", StringComparison.Ordinal), what + "nothing left to kill");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static async Task<object?> ScalarAsync(TwoNodeCluster cluster, string sql, CancellationToken token)
        {
            await using NpgsqlConnection connection = new NpgsqlConnection(TestEnvironment.SettingsFor(cluster.DatabaseName).BuildConnectionString());
            await connection.OpenAsync(token).ConfigureAwait(false);
            await using NpgsqlCommand command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync(token).ConfigureAwait(false);
        }

        private static async Task StartScriptAsync(RespPushClient client, CancellationToken token)
        {
            await client.CommandAsync("CONFIG", "SET", "busy-reply-threshold", "200").ConfigureAwait(false);
            await client.SendAsync("EVAL", Endless, "0").ConfigureAwait(false);
            await Task.Delay(1000, token).ConfigureAwait(false);
        }

        private static async Task StartFunctionAsync(RespPushClient client, CancellationToken token)
        {
            await client.CommandAsync("FUNCTION", "LOAD", "REPLACE", "#!lua name=endless\nredis.register_function('endless', function() " + Endless + " end)").ConfigureAwait(false);
            await client.SendAsync("FCALL", "endless", "0").ConfigureAwait(false);
            await Task.Delay(1000, token).ConfigureAwait(false);
        }

        #endregion
    }
}
