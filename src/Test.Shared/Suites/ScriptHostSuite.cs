namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Host;
    using PepperX.Server.Api.Resp;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// The script host over a Memory engine: the <c>redis</c> object, conversions, refused commands, flags, and error texts, compared
    /// with replies of the pinned Redis, and the host's own limits. Needs no server.
    /// </summary>
    public static class ScriptHostSuite
    {
        private const string Suite = "ScriptHost";
        private static readonly RespCommandTable _Table = new RespCommandTable(RespServerCommandNames.All, DataTypeCommandParser.Specs, null, RespServerCommandNames.Extensions);

        private const string _Missing = "PepperX does not have the command";
        private const string _Order = "pairs gives fields in the order they were added (accepted difference 1)";

        // Scripts that PepperX answers differently, by a distinctive part of their source, and why.
        private static readonly Dictionary<string, string> _Skips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "redis.call('debug'", _Missing },
            { "redis.call('wait'", _Missing },
            { "redis.call('waitaof'", _Missing },
            { "redis.call('monitor'", _Missing },
            { "redis.call('save'", _Missing },
            { "redis.call('bgsave'", _Missing },
            { "redis.call('shutdown'", _Missing },
            { "redis.call('eval'", _Missing },
            { "redis.call('evalsha'", _Missing },
            { "redis.call('eval_ro'", _Missing },
            { "redis.call('fcall'", _Missing },
            { "redis.call('fcall_ro'", _Missing },
            { "redis.call('latency'", _Missing },
            { "redis.call('acl'", _Missing },
            { "redis.call('client', 'kill'", _Missing },
            { "redis.call('slowlog'", _Missing },
            { "redis.call('role'", _Missing },
            { "redis.call('lolwut'", _Missing },
            { "redis.call('replicaof'", _Missing },
            { "redis.call('cluster'", _Missing },
            { "redis.call('swapdb'", _Missing },
            { "redis.setresp(3) return redis.call('hgetall', 'h')", _Order },
            { "redis.setresp('3') return redis.call('hgetall', 'h')", _Order },
        };

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "Script host", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(Suite, "Redis", "Every host probe gives the reply of the pinned Redis, under RESP2 and RESP3", RedisAsync),
                new TestCaseDescriptor(Suite, "Limits", "Time, memory, commands, and reply depth are limited, and no script catches a limit", LimitsAsync),
                new TestCaseDescriptor(Suite, "Waiting", "The time limit also ends a command that waits", WaitingAsync),
                new TestCaseDescriptor(Suite, "Failure", "A failure of the engine reaches the caller and no script", FailureAsync),
                new TestCaseDescriptor(Suite, "AsyncLocal", "Commands keep the caller's async-local values after the script was suspended", AsyncLocalAsync),
                new TestCaseDescriptor(Suite, "Cancelled", "Cancelling the caller's token ends the script", CancelledAsync),
                new TestCaseDescriptor(Suite, "Databases", "SELECT lasts for the script and does not move the caller", DatabasesAsync),
                new TestCaseDescriptor(Suite, "Policy", "A policy refuses commands by name and container", PolicyAsync),
                new TestCaseDescriptor(Suite, "Log", "redis.log escapes control characters and shortens long text", LogAsync),
                new TestCaseDescriptor(Suite, "ErrorTable", "An error table whose __index fails or runs for ever is an ordinary error or a limit", ErrorTableAsync),
                new TestCaseDescriptor(Suite, "Buffers", "Stored values do not change through the strings of a script", BuffersAsync),
                new TestCaseDescriptor(Suite, "Reach", "Scripts that can leave their database are found", ReachAsync),
                new TestCaseDescriptor(Suite, "ReachCorpus", "At least four of five scripts of the client libraries are known to stay in their database", ReachCorpusAsync),
                new TestCaseDescriptor(Suite, "Parallel", "Runs at the same time do not see each other", ParallelAsync),
                new TestCaseDescriptor(Suite, "Effects", "What waits for a script's end stays small for any number of calls, and counts every one", EffectsAsync)
            });
        }

        private static Task EffectsAsync(CancellationToken token)
        {
            TestScriptServer server = new TestScriptServer { SamplesKeys = true };
            ScriptEffects effects = new ScriptEffects();
            RespCommandSpec get = _Table.Find("get")!;
            RespCommandSpec set = _Table.Find("set")!;
            CommandReply failed = CommandReply.Error("WRONGTYPE " + new string('x', 1000));
            for (int attempt = 0; attempt < 2; attempt++)
            {
                effects.Clear();
                Check.Equal(0L, effects.HeldBytes, "nothing held after Clear");
                for (int i = 0; i < 100000; i++)
                {
                    byte[][] args = new byte[][] { Encoding.UTF8.GetBytes("get"), Encoding.UTF8.GetBytes("k" + i) };
                    effects.AddCommand(server, i % 4 == 3 ? set : get, args, PepperX.Core.Enums.CommandSourceEnum.Resp, "c" + (i % 2), i % 5 == 0 ? null : TimeSpan.FromMicroseconds(2), i % 10 == 0 ? failed : CommandReply.Ok);
                    effects.AddMessage(server, 3, "sha", "text");
                }
                Check.True(effects.HeldBytes > 0 && effects.HeldBytes < 256 * 1024, "held " + effects.HeldBytes);
                Check.Equal(0, server.Tallies.Count + server.Messages.Count, "nothing shown yet");
            }
            effects.Show();
            Check.Equal(0L, effects.HeldBytes, "nothing held after Show");
            Check.Equal(3, server.Tallies.Count, "one for each command and container");
            Check.Equal(80000L, server.Tallies.Sum(t => t.Calls), "calls");
            Check.Equal(160000L, server.Tallies.Sum(t => t.Microseconds), "time");
            Check.Equal(20000L, server.Tallies.Sum(t => t.Rejected), "refused");
            Check.Equal(0L, server.Tallies.Sum(t => t.Failed), "every error here was a refusal");
            Check.Equal(10000L, server.Tallies.Sum(t => t.Errors.GetValueOrDefault("WRONGTYPE")), "errors");
            Check.Equal(ScriptEffects.MaxKeys, server.Tallies.Sum(t => t.Keys.Count), "keys");
            Check.Equal(ScriptEffects.MaxMessages, server.Messages.Count, "messages");
            return Task.CompletedTask;
        }

        private static async Task RedisAsync(CancellationToken token)
        {
            TestScriptServer server = new TestScriptServer();
            ScriptHost host = new ScriptHost(_Table, server, RespInfoBuilder.RedisVersion, 1);
            using JsonDocument document = JsonDocument.Parse(ScriptFixtures.Read("host-probes.json"));
            JsonElement root = document.RootElement;
            List<string[]> setup = root.GetProperty("setup").EnumerateArray().Select(Strings).ToList();
            byte[][] keys = Strings(root.GetProperty("keys")).Select(Encoding.UTF8.GetBytes).ToArray();
            byte[][] arguments = Strings(root.GetProperty("arguments")).Select(Encoding.UTF8.GetBytes).ToArray();
            HashSet<string> skipsUsed = new HashSet<string>(StringComparer.Ordinal);
            List<string> failures = new List<string>();
            int compared = 0;
            foreach (JsonElement result in root.GetProperty("results").EnumerateArray())
            {
                string probe = result.GetProperty("script").GetString()!;
                string? skip = _Skips.Keys.FirstOrDefault(s => probe.Contains(s, StringComparison.Ordinal));
                string source = probe;
                bool readOnly = source.StartsWith("EVAL_RO:", StringComparison.Ordinal);
                bool full = source.StartsWith("OOM:", StringComparison.Ordinal);
                if (readOnly || full) source = source.Substring(source.IndexOf(':') + 1);
                for (int protocol = 2; protocol <= 3; protocol++)
                {
                    using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
                    DataTypeContext context = new TestDatabases().Context(0);
                    foreach (string[] command in setup) await DataTypeCommandParser.Parse(command).ExecuteAsync(engine, context, token).ConfigureAwait(false);
                    if (full) ((MemoryDataTypeEngine)engine).Store.Accountant.Charge(((MemoryDataTypeEngine)engine).Store.MaxMemoryBytes + 1);
                    CommandReply reply = await RunAsync(host, engine, context, source, readOnly, keys, arguments, token).ConfigureAwait(false);
                    string expected = result.GetProperty("resp" + protocol).GetString()!;
                    string actual = Encoding.Latin1.GetString(RespReplyWriter.ToBytes(reply, protocol == 3));
                    compared++;
                    if (String.Equals(expected, actual, StringComparison.Ordinal)) continue;
                    if (skip != null) skipsUsed.Add(skip);
                    else failures.Add(Environment.NewLine + probe + Environment.NewLine + "  resp" + protocol + " expected " + Escape(expected) + Environment.NewLine + "        actual   " + Escape(actual));
                }
            }
            Check.True(compared >= 1172, "only " + compared + " comparisons");
            Check.True(failures.Count == 0, failures.Count + " replies differ:" + String.Join(String.Empty, failures.Take(150)));
            Check.True(skipsUsed.Count == _Skips.Count, "skips that are no longer needed: " + String.Join("; ", _Skips.Keys.Except(skipsUsed)));
        }

        private static async Task LimitsAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            ScriptLimits limits = new ScriptLimits { MaxDuration = TimeSpan.FromMilliseconds(200), MaxMemoryBytes = 8L * 1024 * 1024, MaxCommands = 1000, MaxReplyDepth = 5 };
            Dictionary<string, ScriptOutcomeEnum> cases = new Dictionary<string, ScriptOutcomeEnum>
            {
                { "while true do end", ScriptOutcomeEnum.TimeLimit },
                { "while true do pcall(function() while true do end end) end", ScriptOutcomeEnum.TimeLimit },
                { "local t = {} while true do t[#t + 1] = ('x'):rep(1000) .. #t end", ScriptOutcomeEnum.MemoryLimit },
                { "while true do redis.call('ping') end", ScriptOutcomeEnum.CommandLimit },
                { "while true do pcall(redis.call, 'nope') end", ScriptOutcomeEnum.CommandLimit },
                { "while true do redis.pcall('get') end", ScriptOutcomeEnum.CommandLimit },
                { "local s = ('x'):rep(1000000) local t = {} for i = 1, 10000 do t[i] = s end return t", ScriptOutcomeEnum.MemoryLimit },
                { "local t = {1} for i = 1, 4 do local u = {} for j = 1, 1000 do u[j] = t end t = u end return t", ScriptOutcomeEnum.MemoryLimit },
                { "local s = ('x'):rep(1000000) local t = {} for i = 1, 8000 do t[i] = s end return redis.call('echo', unpack(t, 1, 1), unpack(t, 1, 7000))", ScriptOutcomeEnum.MemoryLimit }
            };
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            foreach (KeyValuePair<string, ScriptOutcomeEnum> entry in cases)
            {
                ScriptResult result = await ResultAsync(host, engine, entry.Key, limits, token).ConfigureAwait(false);
                Check.Equal(entry.Value, result.Outcome, entry.Key + " gave " + result.Reply);
                Check.True(result.Reply.IsError && result.Reply.AsString()!.StartsWith("ERR Script stopped: it ", StringComparison.Ordinal), "says why: " + result.Reply);
            }

            ScriptResult deep = await ResultAsync(host, engine, "local t = {} t[1] = t return t", limits, token).ConfigureAwait(false);
            string wire = Encoding.ASCII.GetString(RespReplyWriter.ToBytes(deep.Reply, false));
            Check.Equal("*1\r\n*1\r\n*1\r\n*1\r\n*1\r\n-ERR reached lua stack limit\r\n", wire, "a table that contains itself");
            ScriptResult after = await ResultAsync(host, engine, "return redis.call('ping')", limits, token).ConfigureAwait(false);
            Check.Equal("PONG", after.Reply.AsString(), "the host still works");
            Check.Equal(1, after.Commands, "commands are counted for each run");
        }

        private static async Task WaitingAsync(CancellationToken token)
        {
            TestScriptServer server = new TestScriptServer { OnInfo = ct => Task.Delay(Timeout.Infinite, ct) };
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            ScriptLimits limits = new ScriptLimits { MaxDuration = TimeSpan.FromMilliseconds(100) };
            foreach (string source in new string[] { "return redis.call('info')", "pcall(redis.call, 'info') redis.call('set', 'after', 1)", "coroutine.wrap(function() redis.pcall('info') end)() redis.call('set', 'after', 1)" })
            {
                ScriptResult result = await ResultAsync(NewHost(server), engine, source, limits, token).WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                Check.Equal(ScriptOutcomeEnum.TimeLimit, result.Outcome, source);
                Check.False(result.Wrote, "nothing runs after the limit: " + source);
            }
        }

        private static async Task FailureAsync(CancellationToken token)
        {
            TestScriptServer server = new TestScriptServer { OnInfo = ct => throw new InvalidOperationException("secret connection text") };
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            foreach (string source in new string[] { "return redis.call('info')", "local ok, e = pcall(redis.call, 'info') return e", "return redis.pcall('info')", "local _, e = xpcall(function() redis.call('info') end, function(e) return e end) return e", "local _, e = coroutine.resume(coroutine.create(function() redis.call('info') end)) return e" })
            {
                string? message = null;
                try
                {
                    await ResultAsync(NewHost(server), engine, source, new ScriptLimits(), token).ConfigureAwait(false);
                }
                catch (InvalidOperationException e)
                {
                    message = e.Message;
                }
                Check.Equal("secret connection text", message, "the original exception: " + source);
            }
        }

        // The Durable engine finds the script's transaction through an AsyncLocal. A command that lost it would write outside.
        private static async Task AsyncLocalAsync(CancellationToken token)
        {
            AsyncLocal<string?> ambient = new AsyncLocal<string?>();
            List<string?> seen = new List<string?>();
            TestScriptServer server = new TestScriptServer();
            server.OnInfo = async ct =>
            {
                seen.Add(ambient.Value);
                await Task.Delay(1, ct).ConfigureAwait(false);
                seen.Add(ambient.Value);
            };
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            foreach (string source in new string[]
            {
                "redis.call('info') redis.call('info') redis.call('info')",
                "pcall(redis.call, 'info') pcall(function() redis.call('info') redis.call('info') end) redis.call('info')",
                "local c = coroutine.wrap(function() redis.call('info') coroutine.yield() redis.call('info') end) c() redis.call('info') c() redis.call('info')",
                "table.sort({3, 2, 1}, function(a, b) redis.call('info') return a < b end) string.gsub('ab', '.', function() redis.call('info') end) redis.call('info')",
                "local function go(n) if n == 0 then redis.call('info') return end local s = ('x'):rep(1000000) .. n s = nil pcall(go, n - 1) redis.call('info') end go(40)",
                "pcall(function() redis.call('info') error('x') end) redis.call('info')"
            })
            {
                seen.Clear();
                ambient.Value = "transaction";
                ScriptResult result = await ResultAsync(NewHost(server), engine, source, new ScriptLimits(), token).ConfigureAwait(false);
                ambient.Value = null;
                Check.Equal(ScriptOutcomeEnum.Completed, result.Outcome, result.Reply + ": " + source);
                Check.True(seen.Count >= 4 && seen.All(v => v == "transaction"), "seen " + String.Join(",", seen.Select(v => v ?? "null")) + ": " + source);
            }
        }

        private static async Task CancelledAsync(CancellationToken token)
        {
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task run = Task.Run(() => ResultAsync(NewHost(new TestScriptServer()), engine, "while true do pcall(redis.call, 'get', 'a') end", new ScriptLimits { MaxCommands = Int32.MaxValue }, source.Token), token);
            await Task.Delay(50, token).ConfigureAwait(false);
            Check.False(run.IsCompleted, "the script is running");
            source.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5), token), "the caller cancelled").ConfigureAwait(false);
        }

        private static async Task DatabasesAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            TestDatabases databases = new TestDatabases();
            DataTypeContext context = databases.Context(2);
            CommandReply reply = await RunAsync(host, engine, context, "redis.call('set', 'a', 'two') redis.call('select', 3) redis.call('set', 'a', 'three') return redis.setresp(3)", false, Array.Empty<byte[]>(), Array.Empty<byte[]>(), token).ConfigureAwait(false);
            Check.True(reply.IsNull, "no value");
            Check.Equal("two", (await DataTypeCommandParser.Parse("GET", "a").ExecuteAsync(engine, context, token).ConfigureAwait(false)).AsString(), "the caller's database");
            Check.Equal("three", (await DataTypeCommandParser.Parse("GET", "a").ExecuteAsync(engine, databases.Context(3), token).ConfigureAwait(false)).AsString(), "the other database");
            Check.Equal("two", (await RunAsync(host, engine, context, "return redis.call('get', 'a')", false, Array.Empty<byte[]>(), Array.Empty<byte[]>(), token).ConfigureAwait(false)).AsString(), "the next script starts in the caller's database");
            Check.True(context.CanBlock && context.NowUtc == null && !context.SharesBuffers, "the caller's context is unchanged");
        }

        private static async Task PolicyAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            TestDatabases databases = new TestDatabases();
            TestScriptPolicy policy = new TestScriptPolicy(databases.Context(0).Container.Id, "select", "get", "set", "object|encoding");
            policy.Allow(databases.Context(1).Container.Id, "get");
            Dictionary<string, string> cases = new Dictionary<string, string>
            {
                { "redis.call('set', 'a', 1) return redis.call('get', 'a')", "1" },
                { "return redis.call('object', 'encoding', 'a')", "int" },
                { "return redis.pcall('object', 'freq', 'a')", "ERR ACL failure in script: User default has no permissions to run the 'object|freq' command" },
                { "return redis.pcall('del', 'a')", "ERR ACL failure in script: User default has no permissions to run the 'del' command" },
                { "redis.call('select', 1) return redis.pcall('set', 'a', 1)", "ERR ACL failure in script: User default has no permissions to run the 'set' command" },
                { "redis.call('select', 1) return redis.pcall('select', 0)", "ERR ACL failure in script: User default has no permissions to run the 'select' command" },
                { "return tostring(redis.acl_check_cmd('set', 'a', 1)) .. tostring(redis.acl_check_cmd('del', 'a'))", "truefalse" }
            };
            foreach (KeyValuePair<string, string> entry in cases)
            {
                ScriptCall request = new ScriptCall(host.Compile(Encoding.UTF8.GetBytes(entry.Key), new ScriptLimits(), token), databases.Context(0)) { Policy = policy };
                Check.Equal(entry.Value, (await host.ExecuteAsync(engine, request, token).ConfigureAwait(false)).Reply.AsString(), entry.Key);
            }
        }

        private static async Task LogAsync(CancellationToken token)
        {
            TestScriptServer server = new TestScriptServer();
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            await ResultAsync(NewHost(server), engine, "redis.log(redis.LOG_WARNING, 'a\\r\\nFAKE\\27[31m', {}, 1.5, 'b\\\\') redis.log(0, ('x'):rep(100000))", new ScriptLimits(), token).ConfigureAwait(false);
            Check.Equal("3 a\\x0d\\x0aFAKE\\x1b[31m 1.5 b\\x5c", server.Messages[0], "escaped");
            Check.Equal("0 " + new string('x', 1024) + "...", server.Messages[1], "shortened");
        }

        private static async Task ErrorTableAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            ScriptLimits limits = new ScriptLimits { MaxDuration = TimeSpan.FromMilliseconds(200) };
            ScriptResult fails = await ResultAsync(host, engine, "error(setmetatable({}, {__index = function() error('y') end}))", limits, token).ConfigureAwait(false);
            Check.True(fails.Reply.AsString()!.StartsWith("ERR unknown error script: ", StringComparison.Ordinal), "failing __index: " + fails.Reply);
            ScriptResult endless = await ResultAsync(host, engine, "error(setmetatable({}, {__index = function() while true do end end}))", limits, token).ConfigureAwait(false);
            Check.Equal(ScriptOutcomeEnum.TimeLimit, endless.Outcome, "endless __index");
            ScriptResult caught = await ResultAsync(host, engine, "pcall(error, setmetatable({}, {__index = function() error('y') end})) return 1", limits, token).ConfigureAwait(false);
            Check.True(caught.Reply.IsError, "pcall passes the second error on: " + caught.Reply);
            ScriptResult calls = await ResultAsync(host, engine, "error(setmetatable({}, {__index = function() return redis.call('echo', 'from __index') end}))", limits, token).ConfigureAwait(false);
            Check.True(calls.Reply.AsString()!.StartsWith("from __index script: ", StringComparison.Ordinal), "__index can call commands: " + calls.Reply);
        }

        private static async Task BuffersAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            DataTypeContext context = new TestDatabases().Context(0);
            byte[] argument = new byte[] { 0, 255, 128, 13, 10 };
            CommandReply first = await RunAsync(host, engine, context, "redis.call('set', KEYS[1], ARGV[1]) return redis.call('get', KEYS[1])", false, new byte[][] { new byte[] { 107, 255 } }, new byte[][] { argument }, token).ConfigureAwait(false);
            Check.Equal("AP+ADQo=", Convert.ToBase64String(first.Bytes!), "binary keys and values survive");
            first.Bytes![0] = 7;
            argument[1] = 7;
            CommandReply second = await RunAsync(host, engine, context, "return redis.call('get', KEYS[1])", false, new byte[][] { new byte[] { 107, 255 } }, Array.Empty<byte[]>(), token).ConfigureAwait(false);
            Check.Equal("AP+ADQo=", Convert.ToBase64String(second.Bytes!), "the stored value is a copy");
        }

        private static Task ReachAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            string[] stay = new string[]
            {
                "return 1",
                "return redis.call('get', KEYS[1])",
                "return redis.call('GET', KEYS[1]) .. redis.pcall('type', KEYS[1]).ok",
                "local rcall = redis.call local v = rcall('get', 'a') if v then rcall('del', 'a') end",
                "local rcall = redis.call; local p = redis.pcall\nreturn {rcall('get', 'a'), p('get', 'b')}",
                "local ok, e = pcall(redis.call, 'get', 'a') return e",
                "redis.call'ping' return redis.call [[time]]",
                "return redis.call('copy', KEYS[1], KEYS[2])",
                "return redis.call('copy', KEYS[1], KEYS[2], 'REPLACE')",
                "return redis.error_reply('select')",
                "-- redis.call('select', 1)\nreturn 'redis.call(\"select\", 1)'",
                "local t = {call = 2} return t.redis"
            };
            string[] leave = new string[]
            {
                "redis.call('select', 1)",
                "redis.call('SeLeCt', 1)",
                "redis.call('\\115elect', 1)",
                "redis.pcall'flushall'",
                "redis.call('move', 'a', 1)",
                "pcall(redis.call, 'select', 1)",
                "local r = redis.call r('select', 1)",
                "redis.call('copy', 'a', 'b', 'db', 1)",
                "redis.call('copy', 'a', 'b', 'DB', 1)",
                "redis.call('copy', 'a', 'b', ARGV[1], 1)",
                "redis.call('copy', 'a', unpack(ARGV))",
                "redis.call('copy', unpack(ARGV))",
                "redis.call('copy', 'a', (function(...) return ... end)('b', 'db', 1))",
                "local function f(...) return redis.call('copy', ...) end f('a', 'b', 'db', 1)",
                "redis.call(ARGV[1])",
                "redis.call('sel' .. 'ect', 1)",
                "redis.call(unpack(ARGV))",
                "redis['call']('select', 1)",
                "local r = redis r.call('select', 1)",
                "local call = redis.call or 1 call('select', 1)",
                "local f = redis.call local g = f g('select', 1)",
                "local t = {f = redis.call} t.f('select', 1)",
                "_G.redis.call('select', 1)",
                "for k, v in pairs(_G) do end",
                "loadstring('return redis')().call('select', 1)",
                "load(function() return nil end)",
                "xpcall(redis.call, error, 'select')",
                "string.gsub('select', '.+', redis.call)",
                "local a, b = redis.call, 1 a('select', 1)",
                "local r = redis.call\nr = ARGV[1]",
                "local pcall = redis.pcall pcall(redis.call, 'get')"
            };
            foreach (string source in stay) Check.True(Reason(host, source) == null, "stays: " + source + ", but: " + Reason(host, source));
            foreach (string source in leave) Check.True(Reason(host, source) != null, "can leave: " + source);
            return Task.CompletedTask;
        }

        private static Task ReachCorpusAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            List<string> leaving = new List<string>();
            List<string> names = ScriptFixtures.CorpusNames();
            foreach (string name in names)
            {
                string? reason = host.Compile(ScriptFixtures.Read(name), new ScriptLimits(), token).Code.ReachReason;
                if (reason != null) leaving.Add(name + " (" + reason + ")");
            }
            Check.True(leaving.Count * 5 <= names.Count, leaving.Count + " of " + names.Count + " scripts may leave: " + String.Join("; ", leaving));
            return Task.CompletedTask;
        }

        private static async Task ParallelAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            using IDataTypeEngine engine = MemoryTestHelper.NewEngine();
            TestDatabases databases = new TestDatabases();
            ScriptDefinition script = host.Compile(Encoding.UTF8.GetBytes("redis.setresp(tonumber(ARGV[2])) redis.call('set', KEYS[1], ARGV[1]) local v = redis.call('get', KEYS[1]) return {v, KEYS[1], redis.call('get', 'missing') == nil}"), new ScriptLimits(), token);
            List<Task> tasks = new List<Task>();
            for (int worker = 0; worker < 16; worker++)
            {
                int id = worker;
                tasks.Add(Task.Run(async () =>
                {
                    string protocol = id % 2 == 0 ? "2" : "3";
                    for (int i = 0; i < 500; i++)
                    {
                        ScriptCall request = new ScriptCall(script, databases.Context(id % 4)) { Keys = new byte[][] { Encoding.UTF8.GetBytes("k" + id) }, Arguments = new byte[][] { Encoding.UTF8.GetBytes("v" + id + "-" + i), Encoding.UTF8.GetBytes(protocol) } };
                        IReadOnlyList<CommandReply> items = (await host.ExecuteAsync(engine, request, token).ConfigureAwait(false)).Reply.Items!;
                        Check.Equal("v" + id + "-" + i + " k" + id, items[0].AsString() + " " + items[1].AsString(), "run " + i);
                        Check.Equal(protocol == "3", items[2].Kind == PepperX.Core.Enums.CommandReplyKindEnum.Boolean, "protocol of run " + i);
                    }
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private static ScriptHost NewHost(TestScriptServer server)
        {
            return new ScriptHost(_Table, server, RespInfoBuilder.RedisVersion, 4);
        }

        private static string? Reason(ScriptHost host, string source)
        {
            return host.Compile(Encoding.UTF8.GetBytes(source), new ScriptLimits()).Code.ReachReason;
        }

        private static Task<ScriptResult> ResultAsync(ScriptHost host, IDataTypeEngine engine, string source, ScriptLimits limits, CancellationToken token)
        {
            ScriptDefinition script = host.Compile(Encoding.UTF8.GetBytes(source), new ScriptLimits(), token);
            return host.ExecuteAsync(engine, new ScriptCall(script, new TestDatabases().Context(0)) { Limits = limits }, token);
        }

        private static async Task<CommandReply> RunAsync(ScriptHost host, IDataTypeEngine engine, DataTypeContext context, string source, bool readOnly, byte[][] keys, byte[][] arguments, CancellationToken token)
        {
            ScriptLimits limits = new ScriptLimits();
            ScriptDefinition script;
            try
            {
                script = host.Compile(Encoding.UTF8.GetBytes(source), limits, token);
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
            ScriptCall request = new ScriptCall(script, context) { Keys = keys, Arguments = arguments, ReadOnly = readOnly, Limits = limits };
            return (await host.ExecuteAsync(engine, request, token).ConfigureAwait(false)).Reply;
        }

        private static string[] Strings(JsonElement array)
        {
            return array.EnumerateArray().Select(e => e.GetString()!).ToArray();
        }

        private static string Escape(string text)
        {
            return text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        }
    }
}
