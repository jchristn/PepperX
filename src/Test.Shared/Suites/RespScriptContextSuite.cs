namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Shared;
    using Touchstone.Core;

    /// <summary>
    /// T-SCTX: <c>PEPPERX.SCRIPTCONTEXT</c> and <c>PEPPERX.SCRIPTDENIALS</c>, with which PepperX.Warden tells a node what the
    /// scripts of a tenant may do.
    /// </summary>
    public static class RespScriptContextSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that Memory mode does not run.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>();

        #endregion

        #region Private-Members

        private const string SuiteId = "RespScriptContext";
        private const string All = "\"get\",\"set\",\"select\",\"move\",\"copy\",\"flushall\",\"flushdb\",\"publish\",\"spublish\",\"ping\",\"dbsize\",\"object|encoding\"";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.Add(Case("T-SCTX-01", "A script runs the commands that its container allows and no others", CommandsAsync));
            cases.Add(Case("T-SCTX-02", "Database numbers are those of the context, for SELECT, MOVE, COPY ... DB, and FLUSHALL", DatabasesAsync));
            cases.Add(Case("T-SCTX-03", "A command that touches two databases must be allowed in both", CrossDatabaseAsync));
            cases.Add(Case("T-SCTX-04", "Refused commands are reported once, also when the script hides them", DenialsAsync));
            cases.Add(Case("T-SCTX-05", "Scopes separate scripts and libraries, and the prefix separates channels", ScopesAsync));
            cases.Add(Case("T-SCTX-06", "A context that is not valid is refused, and the one before it stays", InvalidAsync));
            cases.Add(Case("T-SCTX-07", "Inside MULTI a context applies at once; RESET removes it", MultiAsync));
            cases.Add(Case("T-SCTX-08", "The context lowers the time limit and the number of scripts, and cannot raise them", LimitsAsync));
            cases.Add(Case("T-SCTX-09", "A script that may reach other databases holds only those of its context", HoldsAsync));
            cases.Add(Case("T-SCTX-10", "A context for every database keeps the numbers of the server", AnyDatabaseAsync));
            cases.Add(Case("T-SCTX-11", "A script never creates a container that its context names", MissingAsync));
            cases.Add(Case("T-SCTX-12", "Two database numbers may select one container", SharedAsync));
            return new TestSuiteDescriptor(SuiteId, "Script contexts over RESP (T-SCTX)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<RestTestServer, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string p = "ctx" + Guid.NewGuid().ToString("N").Substring(0, 8);
                try
                {
                    await body(server, p, ct).ConfigureAwait(false);
                }
                finally
                {
                    foreach (string suffix in new string[] { "a", "b", "c", "d" })
                        (await server.Client.DeleteAsync("/v1.0/containers/" + p + suffix + "?force=true", CancellationToken.None).ConfigureAwait(false)).Dispose();
                }
            }, skipReason: skip);
        }

        private static string Entry(string name, int? database, int commands)
        {
            return "{\"Name\":\"" + name + "\"" + (database == null ? String.Empty : ",\"Database\":" + database.Value.ToString(CultureInfo.InvariantCulture)) + ",\"Commands\":" + commands.ToString(CultureInfo.InvariantCulture) + "}";
        }

        private static string Json(string scope, string sets, string extra, params string[] containers)
        {
            return "{\"Scope\":\"" + scope + "\",\"CommandSets\":[" + sets + "],\"Containers\":[" + String.Join(',', containers) + "]" + extra + "}";
        }

        private static async Task<RespPushClient> ConnectAsync(RestTestServer server, string container, string? json, CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SELECT", container).ConfigureAwait(false), "select");
            await client.CommandAsync("DBSIZE").ConfigureAwait(false);
            if (json != null) Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SCRIPTCONTEXT", json).ConfigureAwait(false), "context");
            return client;
        }

        private static string Refused(string command)
        {
            return "-ERR ACL failure in script: User default has no permissions to run the '" + command + "' command\r\n";
        }

        private static Task<string> EvalAsync(RespPushClient client, string body, params string[] rest)
        {
            return client.CommandAsync(new string[] { "EVAL", body }.Concat(rest.Length == 0 ? new string[] { "0" } : rest).ToArray());
        }

        private static async Task CommandsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server, p + "a", Json("t:1", "[\"get\",\"set\",\"object|encoding\",\"ping\"]", String.Empty, Entry(p + "a", 0, 0)), token).ConfigureAwait(false);
            Check.Equal("$1\r\n1\r\n", await EvalAsync(client, "redis.call('set', 'k', 1) return redis.call('get', 'k')").ConfigureAwait(false), "allowed");
            Check.Equal("$3\r\nint\r\n", await EvalAsync(client, "return redis.call('object', 'encoding', 'k')").ConfigureAwait(false), "a subcommand");
            foreach (string[] one in new string[][] { new string[] { "del", "'k'" }, new string[] { "keys", "'*'" }, new string[] { "info", "'server'" }, new string[] { "publish", "'c', 'm'" }, new string[] { "command", String.Empty } })
                Check.Equal(Refused(one[0]), await EvalAsync(client, "return redis.pcall('" + one[0] + "'" + (one[1].Length == 0 ? String.Empty : ", " + one[1]) + ")").ConfigureAwait(false), one[0]);
            Check.Equal(Refused("object|freq"), await EvalAsync(client, "return redis.pcall('object', 'freq', 'k')").ConfigureAwait(false), "another subcommand");
            Check.Equal("*2\r\n:1\r\n$-1\r\n", await EvalAsync(client, "return {redis.acl_check_cmd('get', 'k'), redis.acl_check_cmd('del', 'k')}").ConfigureAwait(false), "acl_check_cmd");
            Check.Equal("-ERR This Redis command is not allowed from script script:", (await EvalAsync(client, "return redis.call('pepperx.scriptcontext', '{}')").ConfigureAwait(false)).Substring(0, 58), "not from a script");
            Check.Equal(":1\r\n", await client.CommandAsync("DEL", "k").ConfigureAwait(false), "commands outside scripts are not affected");

            using RespPushClient unlisted = await ConnectAsync(server, p + "b", Json("t:1", "[" + All + "]", String.Empty, Entry(p + "a", 0, 0)), token).ConfigureAwait(false);
            Check.Equal(Refused("ping"), await EvalAsync(unlisted, "return redis.pcall('ping')").ConfigureAwait(false), "a container that is not listed");
        }

        private static async Task DatabasesAsync(RestTestServer server, string p, CancellationToken token)
        {
            // Another caller's database 3 must not be reachable, nor change.
            using RespPushClient outside = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await outside.CommandAsync("SELECT", "3").ConfigureAwait(false);
            await outside.CommandAsync("SET", p, "outside").ConfigureAwait(false);
            using RespPushClient b = await ConnectAsync(server, p + "b", null, token).ConfigureAwait(false);
            string json = Json("t:1", "[" + All + "]", ",\"AllowCrossDatabase\":true", Entry(p + "a", 0, 0), Entry(p + "b", 3, 0));
            using RespPushClient client = await ConnectAsync(server, p + "a", json, token).ConfigureAwait(false);
            Check.Equal("$-1\r\n", await EvalAsync(client, "redis.call('select', 3) local before = redis.call('get', ARGV[1]) redis.call('set', ARGV[1], 'inside') return before", "0", p).ConfigureAwait(false), "SELECT 3 is the listed container");
            Check.Equal("$6\r\ninside\r\n", await b.CommandAsync("GET", p).ConfigureAwait(false), "written there");
            Check.Equal("$7\r\noutside\r\n", await outside.CommandAsync("GET", p).ConfigureAwait(false), "the server's database 3");
            Check.Equal(Refused("select"), await EvalAsync(client, "return redis.pcall('select', 4)").ConfigureAwait(false), "a number that is not listed");
            Check.Equal("-ERR value is not an integer or out of range\r\n", await EvalAsync(client, "return redis.pcall('select', 'x')").ConfigureAwait(false), "no number");

            Check.Equal("*2\r\n:1\r\n:1\r\n", await EvalAsync(client, "redis.call('set', 'm', 1) redis.call('set', 'c', 2) return {redis.call('move', 'm', 3), redis.call('copy', 'c', 'c2', 'DB', 3)}").ConfigureAwait(false), "MOVE and COPY");
            Check.Equal("$1\r\n1\r\n", await b.CommandAsync("GET", "m").ConfigureAwait(false), "moved");
            Check.Equal("$1\r\n2\r\n", await b.CommandAsync("GET", "c2").ConfigureAwait(false), "copied");
            foreach (string command in new string[] { "return redis.pcall('move', 'c', 4)", "return redis.pcall('copy', 'c', 'd', 'DB', 4)", "return redis.pcall('copy', 'c', 'd', 'REPLACE', 'db', '4')" })
                Check.True((await EvalAsync(client, command).ConfigureAwait(false)).StartsWith("-ERR ACL failure in script", StringComparison.Ordinal), command);

            Check.Equal("+OK\r\n", await EvalAsync(client, "return redis.call('flushall')").ConfigureAwait(false), "FLUSHALL");
            Check.Equal(":0\r\n", await b.CommandAsync("DBSIZE").ConfigureAwait(false), "a listed database is empty");
            Check.Equal("$7\r\noutside\r\n", await outside.CommandAsync("GET", p).ConfigureAwait(false), "other databases are not");
            await outside.CommandAsync("DEL", p).ConfigureAwait(false);
        }

        private static async Task CrossDatabaseAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient b = await ConnectAsync(server, p + "b", null, token).ConfigureAwait(false);
            string[] containers = new string[] { Entry(p + "a", 0, 0), Entry(p + "b", 1, 1) };
            using RespPushClient client = await ConnectAsync(server, p + "a", Json("t:1", "[" + All + "],[\"get\",\"select\"]", ",\"AllowCrossDatabase\":true", containers), token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await EvalAsync(client, "return redis.call('set', 'k', 1)").ConfigureAwait(false), "set");
            Check.Equal(Refused("move"), await EvalAsync(client, "return redis.pcall('move', 'k', 1)").ConfigureAwait(false), "MOVE into a database that does not allow it");
            Check.Equal(Refused("copy"), await EvalAsync(client, "return redis.pcall('copy', 'k', 'k', 'DB', 1)").ConfigureAwait(false), "COPY");
            Check.Equal(Refused("flushall"), await EvalAsync(client, "return redis.pcall('flushall')").ConfigureAwait(false), "FLUSHALL");
            Check.Equal(Refused("set"), await EvalAsync(client, "redis.call('select', 1) return redis.pcall('set', 'k', 1)").ConfigureAwait(false), "SET after SELECT");
            Check.Equal(":1\r\n", await EvalAsync(client, "return redis.call('copy', 'k', 'k2')").ConfigureAwait(false), "COPY in one database");

            await client.CommandAsync("PEPPERX.SCRIPTCONTEXT", Json("t:1", "[" + All + "]", String.Empty, Entry(p + "a", 0, 0), Entry(p + "b", 1, 0))).ConfigureAwait(false);
            Check.Equal(Refused("move"), await EvalAsync(client, "return redis.pcall('move', 'k', 1)").ConfigureAwait(false), "MOVE without AllowCrossDatabase");
            Check.Equal(Refused("copy"), await EvalAsync(client, "return redis.pcall('copy', 'k', 'k3', 'DB', 0)").ConfigureAwait(false), "COPY ... DB without it");
            Check.Equal(":1\r\n", await EvalAsync(client, "return redis.call('copy', 'k', 'k3')").ConfigureAwait(false), "COPY");
            Check.Equal(":0\r\n", await b.CommandAsync("DBSIZE").ConfigureAwait(false), "nothing arrived");
        }

        private static async Task DenialsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server, p + "a", Json("t:1", "[\"get\",\"select\"]", String.Empty, Entry(p + "a", 0, 0)), token).ConfigureAwait(false);
            Check.Equal("*0\r\n", await client.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false), "none yet");
            string body = "for i = 1, 3 do redis.pcall('del', 'k') end pcall(redis.call, 'select', 7) redis.call('get', 'k') return 'fine'";
            Check.Equal("$4\r\nfine\r\n", await EvalAsync(client, body).ConfigureAwait(false), "the caller sees nothing");
            string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(body)));
            string expected = "*2\r\n*3\r\n$3\r\ndel\r\n$40\r\n" + sha + "\r\n:3\r\n*3\r\n$6\r\nselect\r\n$40\r\n" + sha + "\r\n:1\r\n";
            Check.Equal(expected, await client.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false), "reported");
            Check.Equal("*0\r\n", await client.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false), "once");
            string various = "for i = 1, 100 do redis.pcall(redis.sha1hex(i)) end for _, c in ipairs({'set','incr','decr','append','strlen','setnx','getset','getdel','getex','mget','mset','hset','hget','hdel','hlen','lpush','rpush','lpop','rpop','llen','sadd','srem','scard','zadd','zrem','zcard','xadd','xlen','xdel','ttl','pttl','persist','type','exists','unlink','touch'}) do for n = 1, 4 do redis.pcall(c, 'a', 'b', 'c') end end";
            for (int i = 0; i < 2; i++) await EvalAsync(client, various + " -- " + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            string many = await client.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false);
            int count = Int32.Parse(many.Substring(1, many.IndexOf('\r') - 1), CultureInfo.InvariantCulture);
            Check.Equal(33, count, "32 refusals, and the number of the others");
            Check.True(System.Text.RegularExpressions.Regex.IsMatch(many, "\\*3\r\n\\$1\r\n\\*\r\n\\$0\r\n\r\n:[1-9][0-9]*\r\n$"), "the last entry: " + many.Substring(many.Length - 40));

            // Also the refusals of one script beyond the 32 are counted.
            string single = "local n = 0 for _, c in ipairs({'del','unlink','exists','type','ttl','pttl','persist','expiretime','pexpiretime','strlen','incr','decr','getdel','getex','llen','lpop','rpop','scard','smembers','spop','srandmember','hlen','hkeys','hvals','hgetall','hrandfield','zcard','zpopmin','zpopmax','zrandmember','xlen','pfcount','touch','mget'}) do "
                + "for i = 1, 3 do local r = redis.pcall(c, 'k') if type(r) == 'table' and r.err and string.find(r.err, 'has no permissions') then n = n + 1 end end end return n";
            Check.Equal(":102\r\n", await EvalAsync(client, single).ConfigureAwait(false), "refused, 34 commands three times");
            string listed = await client.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false);
            Check.True(listed.StartsWith("*33\r\n", StringComparison.Ordinal) && listed.EndsWith("*3\r\n$1\r\n*\r\n$0\r\n\r\n:6\r\n", StringComparison.Ordinal), "32 listed, 6 counted: " + listed.Substring(listed.Length - 40));
            using RespPushClient free = await ConnectAsync(server, p + "a", null, token).ConfigureAwait(false);
            Check.Equal("*0\r\n", await free.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false), "without a context");
        }

        private static async Task ScopesAsync(RestTestServer server, string p, CancellationToken token)
        {
            string one = p + "1";
            string two = p + "2";
            using RespPushClient a = await ConnectAsync(server, p + "a", Json(one, "[" + All + "]", ",\"ChannelPrefix\":\"" + one + ":\"", Entry(p + "a", 0, 0)), token).ConfigureAwait(false);
            using RespPushClient b = await ConnectAsync(server, p + "b", Json(two, "[" + All + "]", ",\"ChannelPrefix\":\"" + two + ":\"", Entry(p + "b", 0, 0)), token).ConfigureAwait(false);
            string sha = (await a.CommandAsync("SCRIPT", "LOAD", "return '" + p + "'").ConfigureAwait(false)).Substring(5, 40);
            Check.Equal("*1\r\n:1\r\n", await a.CommandAsync("SCRIPT", "EXISTS", sha).ConfigureAwait(false), "loaded");
            Check.Equal("*1\r\n:0\r\n", await b.CommandAsync("SCRIPT", "EXISTS", sha).ConfigureAwait(false), "not in the other scope");
            Check.Equal("-NOSCRIPT No matching script. Please use EVAL.\r\n", await b.CommandAsync("EVALSHA", sha, "0").ConfigureAwait(false), "EVALSHA");
            foreach (RespPushClient client in new RespPushClient[] { a, b })
                Check.Equal("$3\r\nlib\r\n", await client.CommandAsync("FUNCTION", "LOAD", "#!lua name=lib\nredis.register_function('f', function() redis.log(3, 'x') return redis.call('publish', 'news', '" + (ReferenceEquals(client, a) ? "one" : "two") + "') end)").ConfigureAwait(false), "the same library name");

            using RespPushClient listener = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await listener.SendAsync("SUBSCRIBE", one + ":news", two + ":news", "news").ConfigureAwait(false);
            for (int i = 0; i < 3; i++) await listener.ReadAsync().ConfigureAwait(false);
            Check.Equal(":1\r\n", await a.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "one receiver");
            string message = await listener.ReadAsync().ConfigureAwait(false);
            Check.True(message.Contains("\r\n" + one + ":news\r\n$3\r\none\r\n", StringComparison.Ordinal), "with the prefix: " + message);
            Check.Equal(":1\r\n", await b.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "the other scope");
            message = await listener.ReadAsync().ConfigureAwait(false);
            Check.True(message.Contains("\r\n" + two + ":news\r\n$3\r\ntwo\r\n", StringComparison.Ordinal), "its own library and prefix: " + message);

            Check.Equal("+OK\r\n", await a.CommandAsync("FUNCTION", "FLUSH").ConfigureAwait(false), "flush");
            Check.Equal("+OK\r\n", await a.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false), "flush scripts");
            Check.Equal("-ERR Function not found\r\n", await a.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "gone");
            Check.Equal(":1\r\n", await b.CommandAsync("FCALL", "f", "0").ConfigureAwait(false), "the other scope keeps its library");
            await b.CommandAsync("FUNCTION", "FLUSH").ConfigureAwait(false);
        }

        private static async Task InvalidAsync(RestTestServer server, string p, CancellationToken token)
        {
            string good = Json("t:1", "[\"get\"]", String.Empty, Entry(p + "a", 0, 0));
            using RespPushClient client = await ConnectAsync(server, p + "a", good, token).ConfigureAwait(false);
            string[] bad = new string[]
            {
                "", "x", "null", "[]", "{}", "{\"Scope\":\"a\"}",
                "{\"Scope\":\"a\",\"CommandSets\":[[]]}",
                "{\"Scope\":\"a\",\"CommandSets\":[[]],\"AnyDatabase\":0,\"Containers\":[]}",
                "{\"Scope\":\"a\",\"CommandSets\":[[]],\"AnyDatabase\":1}",
                "{\"Scope\":\"a\",\"CommandSets\":[null],\"AnyDatabase\":0}",
                "{\"CommandSets\":[[]],\"AnyDatabase\":0}",
                good.Replace("\"Scope\"", "\"DenyAlso\":[\"get\"],\"Scope\"", StringComparison.Ordinal),
                Json("t:1", "[]", String.Empty, Entry(p + "a", 0, 1)),
                Json("t:1", "[]", String.Empty, Entry(p + "a", -1, 0)),
                Json("t:1", "[]", String.Empty, Entry(p + "a", 0, 0), Entry(p + "b", 0, 0)),
                Json("t:1", "[],[]", String.Empty, Entry(p + "a", 0, 0), Entry(p + "a", 1, 1)),
                Json("t:1", "[]", String.Empty, Entry(p + "a", 0, 0), Entry(p + "a", null, 0)),
                Json("t:1", "[]", String.Empty, Entry("Not Valid", 0, 0)),
                Json("t:1", "[]", ",\"MaxDurationMs\":-1", Entry(p + "a", 0, 0)),
                Json(new string('s', 129), "[]", String.Empty, Entry(p + "a", 0, 0))
            };
            foreach (string json in bad)
            {
                string reply = await client.CommandAsync("PEPPERX.SCRIPTCONTEXT", json).ConfigureAwait(false);
                Check.True(reply.StartsWith("-ERR invalid script context: ", StringComparison.Ordinal), json + " gave " + reply);
            }
            Check.Equal(Refused("ping"), await EvalAsync(client, "return redis.pcall('ping')").ConfigureAwait(false), "the valid one still applies");
        }

        private static async Task SharedAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server, p + "a", Json("t:1", "[" + All + "]", String.Empty, Entry(p + "a", 1, 0), Entry(p + "a", 5, 0)), token).ConfigureAwait(false);
            Check.Equal("$1\r\nv\r\n", await EvalAsync(client, "redis.call('select', 1) redis.call('set', 'k', 'v') redis.call('select', 5) return redis.call('get', 'k')").ConfigureAwait(false), "both numbers are one container");
            Check.Equal("+OK\r\n", await EvalAsync(client, "return redis.call('flushall')").ConfigureAwait(false), "FLUSHALL locks it once");
            Check.Equal(":0\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), "and empties it");
        }

        private static async Task MultiAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server, p + "a", null, token).ConfigureAwait(false);
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SCRIPTCONTEXT", Json("t:1", "[\"set\"]", String.Empty, Entry(p + "a", 0, 0))).ConfigureAwait(false), "not queued");
            await client.CommandAsync("SET", "k", "1").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "return redis.pcall('get', 'k')", "0").ConfigureAwait(false);
            await client.CommandAsync("EVAL", "local name = 'sel' .. 'ect' return redis.pcall(name, 5)", "0").ConfigureAwait(false);
            Check.Equal("*0\r\n", await client.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false), "not queued either");
            Check.Equal("*3\r\n+OK\r\n" + Refused("get") + Refused("select"), await client.CommandAsync("EXEC").ConfigureAwait(false), "EXEC");
            Check.True((await client.CommandAsync("PEPPERX.SCRIPTDENIALS").ConfigureAwait(false)).StartsWith("*2\r\n", StringComparison.Ordinal), "both reported");
            await client.CommandAsync("RESET").ConfigureAwait(false);
            await client.CommandAsync("PEPPERX.SELECT", p + "a").ConfigureAwait(false);
            Check.Equal("$1\r\n1\r\n", await EvalAsync(client, "return redis.pcall('get', 'k')").ConfigureAwait(false), "no rules after RESET");
        }

        private static async Task LimitsAsync(RestTestServer server, string p, CancellationToken token)
        {
            string entry = Entry(p + "a", 0, 0);
            using RespPushClient client = await ConnectAsync(server, p + "a", Json(p, "[\"ping\"]", ",\"MaxDurationMs\":300,\"MaxConcurrent\":1", entry), token).ConfigureAwait(false);
            long start = Stopwatch.GetTimestamp();
            string stopped = await EvalAsync(client, "while true do end").ConfigureAwait(false);
            Check.True(stopped.StartsWith("-ERR Script stopped: it ran longer than 300 ms.", StringComparison.Ordinal), stopped);
            Check.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(10), "soon");

            using RespPushClient second = await ConnectAsync(server, p + "b", Json(p, "[\"ping\"]", ",\"MaxDurationMs\":2000,\"MaxConcurrent\":1", Entry(p + "b", 0, 0)), token).ConfigureAwait(false);
            using RespPushClient stranger = await ConnectAsync(server, p + "c", Json(p + "x", "[\"ping\"]", String.Empty, Entry(p + "c", 0, 0)), token).ConfigureAwait(false);
            await second.SendAsync("EVAL", "while true do end", "0").ConfigureAwait(false);
            await Task.Delay(300, token).ConfigureAwait(false);
            start = Stopwatch.GetTimestamp();
            await client.SendAsync("EVAL", "return 1", "0").ConfigureAwait(false);
            Check.Equal(":1\r\n", await EvalAsync(stranger, "return 1").ConfigureAwait(false), "another scope");
            TimeSpan free = Stopwatch.GetElapsedTime(start);
            Check.Equal(":1\r\n", await client.ReadAsync().ConfigureAwait(false), "after the first script of the scope");
            TimeSpan waited = Stopwatch.GetElapsedTime(start);
            Check.True(waited > TimeSpan.FromMilliseconds(800) && free < waited, "one script of the scope at a time: " + free + " and " + waited);
            Check.True((await second.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR Script stopped", StringComparison.Ordinal), "the long one");

            await using RestTestServer own = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.MaxDurationMs = 200, token).ConfigureAwait(false);
            using RespPushClient strict = await ConnectAsync(own, p + "a", Json(p, "[\"ping\"]", ",\"MaxDurationMs\":60000", entry), token).ConfigureAwait(false);
            stopped = await EvalAsync(strict, "while true do end").ConfigureAwait(false);
            Check.True(stopped.StartsWith("-ERR Script stopped: it ran longer than 200 ms.", StringComparison.Ordinal), "the server's limit: " + stopped);
        }

        private static async Task HoldsAsync(RestTestServer server, string p, CancellationToken token)
        {
            string json = Json(p, "[" + All + "]", ",\"AllowCrossDatabase\":true", Entry(p + "a", 0, 0), Entry(p + "b", 1, 0));
            using RespPushClient b = await ConnectAsync(server, p + "b", null, token).ConfigureAwait(false);
            using RespPushClient c = await ConnectAsync(server, p + "c", null, token).ConfigureAwait(false);
            foreach (bool inMulti in new bool[] { false, true })
            {
                using RespPushClient client = await ConnectAsync(server, p + "a", json, token).ConfigureAwait(false);
                await b.CommandAsync("SET", "n", "0").ConfigureAwait(false);
                await c.CommandAsync("SET", "n", "0").ConfigureAwait(false);
                // Reads, waits, and writes back in database 1: an INCR between them would be lost.
                string body = "redis.call('select', 1) local n = redis.call('get', 'n') for i = 1, 2e7 do end redis.call('set', 'n', n + 1) return 1";
                if (inMulti) await client.CommandAsync("MULTI").ConfigureAwait(false);
                await client.SendAsync("EVAL", body, "0").ConfigureAwait(false);
                if (inMulti)
                {
                    await client.ReadAsync().ConfigureAwait(false);
                    await client.SendAsync("EXEC").ConfigureAwait(false);
                }
                await Task.Delay(100, token).ConfigureAwait(false);
                long start = Stopwatch.GetTimestamp();
                Check.Equal(":1\r\n", await c.CommandAsync("INCR", "n").ConfigureAwait(false), "a container outside the context");
                TimeSpan outside = Stopwatch.GetElapsedTime(start);
                string inside = await b.CommandAsync("INCR", "n").ConfigureAwait(false);
                string done = await client.ReadAsync().ConfigureAwait(false);
                Check.Equal(inMulti ? "*1\r\n:1\r\n" : ":1\r\n", done, "the script");
                Check.Equal("$1\r\n2\r\n", await b.CommandAsync("GET", "n").ConfigureAwait(false), "no update is lost (" + inside.Trim() + ")");
                Check.True(outside < TimeSpan.FromMilliseconds(400), "not blocked: " + outside);
            }

            // Two scripts that each reach the other's database do not deadlock.
            List<Task> tasks = new List<Task>();
            for (int i = 0; i < 4; i++)
            {
                string own = i % 2 == 0 ? p + "a" : p + "b";
                tasks.Add(Task.Run(async () =>
                {
                    using RespPushClient client = await ConnectAsync(server, own, json, token).ConfigureAwait(false);
                    for (int n = 0; n < 50; n++) Check.Equal(":1\r\n", await EvalAsync(client, "for i = 0, 1 do redis.call('select', i) redis.call('set', 'x', redis.call('get', 'x') or 0) end return 1").ConfigureAwait(false), "runs");
                }, token));
            }
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
        }

        private static async Task AnyDatabaseAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("PEPPERX.SCRIPTCONTEXT", "{\"Scope\":\"\",\"CommandSets\":[[" + All + "]],\"AnyDatabase\":0,\"AllowCrossDatabase\":true}").ConfigureAwait(false), "context");
            Check.Equal(":1\r\n", await EvalAsync(client, "redis.call('set', ARGV[1], 1) return redis.call('move', ARGV[1], 5)", "0", p).ConfigureAwait(false), "MOVE");
            Check.Equal(Refused("del"), await EvalAsync(client, "redis.call('select', 5) return redis.pcall('del', ARGV[1])", "0", p).ConfigureAwait(false), "a command that is not listed");
            await client.CommandAsync("SELECT", "5").ConfigureAwait(false);
            Check.Equal(":1\r\n", await client.CommandAsync("DEL", p).ConfigureAwait(false), "it is in the server's database 5");
        }

        private static async Task MissingAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server, p + "a", Json(p, "[" + All + "]", String.Empty, Entry(p + "a", 0, 0), Entry(p + "d", 1, 0)), token).ConfigureAwait(false);
            Check.Equal("-ERR DB index is out of range\r\n", await EvalAsync(client, "return redis.pcall('select', 1)").ConfigureAwait(false), "SELECT");
            using System.Net.Http.HttpResponseMessage answer = await server.Client.GetAsync("/v1.0/containers/" + p + "d", token).ConfigureAwait(false);
            Check.Equal(System.Net.HttpStatusCode.NotFound, answer.StatusCode, "not created");
        }

        #endregion
    }
}
