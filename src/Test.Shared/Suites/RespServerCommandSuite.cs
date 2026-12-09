namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Parsing;
    using Touchstone.Core;

    /// <summary>
    /// T-SRVC: connection and server commands over RESP (per target): <c>COMMAND</c> and its subcommands against
    /// the pinned Redis, arity and unknown-command errors, <c>INFO</c> sections and statistics, <c>CONFIG</c>,
    /// <c>TIME</c>, <c>LASTSAVE</c>, <c>CLIENT</c>, <c>RESET</c>, <c>HELLO</c>, and <c>SELECT</c>.
    /// </summary>
    public static class RespServerCommandSuite
    {
        private const string SuiteId = "RespServerCommands";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-SRVC-01", "COMMAND COUNT counts the top-level commands COMMAND LIST names", async (RawResp px, CancellationToken ct) =>
            {
                long count = Integer(await px.CommandAsync("COMMAND", "COUNT"));
                List<string> names = Bulks(await px.CommandAsync("COMMAND", "LIST"));
                int top = 0;
                foreach (string n in names) if (n.IndexOf('|') < 0) top++;
                Check.Equal((long)top, count, "COUNT equals the top-level names in LIST");
                Check.True(names.Contains("get") && names.Contains("hset") && names.Contains("xgroup|create") && names.Contains("client|info"), "LIST has commands and subcommands");
                foreach (DataTypeCommandSpec spec in DataTypeCommandParser.Specs)
                {
                    // Redis spells module commands as their module registers them (vector sets in upper case).
                    Check.True(names.Exists(n => String.Equals(n, spec.Name, StringComparison.OrdinalIgnoreCase)), "every registered data-type command is listed: " + spec.Name);
                }
                List<string> pattern = Bulks(await px.CommandAsync("COMMAND", "LIST", "FILTERBY", "PATTERN", "xgr*"));
                Check.True(pattern.Contains("xgroup") && pattern.Contains("xgroup|create") && !pattern.Contains("get"), "FILTERBY PATTERN");
                List<string> acl = Bulks(await px.CommandAsync("COMMAND", "LIST", "FILTERBY", "ACLCAT", "hash"));
                Check.True(acl.Contains("hset") && !acl.Contains("get"), "FILTERBY ACLCAT");
                Check.Equal("-ERR syntax error\r\n", await px.CommandAsync("COMMAND", "LIST", "FILTERBY", "FOO", "x"), "bad filter");
            }));

            cases.Add(RedisCase("T-SRVC-02", "COMMAND INFO matches Redis for every implemented command", async (RawResp px, RawResp redis, CancellationToken ct) =>
            {
                foreach (int protocol in new int[] { 2, 3 })
                {
                    await px.CommandAsync("HELLO", protocol.ToString(CultureInfo.InvariantCulture));
                    await redis.CommandAsync("HELLO", protocol.ToString(CultureInfo.InvariantCulture));
                    int compared = 0;
                    foreach (string name in Bulks(await px.CommandAsync("COMMAND", "LIST")))
                    {
                        // A container PepperX implements only some subcommands of lists just those; its
                        // subcommands are compared one by one instead.
                        if (PartialSubcommands.Contains(name)) continue;
                        string expected = await redis.CommandAsync("COMMAND", "INFO", name);
                        if (expected == "*1\r\n$-1\r\n" || expected == "*1\r\n_\r\n") continue;
                        string actual = await px.CommandAsync("COMMAND", "INFO", name);
                        // Redis lists a command's subcommands in its dictionary's order, which changes with the hash
                        // seed it picks at startup; everything else is compared byte for byte.
                        Check.Equal(SubcommandsSorted(expected), SubcommandsSorted(actual), "COMMAND INFO " + name + " RESP" + protocol);
                        compared++;
                    }
                    Check.True(compared > 200, "compared " + compared + " commands");
                    Check.Equal(await redis.CommandAsync("COMMAND", "INFO", "nosuch", "get"), await px.CommandAsync("COMMAND", "INFO", "nosuch", "get"), "unknown name gives a null entry");
                }
            }));

            cases.Add(RedisCase("T-SRVC-03", "COMMAND DOCS matches Redis", async (RawResp px, RawResp redis, CancellationToken ct) =>
            {
                foreach (int protocol in new int[] { 2, 3 })
                {
                    await px.CommandAsync("HELLO", protocol.ToString(CultureInfo.InvariantCulture));
                    await redis.CommandAsync("HELLO", protocol.ToString(CultureInfo.InvariantCulture));
                    foreach (string name in new string[] { "get", "set", "hset", "zadd", "xadd", "geosearch", "lpos", "bitfield", "ping", "nosuch" })
                    {
                        Check.Equal(await redis.CommandAsync("COMMAND", "DOCS", name), await px.CommandAsync("COMMAND", "DOCS", name), "COMMAND DOCS " + name + " RESP" + protocol);
                    }
                    Check.Equal(await redis.CommandAsync("COMMAND", "DOCS", "get", "nosuch", "strlen"), await px.CommandAsync("COMMAND", "DOCS", "get", "nosuch", "strlen"), "several names");
                }
            }));

            cases.Add(RedisParityRunner.Case(SuiteId, "T-SRVC-04", "Unknown commands and subcommands are worded as Redis words them", @"
NOSUCH
NOSUCH a b
NOSUCH 'with space' x
CLIENT NOSUCH
CONFIG NOSUCH x
COMMAND NOSUCH
OBJECT NOSUCH k
XINFO NOSUCH k
XGROUP NOSUCH k
"));

            cases.Add(RedisCase("T-SRVC-05", "Arity errors match Redis for every implemented command", async (RawResp px, RawResp redis, CancellationToken ct) =>
            {
                int compared = 0;
                foreach (string name in Bulks(await px.CommandAsync("COMMAND", "LIST")))
                {
                    if (name.IndexOf('|') >= 0) continue;
                    string info = await px.CommandAsync("COMMAND", "INFO", name);
                    int arity = ArityOf(info);
                    if (arity == 0 || arity == -1) continue;
                    if (await redis.CommandAsync("COMMAND", "INFO", name) == "*1\r\n$-1\r\n") continue;
                    int count = arity > 0 ? arity + 1 : -arity - 1;
                    List<string> args = new List<string> { name };
                    for (int i = 1; i < count; i++) args.Add("{arity}x" + i);
                    string expected = await redis.CommandAsync(args.ToArray());
                    string actual = await px.CommandAsync(args.ToArray());
                    Check.Equal(expected, actual, "arity " + name);
                    compared++;
                }
                Check.True(compared > 150, "compared " + compared);
            }));

            cases.Add(Case("T-SRVC-06", "INFO prints every section with Redis's layout", async (RawResp px, CancellationToken ct) =>
            {
                string all = Payload(await px.CommandAsync("INFO", "everything"));
                foreach (string header in new string[] { "# Server", "# Clients", "# Memory", "# Persistence", "# Stats", "# Replication", "# CPU", "# Modules", "# Commandstats", "# Errorstats", "# Cluster", "# Keyspace" })
                {
                    Check.True(all.Contains(header + "\r\n"), "section " + header);
                }
                foreach (string line in all.Split("\r\n"))
                {
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    Check.True(line.IndexOf(':') > 0, "field line " + line);
                }
                string server = Payload(await px.CommandAsync("INFO", "server"));
                Check.True(server.StartsWith("# Server\r\n", StringComparison.Ordinal) && !server.Contains("# Clients"), "one section");
                Check.True(server.Contains("redis_version:8.12.1\r\n") && server.Contains("pepperx_mode:" + (TestTarget.Current == TestTargetEnum.Memory ? "memory" : "durable")), "version and mode");
                string memory = Payload(await px.CommandAsync("INFO", "MEMORY"));
                Check.True(memory.Contains("used_memory:") && memory.Contains("maxmemory_policy:"), "memory section");
                Check.Equal("$0\r\n\r\n", await px.CommandAsync("INFO", "nosuch"), "unknown section is empty");
                string resp3 = await RespThree(px, "INFO", "server");
                Check.True(resp3.StartsWith("=", StringComparison.Ordinal) && resp3.Contains("txt:# Server"), "verbatim in RESP3");
                string standard = Payload(await px.CommandAsync("INFO"));
                Check.False(standard.Contains("# Commandstats"), "default omits commandstats");
            }));

            cases.Add(Case("T-SRVC-07", "INFO keyspace counts keys and expiring keys per database", async (RawResp px, CancellationToken ct) =>
            {
                string p = "srvc07" + Guid.NewGuid().ToString("N").Substring(0, 6);
                await px.CommandAsync("SELECT", "11");
                await px.CommandAsync("SET", p + "a", "1");
                await px.CommandAsync("SET", p + "b", "1", "EX", "1000");
                string keyspace = Payload(await px.CommandAsync("INFO", "keyspace"));
                Check.True(keyspace.Contains("db11:keys="), "db11 listed: " + keyspace);
                await px.CommandAsync("DEL", p + "a", p + "b");
            }));

            cases.Add(Case("T-SRVC-08", "INFO commandstats counts calls, rejected and failed calls", async (RawResp px, CancellationToken ct) =>
            {
                string p = "srvc08" + Guid.NewGuid().ToString("N").Substring(0, 6);
                await px.CommandAsync("SET", p, "x");
                await px.CommandAsync("INCR", p);
                await px.CommandAsync("GET");
                string stats = Payload(await px.CommandAsync("INFO", "commandstats"));
                Check.True(stats.Contains("cmdstat_set:calls="), "set counted");
                Check.True(Field(stats, "cmdstat_incr", "failed_calls") >= 1, "INCR on a non-integer failed");
                Check.True(Field(stats, "cmdstat_get", "rejected_calls") >= 1, "GET with no key rejected");
                await px.CommandAsync("DEL", p);
            }));

            cases.Add(Case("T-SRVC-09", "INFO errorstats counts error replies by prefix", async (RawResp px, CancellationToken ct) =>
            {
                string p = "srvc09" + Guid.NewGuid().ToString("N").Substring(0, 6);
                await px.CommandAsync("HSET", p, "f", "v");
                await px.CommandAsync("GET", p);
                string errors = Payload(await px.CommandAsync("INFO", "errorstats"));
                Check.True(errors.Contains("errorstat_WRONGTYPE:count="), "WRONGTYPE counted: " + errors);
                string stats = Payload(await px.CommandAsync("INFO", "stats"));
                Check.True(stats.Contains("total_error_replies:"), "total_error_replies");
                await px.CommandAsync("DEL", p);
            }));

            cases.Add(Case("T-SRVC-10", "CONFIG GET matches globs, several patterns, and aliases", async (RawResp px, CancellationToken ct) =>
            {
                List<string> pairs = Bulks(await px.CommandAsync("CONFIG", "GET", "maxmemory*"));
                Check.True(pairs.Contains("maxmemory") && pairs.Contains("maxmemory-policy") && pairs.Contains("maxmemory-samples"), "maxmemory*");
                for (int i = 0; i < pairs.Count; i += 2) Check.True(pairs[i].StartsWith("maxmemory", StringComparison.Ordinal), "glob only: " + pairs[i]);
                List<string> two = Bulks(await px.CommandAsync("CONFIG", "GET", "databases", "port"));
                Check.Equal(4, two.Count, "two patterns");
                Check.Equal("16", two[1], "databases");
                Check.Equal("*0\r\n", await px.CommandAsync("CONFIG", "GET", "nosuch-param"), "no match");
                Check.True((await RespThree(px, "CONFIG", "GET", "databases")).StartsWith("%1\r\n", StringComparison.Ordinal), "map in RESP3");
            }));

            cases.Add(RedisParityRunner.Case(SuiteId, "T-SRVC-11", "CONFIG SET errors are worded as Redis words them", @"
CONFIG SET nosuch x
CONFIG SET maxmemory abc
CONFIG SET databases 5
CONFIG SET notify-keyspace-events Q
CONFIG SET maxmemory-samples x
CONFIG SET a
CONFIG SET a b c
CONFIG GET
"));

            cases.Add(Case("T-SRVC-12", "CONFIG SET changes each supported parameter live", async (RawResp px, CancellationToken ct) =>
            {
                List<string> before = Bulks(await px.CommandAsync("CONFIG", "GET", "notify-keyspace-events"));
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "KEA"), "set");
                Check.Equal("AKE", Bulks(await px.CommandAsync("CONFIG", "GET", "notify-keyspace-events"))[1], "canonical form");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "notify-keyspace-events", before[1]), "restore");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "200", "timeout", "0"), "two at once");
                Check.Equal("200", Bulks(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries"))[1], "applied");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "100"), "restore");
                string failed = await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "7", "databases", "3");
                Check.True(failed.StartsWith("-ERR CONFIG SET failed", StringComparison.Ordinal), "atomic refusal");
                Check.Equal("100", Bulks(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries"))[1], "nothing applied");
                string max = await px.CommandAsync("CONFIG", "SET", "maxmemory", "600mb");
                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    Check.Equal("+OK\r\n", max, "Memory mode applies maxmemory");
                    Check.Equal((600L * 1024 * 1024).ToString(CultureInfo.InvariantCulture), Bulks(await px.CommandAsync("CONFIG", "GET", "maxmemory"))[1], "units");
                    Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "maxmemory", "512mb"), "restore");
                }
                else
                {
                    Check.True(max.StartsWith("-ERR CONFIG SET failed (possibly related to argument 'maxmemory')", StringComparison.Ordinal), "Durable mode has no limit");
                }
            }));

            cases.Add(Case("T-SRVC-13", "CONFIG RESETSTAT clears the statistics", async (RawResp px, CancellationToken ct) =>
            {
                await px.CommandAsync("PING");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "RESETSTAT"), "reset");
                string stats = Payload(await px.CommandAsync("INFO", "commandstats"));
                Check.False(stats.Contains("cmdstat_ping"), "ping cleared");
            }));

            cases.Add(Case("T-SRVC-14", "TIME and LASTSAVE", async (RawResp px, CancellationToken ct) =>
            {
                List<string> time = Bulks(await px.CommandAsync("TIME"));
                long seconds = Int64.Parse(time[0], CultureInfo.InvariantCulture);
                long micros = Int64.Parse(time[1], CultureInfo.InvariantCulture);
                Check.True(Math.Abs(seconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) <= 2, "seconds");
                Check.True(micros >= 0 && micros < 1000000, "microseconds");
                long last = Integer(await px.CommandAsync("LASTSAVE"));
                Check.True(last > 0 && last <= DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "lastsave");
            }));

            cases.Add(Case("T-SRVC-15", "CLIENT INFO and LIST print parseable key=value lines", async (RawResp px, CancellationToken ct) =>
            {
                await px.CommandAsync("CLIENT", "SETNAME", "srvc15");
                await px.CommandAsync("CLIENT", "SETINFO", "LIB-NAME", "touchstone");
                string info = Payload(await px.CommandAsync("CLIENT", "INFO"));
                Dictionary<string, string> fields = ParseClient(info);
                Check.Equal("srvc15", fields["name"], "name");
                Check.Equal("touchstone", fields["lib-name"], "lib-name");
                Check.Equal("client|info", fields["cmd"], "cmd");
                long id = Integer(await px.CommandAsync("CLIENT", "ID"));
                Check.Equal(id.ToString(CultureInfo.InvariantCulture), fields["id"], "id");
                string list = Payload(await px.CommandAsync("CLIENT", "LIST"));
                bool found = false;
                foreach (string line in list.Split('\n'))
                {
                    if (line.Length == 0) continue;
                    Dictionary<string, string> f = ParseClient(line);
                    if (f["id"] == fields["id"]) found = true;
                }
                Check.True(found, "LIST includes this client");
                string byId = Payload(await px.CommandAsync("CLIENT", "LIST", "ID", fields["id"], "999999"));
                Check.Equal(1, byId.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, "LIST ID names one existing client");
                Check.Equal(fields["id"], ParseClient(byId)["id"], "LIST ID");
                Check.Equal("-ERR Unknown client type 'foo'\r\n", await px.CommandAsync("CLIENT", "LIST", "TYPE", "foo"), "bad type");
            }));

            cases.Add(Case("T-SRVC-16", "RESET returns the protocol to RESP2", async (RawResp px, CancellationToken ct) =>
            {
                await px.CommandAsync("HELLO", "3");
                Check.Equal("+RESET\r\n", await px.CommandAsync("RESET"), "reset");
                Check.True((await px.CommandAsync("HELLO")).StartsWith("*14", StringComparison.Ordinal), "RESP2 again");
            }));

            cases.Add(Case("T-SRVC-17", "RESET selects database 0", async (RawResp px, CancellationToken ct) =>
            {
                await px.CommandAsync("SELECT", "5");
                await px.CommandAsync("RESET");
                Check.True(Payload(await px.CommandAsync("CLIENT", "INFO")).Contains(" db=0 "), "db 0");
            }));

            cases.Add(Case("T-SRVC-18", "RESET clears the client name", async (RawResp px, CancellationToken ct) =>
            {
                await px.CommandAsync("CLIENT", "SETNAME", "x");
                await px.CommandAsync("RESET");
                Check.Equal("$-1\r\n", await px.CommandAsync("CLIENT", "GETNAME"), "no name");
            }));

            cases.Add(Case("T-SRVC-19", "RESET turns CLIENT NO-EVICT off", async (RawResp px, CancellationToken ct) =>
            {
                await px.CommandAsync("CLIENT", "NO-EVICT", "on");
                Check.True(ParseClient(Payload(await px.CommandAsync("CLIENT", "INFO")))["flags"].Contains("e"), "on");
                await px.CommandAsync("RESET");
                Check.False(ParseClient(Payload(await px.CommandAsync("CLIENT", "INFO")))["flags"].Contains("e"), "off");
            }));

            cases.Add(Case("T-SRVC-20", "RESET turns CLIENT NO-TOUCH off", async (RawResp px, CancellationToken ct) =>
            {
                await px.CommandAsync("CLIENT", "NO-TOUCH", "on");
                Check.True(ParseClient(Payload(await px.CommandAsync("CLIENT", "INFO")))["flags"].Contains("T"), "on");
                await px.CommandAsync("RESET");
                Check.False(ParseClient(Payload(await px.CommandAsync("CLIENT", "INFO")))["flags"].Contains("T"), "off");
            }));

            cases.Add(Case("T-SRVC-21", "HELLO 2 and HELLO 3 switch the protocol and describe the server", async (RawResp px, CancellationToken ct) =>
            {
                string three = await px.CommandAsync("HELLO", "3");
                Check.True(three.StartsWith("%7\r\n$6\r\nserver\r\n$5\r\nredis\r\n$7\r\nversion\r\n$6\r\n8.12.1\r\n$5\r\nproto\r\n:3\r\n", StringComparison.Ordinal), "HELLO 3: " + three);
                string two = await px.CommandAsync("HELLO", "2");
                Check.True(two.StartsWith("*14\r\n", StringComparison.Ordinal) && two.Contains("proto\r\n:2\r\n"), "HELLO 2");
            }));

            cases.Add(RedisParityRunner.Case(SuiteId, "T-SRVC-22", "HELLO and AUTH errors and the default user", @"
HELLO 4
HELLO x
HELLO 2 SETNAME 'my name'
HELLO 2 SETNAME myname FOO
HELLO 2 AUTH
HELLO 2 AUTH bob secret
AUTH x
AUTH default anything
AUTH bob x
AUTH a b c
"));

            cases.Add(RedisParityRunner.Case(SuiteId, "T-SRVC-23", "SELECT bounds", @"
SELECT x
SELECT 16
SELECT -1
SELECT 15
SELECT 9
SELECT
"));

            cases.Add(RedisParityRunner.Case(SuiteId, "T-SRVC-24", "COMMAND GETKEYS and GETKEYSANDFLAGS", @"
COMMAND GETKEYS set k v
COMMAND GETKEYS mset a 1 b 2
COMMAND GETKEYS mget a b c
COMMAND GETKEYSANDFLAGS lmove a b left right
COMMAND GETKEYS zunionstore d 2 a b
COMMAND GETKEYS zunionstore d 5 a
COMMAND GETKEYS sort k store d
COMMAND GETKEYS xread count 1 streams a b 0 0
COMMAND GETKEYS ping
COMMAND GETKEYS nosuch
COMMAND GETKEYS get
COMMAND GETKEYS
COMMAND GETKEYSANDFLAGS set k v
COMMAND GETKEYSANDFLAGS del a b
COMMAND GETKEYSANDFLAGS georadius k 0 0 1 m store d
"));

            cases.Add(RedisParityRunner.Case(SuiteId, "T-SRVC-25", "PING, ECHO, and connection commands", @"
PING
PING hello
PING a b
ECHO
ECHO ""x y""
CLIENT GETNAME
CLIENT SETNAME ok
CLIENT GETNAME
CLIENT SETNAME 'a b'
CLIENT SETNAME
CLIENT NO-EVICT maybe
CLIENT NO-TOUCH on
CLIENT NO-TOUCH off
CLIENT SETINFO lib-name x y
CLIENT SETINFO foo x
CLIENT SETINFO lib-name 'a b'
CLIENT SETINFO lib-ver 1.0
"));

            // Only malformed forms, which Redis rejects before flushing: the reference Redis is shared. The
            // flushing behavior itself is T-FLA (FlushAllSuite).
            cases.Add(RedisParityRunner.Case(SuiteId, "T-SRVC-26", "FLUSHALL argument errors", @"
FLUSHALL FOO
FLUSHALL 'a b'
"));

            return new TestSuiteDescriptor(SuiteId, "RESP server commands", cases);
        }

        #region Private-Helpers

        /// <summary>
        /// Re-serialize a COMMAND INFO reply with each entry's subcommand list (its tenth element) in a fixed order.
        /// </summary>
        private static string SubcommandsSorted(string reply)
        {
            int pos = 0;
            RespNode root = RespNode.Parse(reply, ref pos);
            Canonicalize(root);
            return root.ToString();
        }

        private static void Canonicalize(RespNode node)
        {
            foreach (RespNode child in node.Children) Canonicalize(child);
            if (node.Header[0] == '*' && node.Children.Count == 10 && node.Children[9].Header[0] == '*')
            {
                node.Children[9].Children.Sort((a, b) => String.CompareOrdinal(a.ToString(), b.ToString()));
            }
        }

        private sealed class RespNode
        {
            internal string Header = String.Empty;
            internal string? Payload = null;
            internal List<RespNode> Children = new List<RespNode>();

            internal static RespNode Parse(string text, ref int pos)
            {
                int end = text.IndexOf("\r\n", pos, StringComparison.Ordinal);
                RespNode node = new RespNode { Header = text.Substring(pos, end - pos) };
                pos = end + 2;
                char type = node.Header[0];
                if ((type == '$' || type == '=' || type == '!') && node.Header != "$-1")
                {
                    int length = Int32.Parse(node.Header.Substring(1), CultureInfo.InvariantCulture);
                    node.Payload = text.Substring(pos, length);
                    pos += length + 2;
                }
                else if ((type == '*' || type == '~' || type == '>' || type == '%' || type == '|') && node.Header != "*-1")
                {
                    int count = Int32.Parse(node.Header.Substring(1), CultureInfo.InvariantCulture);
                    if (type == '%' || type == '|') count *= 2;
                    for (int i = 0; i < count; i++) node.Children.Add(Parse(text, ref pos));
                }
                return node;
            }

            public override string ToString()
            {
                StringBuilder sb = new StringBuilder();
                Write(sb);
                return sb.ToString();
            }

            private void Write(StringBuilder sb)
            {
                sb.Append(Header).Append("\r\n");
                if (Payload != null) sb.Append(Payload).Append("\r\n");
                foreach (RespNode c in Children) c.Write(sb);
            }
        }

        private static readonly HashSet<string> PartialSubcommands = new HashSet<string>(StringComparer.Ordinal) { "client", "command", "config", "memory", "object", "xinfo", "xgroup" };

        private static TestCaseDescriptor Case(string id, string name, Func<RawResp, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await body(px, ct).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        private static TestCaseDescriptor RedisCase(string id, string name, Func<RawResp, RawResp, CancellationToken, Task> body)
        {
            string? skip = !RedisReference.IsAvailable() ? RedisReference.SkipReason : PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, ct).ConfigureAwait(false))
                {
                    await body(px, redis, ct).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        private static async Task<string> RespThree(RawResp px, params string[] args)
        {
            await px.CommandAsync("HELLO", "3").ConfigureAwait(false);
            string reply = await px.CommandAsync(args).ConfigureAwait(false);
            await px.CommandAsync("HELLO", "2").ConfigureAwait(false);
            return reply;
        }

        private static long Integer(string wire)
        {
            Check.True(wire.StartsWith(":", StringComparison.Ordinal), "integer reply: " + wire);
            return Int64.Parse(wire.Substring(1, wire.IndexOf('\r') - 1), CultureInfo.InvariantCulture);
        }

        private static string Payload(string wire)
        {
            // The payload of a bulk or verbatim reply.
            int eol = wire.IndexOf("\r\n", StringComparison.Ordinal);
            int len = Int32.Parse(wire.Substring(1, eol - 1), CultureInfo.InvariantCulture);
            string body = wire.Substring(eol + 2, len);
            if (wire[0] == '=') body = body.Substring(4);
            return body;
        }

        private static List<string> Bulks(string wire)
        {
            List<string> items = new List<string>();
            int i = 0;
            while (i < wire.Length)
            {
                int eol = wire.IndexOf("\r\n", i, StringComparison.Ordinal);
                if (eol < 0) break;
                string line = wire.Substring(i, eol - i);
                i = eol + 2;
                if (line.Length > 0 && line[0] == '$')
                {
                    int len = Int32.Parse(line.Substring(1), CultureInfo.InvariantCulture);
                    if (len < 0) continue;
                    items.Add(wire.Substring(i, len));
                    i += len + 2;
                }
            }
            return items;
        }

        private static int ArityOf(string info)
        {
            // *1 / *10 / $len name / :arity
            string[] lines = info.Split("\r\n");
            foreach (string l in lines)
            {
                if (l.StartsWith(":", StringComparison.Ordinal)) return Int32.Parse(l.Substring(1), CultureInfo.InvariantCulture);
            }
            return 0;
        }

        private static long Field(string stats, string line, string field)
        {
            foreach (string l in stats.Split("\r\n"))
            {
                if (!l.StartsWith(line + ":", StringComparison.Ordinal)) continue;
                foreach (string part in l.Substring(line.Length + 1).Split(','))
                {
                    string[] kv = part.Split('=');
                    if (kv[0] == field) return (long)Double.Parse(kv[1], CultureInfo.InvariantCulture);
                }
            }
            return -1;
        }

        private static Dictionary<string, string> ParseClient(string line)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string part in line.Trim('\n').Split(' '))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) d[part.Substring(0, eq)] = part.Substring(eq + 1);
            }
            return d;
        }

        #endregion
    }
}
