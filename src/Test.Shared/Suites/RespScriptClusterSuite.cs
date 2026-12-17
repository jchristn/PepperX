namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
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
