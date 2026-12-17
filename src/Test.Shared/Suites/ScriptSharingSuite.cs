namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Functions;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Api.Resp;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// The shared path (E11): scripts that touch only their declared keys run beside other operations of their database in Memory
    /// mode. The classification, the check at run time, races, limits, transactions, and the off switch. Needs no container.
    /// </summary>
    public static class ScriptSharingSuite
    {
        private const string Suite = "ScriptSharing";
        private const string _Increment = "redis.call('set', KEYS[1], tonumber(redis.call('get', KEYS[1])) + 1)";
        private const string _IncrementAlone = "local k = KEYS[1] .. '' redis.call('set', k, tonumber(redis.call('get', k)) + 1)";
        private const string _Transfer = "local a, b = KEYS[1], KEYS[2] redis.call('set', a, tonumber(redis.call('get', a)) - 1) redis.call('set', b, tonumber(redis.call('get', b)) + 1)";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(120);
        private static readonly RespCommandTable _Table = new RespCommandTable(RespServerCommandNames.All, DataTypeCommandParser.Specs, null, RespServerCommandNames.Extensions);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "Scripts beside other operations (T-SHARE)", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(Suite, "T-SHARE-01", "T-SHARE-01: Scripts are classed, and each that runs alone has a reason", ClassesAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-02", "T-SHARE-02: Lock scripts of redis-py, node-redlock, and others share", CorpusAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-03", "T-SHARE-03: The keys of every command agree with Redis's key specifications", LayoutsAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-04", "T-SHARE-04: No generated script that reaches an undeclared key is classed as shared, and sharing changes no reply", PropertyAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-05", "T-SHARE-05: A command outside the declared keys is an internal error before it changes anything", UndeclaredAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-06", "T-SHARE-06: A shared script holds its keys and nothing else", BesideAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-07", "T-SHARE-07: Shared scripts, scripts alone, commands, and EXEC race: exact counts, with sharing on and off", RaceAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-08", "T-SHARE-08: The same race without locks loses updates, so the race test can fail", ControlAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-09", "T-SHARE-09: Keys in opposite orders, also in EXEC: no deadlock and an exact sum", OppositeAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-10", "T-SHARE-10: A time limit, a kill, and a lost client end a shared script and release its keys", StopAsync),
                new TestCaseDescriptor(Suite, "T-SHARE-11", "T-SHARE-11: Over RESP: EVAL, EVALSHA, MULTI, SELECT, functions, and the off switch", ServerAsync)
            });
        }

        #region Classification

        private static Task ClassesAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            string[] shared = new string[]
            {
                "return 1",
                "return redis.call('GET', KEYS[1])",
                "return redis.pcall(\"get\", KEYS[1]);",
                "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end",
                "local call = redis.call return call('set', KEYS[1], ARGV[1], 'NX', 'PX', ARGV[2])",
                "local key, limit = KEYS[1], tonumber(ARGV[1]) local n = redis.call('incr', key) if n == 1 then redis.call('expire', key, limit) end return n",
                "local a, b = unpack(KEYS) return redis.call('smove', a, b, 'x')",
                "return redis.call('del', unpack(KEYS))",
                "return redis.call('sadd', KEYS[1], unpack(ARGV))",
                "return redis.call('mset', KEYS[1], ARGV[1], KEYS[2], ARGV[2])",
                "for i, key in ipairs(KEYS) do redis.call('set', key, ARGV[i]) end",
                "for _, value in ipairs(ARGV) do redis.call('rpush', KEYS[1], value) end",
                "for i = 1, #ARGV, 2 do redis.call('zadd', KEYS[1], ARGV[i], ARGV[i + 1]) end",
                "for i, key in ipairs(KEYS) do if redis.call('get', key) == ARGV[1] then redis.pcall('del', key) end end",
                "for i = 1, #KEYS do if redis.call('get', KEYS[i]) == ARGV[1] then return i end end",
                "for i = 1, 64 do redis.call('incr', KEYS[1]) end",
                "return {redis.call('smembers', KEYS[1]), redis.call('lpop', KEYS[2]), redis.call('hgetall', KEYS[1])}",
                "for i = #KEYS, 1, -1 do redis.call('del', KEYS[i]) end",
                "local t = {1, 2, x = KEYS[1], [ARGV[1]] = 2} t.y = {z = 1} t.y.z = 3 return cjson.encode(t)",
                "local ok, e = pcall(redis.call, 'incr', KEYS[1]) return {ok, e}",
                "local ok, t = pcall(cjson.decode, ARGV[1]) return ok",
                "local t = redis.call('time') local now = t[1] * 1000 + math.floor(t[2] / 1000) return redis.call('zremrangebyscore', KEYS[1], '-inf', now - ARGV[1])",
                "do local k = ARGV[1] end local k = KEYS[1] return redis.call('get', k)",
                "return redis.call('get', (KEYS[1]))",
                "return redis.call('get', KEYS[tonumber(ARGV[1])])",
                "redis.call('publish', ARGV[1], 'x') return redis.status_reply('OK')",
                "local s = ARGV[1] return s:sub(1, 2):upper() .. #s .. (#KEYS)",
                "return {redis.call'ping', redis.call('exists', KEYS[1], KEYS[2])}",
                "local n = 0 for i, key in ipairs(KEYS) do if redis.call('get', key) == ARGV[1] then redis.call('set', key, ARGV[1], 'PX', ARGV[2]) n = n + 1 end end return n",
                "local n = 0 if ARGV[1] then n = ARGV[1] end return n + 1",
                "local a = ARGV[1] " + String.Concat(Enumerable.Repeat("a = a .. a ", 16)) + "return redis.call('set', KEYS[1], #a)",
                "redis.call('hset', KEYS[1], unpack(ARGV)) return redis.call('expire', KEYS[1], 60)",
                "local key = KEYS[1] if ARGV[1] then local key = 'x' local n = #key end return redis.call('get', key)"
            };
            string[] alone = new string[]
            {
                "return redis.call('get', 'fixed')",
                "return redis.call('get', ARGV[1])",
                "return redis.call('get', KEYS[1] .. ':x')",
                "return redis.call('get', KEYS[1] or 'x')",
                "return redis.call('get', redis.call('get', KEYS[1]))",
                "local k = KEYS[1] k = 'x' return redis.call('get', k)",
                "local k, n = KEYS[1], 1 n, k = 1, 'x' return redis.call('get', k)",
                "local k k = KEYS[1] return redis.call('get', k)",
                "local k = KEYS[1] local k = 'x' return redis.call('get', k)",
                "local k = KEYS[1] do local k = 'x' redis.call('get', k) end",
                "local k = 'x' do local k = KEYS[1] end return redis.call('get', k)",
                "for k = 1, 2 do redis.call('get', k) end",
                "local k = KEYS[1] for _, k in ipairs(ARGV) do redis.call('get', k) end",
                "for k in ipairs(KEYS) do redis.call('get', k) end",
                "for i, v, k in ipairs(KEYS) do redis.call('get', k) end",
                "KEYS[1] = 'x' return redis.call('get', KEYS[1])",
                "local n n, KEYS[1] = 1, 'x' return redis.call('get', KEYS[1])",
                "local K = KEYS K[1] = 'x' return redis.call('get', KEYS[1])",
                "table.insert(KEYS, 1, 'x') return redis.call('get', KEYS[1])",
                "table.remove(KEYS)",
                "for i, t in ipairs({KEYS}) do t[1] = 'x' end return redis.call('get', KEYS[1])",
                "local KEYS = {'x'} return redis.call('get', KEYS[1])",
                "do local KEYS = {'x'} redis.call('get', KEYS[1]) end",
                "local unpack = function() return 'x' end return redis.call('get', unpack(KEYS))",
                "local ipairs = next for k, v in ipairs(KEYS) do redis.call('get', v) end",
                "setmetatable(KEYS, {__index = function() return 'x' end}) return redis.call('get', KEYS[9])",
                "rawset(KEYS, 1, 'x')",
                "local get = 'get' return redis.call(get, KEYS[1])",
                "return redis.call('g' .. 'et', KEYS[1])",
                "return redis.call(unpack(ARGV))",
                "return redis['call']('get', 'x')",
                "local r = redis return r.call('get', 'x')",
                "local t = {redis.call} return t[1]('get', 'x')",
                "local c = redis.call local d = c return d('get', 'x')",
                "local c = redis.call c = ARGV[1]",
                "local function f(k) return redis.call('get', k) end return f('x')",
                "return (function() return redis.call('get', 'x') end)()",
                "return pcall(function() return redis.call('get', 'x') end)",
                "return pcall(pcall, redis.call, 'get', 'x')",
                "return pcall(redis.call, 'get', 'x')",
                "return pcall(redis.call, ARGV[1], KEYS[1])",
                "return redis.call('mget', KEYS[1], unpack(ARGV))",
                "return redis.call('mset', KEYS[1], unpack(ARGV))",
                "return redis.call('mset', KEYS[1], 'v', 'x', 'v')",
                "return redis.call('get', ...)",
                "return redis.call('get', unpack(ARGV))",
                "return redis.call('rename', KEYS[1], KEYS[2])",
                "return redis.call('renamenx', KEYS[1], KEYS[2])",
                "return redis.call('restore', KEYS[1], 0, ARGV[1])",
                "for i = 1, 65 do end",
                "for i = -5, 2 do end",
                "for i, key in ipairs(KEYS) do redis.call('smembers', key) end",
                "for i = 1, 9 do redis.call('smembers', KEYS[1]) end",
                "for i = 1, 9 do redis.call('get', KEYS[1]) end",
                "for i = 1, #KEYS do i = 1 redis.call('get', KEYS[i]) end",
                "for i, key in ipairs(KEYS) do local i = 1 redis.call('get', KEYS[i]) end",
                "for i, key in ipairs(ARGV) do redis.call('get', KEYS[1]) end",
                "for i, key in ipairs(KEYS) do redis.call('get', key, redis.call('zrange', KEYS[1], 0, -1)) end",
                "for i = 1, #ARGV, 2 do redis.call('hset', KEYS[1], ARGV[i], ARGV[i + 1]) end",
                "local s = 'x' for i = 1, 64 do s = s .. s end return #s",
                "local s = 'x' for i = 1, 64 do s = s:upper() end return #s",
                "for i = 1, 64 do redis.sha1hex(ARGV[1]) end",
                "local f = redis.sha1hex for i = 1, 64 do f(ARGV[1]) end",
                "for i = 1, 64 do pcall(cjson.decode, ARGV[1]) end",
                "for i = 1, 9 do redis.call('publish', ARGV[1], 'x') end",
                String.Concat(Enumerable.Repeat("redis.call('smembers', KEYS[1]) ", 9)),
                String.Concat(Enumerable.Repeat("redis.call('incr', KEYS[1]) ", 513)),
                String.Concat(Enumerable.Repeat("for i = 1, 2 do redis.call('incr', KEYS[1]) end ", 9)),
                "local s = 'x' " + String.Concat(Enumerable.Repeat("s = s .. s ", 17)),
                "local x for i = 1, 64 do " + String.Concat(Enumerable.Repeat("x = tonumber(ARGV[1]) ", 2)) + "end",
                "local x for i = 1, 64 do x = math.max(ARGV[1], ARGV[2]) end",
                "local f, x = tonumber for i = 1, 64 do x = f(ARGV[1]) x = f(ARGV[1]) end",
                "local x for i = 1, 64 do pcall(tonumber, ARGV[1]) pcall(tonumber, ARGV[1]) end",
                "local a, x = ARGV[1] for i = 1, 64 do x = a + 0 x = -a end",
                "local a, x = 1 a = ARGV[1] for i = 1, 64 do x = a + 0 x = a + 0 end",
                "local a, b = 1, ARGV[1] for i = 1, 64 do local x = a + 0 x = a + 0 a = b end",
                "local a, x = ARGV[1] for i = 1, 64 do x = (a or 1) + 0 x = (1 and a) * 2 end",
                "local a, b, x = ARGV[1], ARGV[2] for i = 1, 64 do " + String.Concat(Enumerable.Repeat("x = a == b ", 9)) + "end",
                "local a, b, x = ARGV[1], ARGV[2] for i = 1, 64 do " + String.Concat(Enumerable.Repeat("x = a < b ", 9)) + "end",
                "local t, x = {} for i = 1, 64 do " + String.Concat(Enumerable.Repeat("x = t[ARGV[1]] ", 9)) + "end",
                "local x for i = 1, 64 do x = {unpack(ARGV)} end",
                "for i = 1, 64 do redis.call('rpush', KEYS[1], unpack(ARGV)) end",
                "for i = 1, 64 do redis.call('del', unpack(KEYS)) end",
                "local x for i = 1, 64 do " + String.Concat(Enumerable.Repeat("x = 1 ", 200)) + "end",
                "for i = 1, 64 do " + String.Concat(Enumerable.Repeat("redis.call('set', KEYS[1], ARGV[1]) ", 5)) + "end",
                String.Concat(Enumerable.Repeat("local x = tonumber(ARGV[1]) ", 65)),
                "local a = redis.call('incr', KEYS[1]) return cjson.encode({ARGV[1], ARGV[1]})",
                "local a = ARGV[1] redis.call('incr', KEYS[1]) " + String.Concat(Enumerable.Repeat("a = a .. a ", 5)),
                "return redis.call('setrange', KEYS[1], 60000000, 'x')",
                "return redis.call('keys', '*')",
                "return redis.call('scan', 0)",
                "return redis.call('dbsize')",
                "return redis.call('flushdb')",
                "return redis.call('select', 1)",
                "return redis.call('move', KEYS[1], 1)",
                "return redis.call('sort', KEYS[1], 'by', 'w_*')",
                "return redis.call('zunionstore', KEYS[1], 1, KEYS[2])",
                "return redis.call('ts.add', KEYS[1], '*', 1)",
                "return redis.call('ft.search', 'i', '*')",
                "return loadstring(ARGV[1])()",
                "return _G",
                "x = 1",
                "while true do end",
                "repeat until false",
                "for i = 1, 1e9 do end",
                "for i = 1, 2, 1e-9 do end",
                "for i = 1, 2, 0 do end",
                "for i = 1, tonumber(ARGV[1]) do end",
                "for i = 1, 9 do for j = 1, 9 do end end",
                "for s in string.gmatch(ARGV[1], '.') do end",
                "for i, v in ipairs(redis.call('lrange', KEYS[1], 0, -1)) do end",
                "return string.find(ARGV[1], ARGV[2])",
                "return ARGV[1]:gsub(ARGV[2], '')",
                "return string.rep('x', 1000000)",
                "local s = string return s.rep('x', 9)",
                "local s = '' return s.rep('x', 9)",
                "table.sort(ARGV)",
                "return redis.sha1hex"
                    + "(" + String.Concat(Enumerable.Repeat("(", 80)) + "'x'" + String.Concat(Enumerable.Repeat(")", 80)) + ")"
            };
            foreach (string source in shared) Check.True(Reason(host, source) == null, "shared: " + source + ", but: " + Reason(host, source));
            foreach (string source in alone) Check.True(!String.IsNullOrEmpty(Reason(host, source)), "alone: " + source);
            Check.Equal("it calls GET with a key that is not an element of KEYS", Reason(host, "return redis.call('get', 'x')"), "the reason says what to change");
            Check.Equal("it calls SELECT", Reason(host, "return redis.call('select', 1)"), "reason");
            Check.Equal("it calls something with an unusual name", Reason(host, "return redis.call('customer 123', 1)"), "no data in the reason");
            return Task.CompletedTask;
        }

        private static Task CorpusAsync(CancellationToken token)
        {
            ScriptHost host = NewHost(new TestScriptServer());
            List<string> names = ScriptFixtures.CorpusNames();
            List<string> shared = new List<string>();
            List<string> alone = new List<string>();
            foreach (string name in names)
            {
                string? reason = host.Compile(ScriptFixtures.Read(name), new ScriptLimits(), token).Code.ExclusiveReason;
                if (reason == null) shared.Add(name);
                else alone.Add(name + " (" + reason + ")");
            }
            Console.WriteLine("T-SHARE-02: " + shared.Count + " of " + names.Count + " scripts share. Most frequent reasons against it: " + String.Join("; ", alone.GroupBy(a => a.Substring(a.IndexOf(" (", StringComparison.Ordinal) + 2).TrimEnd(')')).OrderByDescending(g => g.Count()).Take(8).Select(g => g.Key + " " + g.Count())));
            foreach (string library in new string[] { "corpus/redis-py/", "corpus/node-redlock/" })
            {
                List<string> own = names.Where(n => n.StartsWith(library, StringComparison.Ordinal)).ToList();
                Check.True(own.Count > 0, "scripts of " + library);
                foreach (string name in own) Check.True(shared.Contains(name), name + " shares: " + alone.FirstOrDefault(a => a.StartsWith(name, StringComparison.Ordinal)));
            }
            return Task.CompletedTask;
        }

        private static Task LayoutsAsync(CancellationToken token)
        {
            foreach (KeyValuePair<string, ScriptKeyLayoutEnum> entry in ScriptKeyLayouts.All)
            {
                RespCommandSpec? spec = _Table.Find(Encoding.UTF8.GetBytes(entry.Key));
                Check.True(spec != null, entry.Key + " exists");
                Check.True(spec!.DataTypeSpec == null || !spec.DataTypeSpec.IsContainerWide, entry.Key + " does not need its container");
                Check.False(spec.HasFlag("noscript") || spec.HasFlag("blocking") || spec.HasFlag("movablekeys"), entry.Key + " has simple keys: " + String.Join(" ", spec.Flags));
                Check.Equal(0, spec.Subcommands.Count, entry.Key + " has no subcommands");
                if (spec.IsServerCommand) Check.Equal(ScriptKeyLayoutEnum.None, entry.Value, entry.Key + " is no data command");

                // Seven arguments after the name show every layout.
                const int count = 7;
                SortedSet<int> expected = new SortedSet<int>();
                foreach (RespKeySpec keys in spec.KeySpecs)
                {
                    Check.True(keys.BeginSearchType == "index" && keys.FindKeysType == "range" && keys.Limit == 0 && !keys.Incomplete, entry.Key + " has a fixed range of keys");
                    int last = keys.LastKey < 0 ? count + 1 + keys.LastKey : keys.BeginIndex + keys.LastKey;
                    for (int i = keys.BeginIndex; i <= last; i += keys.KeyStep) expected.Add(i);
                }
                SortedSet<int> actual = new SortedSet<int>(Enumerable.Range(1, count).Where(i => ScriptKeyLayouts.IsKey(entry.Value, i)));
                if (entry.Value == ScriptKeyLayoutEnum.EverySecond)
                {
                    // Redis counts up to the last argument, also when it is a key without its value.
                    expected.Add(count);
                }
                Check.Equal(String.Join(",", expected), String.Join(",", actual), entry.Key + ": positions of keys");
                for (int i = 1; i <= count + 1; i++)
                    Check.Equal(Enumerable.Range(i, count + 2).Any(p => ScriptKeyLayouts.IsKey(entry.Value, p)), ScriptKeyLayouts.HasKeyFrom(entry.Value, i), entry.Key + ": a key from " + i);
            }
            return Task.CompletedTask;
        }

        private static async Task PropertyAsync(CancellationToken token)
        {
            int seed = Int32.Parse(Environment.GetEnvironmentVariable("PEPPERX_TEST_SHARE_SEED") ?? Random.Shared.Next().ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            int scripts = Int32.Parse(Environment.GetEnvironmentVariable("PEPPERX_TEST_SHARE_SCRIPTS") ?? "20000", CultureInfo.InvariantCulture);
            ScriptSharingGenerator generator = new ScriptSharingGenerator(seed);
            HashSet<string> declared = new HashSet<string>(StringComparer.Ordinal) { "k1", "k2", "k3" };
            byte[][] keys = declared.Select(Encoding.UTF8.GetBytes).ToArray();
            byte[][] arguments = new string[] { "2", "u1", "a" }.Select(Encoding.UTF8.GetBytes).ToArray();
            List<string> outside = new List<string>();
            TestScriptServer server = new TestScriptServer { OnRecord = (spec, args) => Outside(spec, args, declared, outside) };
            ScriptHost host = NewHost(server);
            int compiled = 0;
            int shared = 0;
            int escaped = 0;
            int touched = 0;
            for (int i = 0; i < scripts; i++)
            {
                string source = generator.Next();
                ScriptDefinition script;
                try
                {
                    script = host.Compile(Encoding.UTF8.GetBytes(source), new ScriptLimits(), token);
                }
                catch (CommandException)
                {
                    continue;
                }
                compiled++;
                outside.Clear();
                string alone = await StateAfterAsync(host, script, keys, arguments, false, token).ConfigureAwait(false);
                if (outside.Count > 0)
                {
                    escaped++;
                    Check.True(script.Code.ExclusiveReason != null, "seed " + seed + ", script " + i + " used " + String.Join(", ", outside) + " and was classed as shared: " + source);
                }
                if (script.Code.ExclusiveReason != null) continue;
                shared++;
                if (!alone.StartsWith("0 ", StringComparison.Ordinal)) touched++;
                string beside = await StateAfterAsync(host, script, keys, arguments, true, token).ConfigureAwait(false);
                Check.Equal(alone, beside, "seed " + seed + ", script " + i + " gives the same on both paths: " + source);
            }
            Console.WriteLine("T-SHARE-04: seed " + seed + ", " + compiled + " scripts compile, " + shared + " share (" + touched + " of them call commands), " + escaped + " reach an undeclared key.");
            Check.True(compiled * 2 > scripts && shared * 50 > compiled && touched * 4 > shared && escaped * 10 > compiled, "the generator covers both classes: " + compiled + " compile, " + shared + " share, " + touched + " of those call commands, " + escaped + " escape");
        }

        private static void Outside(RespCommandSpec spec, IReadOnlyList<byte[]> args, HashSet<string> declared, List<string> outside)
        {
            if (spec.IsServerCommand)
            {
                if (spec.Name != "ping" && spec.Name != "echo" && spec.Name != "time" && spec.Name != "publish") outside.Add(spec.Name);
                return;
            }
            DataTypeCommand command;
            try
            {
                command = DataTypeCommandParser.Parse(args.Select(a => (ReadOnlyMemory<byte>)a).ToArray(), true);
            }
            catch (CommandException)
            {
                // It never reached a key.
                return;
            }
            if (command.IsContainerWide) outside.Add(command.Name);
            foreach (string key in command.Keys)
            {
                if (!declared.Contains(key)) outside.Add(command.Name + " " + key);
            }
        }

        // The reply and the values of all keys after a script, after the number of its commands.
        private static async Task<string> StateAfterAsync(ScriptHost host, ScriptDefinition script, byte[][] keys, byte[][] arguments, bool shared, CancellationToken token)
        {
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
            {
                foreach (string key in new string[] { "k1", "k2", "k3", "u1", "u2" }) await harness.OkAsync("SET", key, key == "k1" ? "k2" : "1").ConfigureAwait(false);
                harness.Context.ContainerResolver = new ListedContainerResolver(new List<DataTypeContainer> { harness.Context.Container }, true);
                // Some generated functions call themselves for a very long time.
                ScriptLimits limits = new ScriptLimits { MaxDuration = TimeSpan.FromMilliseconds(script.Code.ExclusiveReason == null ? 30000 : 100), MaxCommands = 10000 };
                ScriptCall call = new ScriptCall(script, harness.Context) { Keys = keys, Arguments = arguments, IsShared = shared, Limits = limits };
                ScriptResult result = await host.ExecuteAsync(harness.Engine, call, token).ConfigureAwait(false);
                StringBuilder text = new StringBuilder();
                text.Append(result.Commands).Append(' ');
                Describe(result.Reply, text);
                foreach (string key in new string[] { "k1", "k2", "k3", "u1", "u2" }) text.Append('|').Append(EngineHarness.Text(await harness.RunAsync("GET", key).ConfigureAwait(false)));
                CheckFree(harness.Store);
                return text.ToString();
            }
        }

        private static void Describe(CommandReply reply, StringBuilder text)
        {
            text.Append(reply.Kind).Append(':').Append(EngineHarness.Text(reply));
            if (reply.Items == null) return;
            text.Append('[');
            foreach (CommandReply item in reply.Items)
            {
                Describe(item, text);
                text.Append(',');
            }
            text.Append(']');
        }

        #endregion

        #region Execution

        private static async Task UndeclaredAsync(CancellationToken token)
        {
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
            {
                DataTypeContext other = harness.Context.Clone(new DataTypeContainer("other", "other", 1));
                await harness.RunAsync(other, token, "SET", "k", "1").ConfigureAwait(false);
                harness.Context.ContainerResolver = new ListedContainerResolver(new List<DataTypeContainer> { harness.Context.Container, other.Container }, true);
                await harness.OkAsync("SET", "k", "1").ConfigureAwait(false);
                await harness.OkAsync("SET", "u", "1").ConfigureAwait(false);
                await harness.OkAsync("RPUSH", "l", "1").ConfigureAwait(false);
                string[][] escapes = new string[][]
                {
                    new string[] { "GET", "u" }, new string[] { "SET", "u", "2" }, new string[] { "DEL", "k", "u" }, new string[] { "MSET", "k", "2", "u", "2" },
                    new string[] { "RENAME", "k", "u" }, new string[] { "COPY", "k", "u", "REPLACE" }, new string[] { "SORT", "l", "STORE", "u" }, new string[] { "SINTERSTORE", "u", "k" },
                    new string[] { "KEYS", "*" }, new string[] { "SCAN", "0" }, new string[] { "DBSIZE" }, new string[] { "RANDOMKEY" }, new string[] { "FLUSHDB" }, new string[] { "FLUSHALL" },
                    new string[] { "MOVE", "k", "1" }, new string[] { "COPY", "k", "k", "DB", "1", "REPLACE" }, new string[] { "SORT", "l", "BY", "u*", "GET", "u*" }, new string[] { "TS.ADD", "u", "1", "1" }
                };
                foreach (string[] escape in escapes)
                {
                    ScriptExecutionRequest request = Keyed(harness.ContainerId, async (s, t) =>
                    {
                        try
                        {
                            await s.ExecuteAsync(DataTypeCommandParser.Parse(escape), t).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                            // A script's pcall.
                        }
                        return CommandReply.Nil;
                    }, "k", "l");
                    await Check.ThrowsAsync<ScriptIsolationException>(() => harness.Engine.ScriptExecuteAsync(harness.Context, request, token), String.Join(" ", escape)).ConfigureAwait(false);
                    CheckFree(harness.Store);
                }
                await Check.ThrowsAsync<ScriptIsolationException>(() => harness.Engine.ScriptExecuteAsync(harness.Context, Keyed(harness.ContainerId, (s, t) => s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "SET", "k", "2" }), other, t), "k"), token), "another container").ConfigureAwait(false);
                Check.Equal("1 1", EngineHarness.Text(await harness.OkAsync("GET", "k").ConfigureAwait(false)) + " " + EngineHarness.Text(await harness.OkAsync("GET", "u").ConfigureAwait(false)), "nothing changed");
                Check.Equal("1", EngineHarness.Text(await harness.RunAsync(other, token, "GET", "k").ConfigureAwait(false)), "nothing changed in the other container");

                // The engine's own check, for a command that looks for a key it does not name.
                MemoryEngineCore core = new MemoryEngineCore(harness.Store, null, false).ForTransaction(new MemoryWriteScope(harness.ContainerId, new DataTypeLockKey[] { new DataTypeLockKey(harness.ContainerId, "k") }));
                MemoryContainer container = harness.Store.GetContainer(harness.ContainerId)!;
                using (MemoryKeyLock held = await core.LockKeyAsync(harness.Context, "k", false, token).ConfigureAwait(false)) Check.True(held.Container != null, "a declared key");
                await Check.ThrowsAsync<ScriptIsolationException>(async () => await core.LockKeyAsync(harness.Context, "u", false, token).ConfigureAwait(false), "one key").ConfigureAwait(false);
                await Check.ThrowsAsync<ScriptIsolationException>(async () => await core.LockKeyReadAsync(harness.Context, "u", token).ConfigureAwait(false), "one key to read").ConfigureAwait(false);
                await Check.ThrowsAsync<ScriptIsolationException>(async () => await core.RunKeyWriteAsync(harness.Context, "u", 0, (c, s) => s, token).ConfigureAwait(false), "a quick write").ConfigureAwait(false);
                await Check.ThrowsAsync<ScriptIsolationException>(async () => await core.LockKeysAsync(container, new string[] { "k", "u" }, token).ConfigureAwait(false), "keys").ConfigureAwait(false);
                await Check.ThrowsAsync<ScriptIsolationException>(async () => await core.LockKeysReadAsync(container, new string[] { "u" }, token).ConfigureAwait(false), "keys to read").ConfigureAwait(false);
                await Check.ThrowsAsync<ScriptIsolationException>(async () => await core.LockAcrossAsync(new DataTypeLockKey[] { new DataTypeLockKey("other", "k") }, null, token).ConfigureAwait(false), "keys of another container").ConfigureAwait(false);
                await Check.ThrowsAsync<ScriptIsolationException>(async () => await core.LockContainerAsync(container, token).ConfigureAwait(false), "the container").ConfigureAwait(false);
            }
        }

        private static async Task BesideAsync(CancellationToken token)
        {
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
            {
                string free = FreeKey(harness, "held");
                foreach (bool shared in new bool[] { true, false })
                {
                    await harness.OkAsync("SET", "held", "0").ConfigureAwait(false);
                    await harness.OkAsync("SET", free, "0").ConfigureAwait(false);
                    TaskCompletionSource<bool> inside = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource<bool> finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ScriptExecutionRequest request = Keyed(harness.ContainerId, async (s, t) =>
                    {
                        await s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "SET", "held", "1" }), t).ConfigureAwait(false);
                        inside.SetResult(true);
                        await finish.Task.ConfigureAwait(false);
                        return await s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "SET", "held", "2" }), t).ConfigureAwait(false);
                    }, "held");
                    request.TouchesOnlyKeys = shared;
                    Task running = Task.Run(() => harness.Engine.ScriptExecuteAsync(harness.Context, request, token), token);
                    await inside.Task.WaitAsync(_Wait, token).ConfigureAwait(false);

                    Task<CommandReply> elsewhere = Task.Run(() => harness.RunAsync("INCR", free), token);
                    Task second = Task.Run(() => harness.Engine.ScriptExecuteAsync(harness.Context, Keyed(harness.ContainerId, (s, t) => s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "INCR", free }), t), free), token), token);
                    if (shared)
                    {
                        await elsewhere.WaitAsync(_Wait, token).ConfigureAwait(false);
                        await second.WaitAsync(_Wait, token).ConfigureAwait(false);
                    }
                    Task<CommandReply> same = Task.Run(() => harness.RunAsync("GET", "held"), token);
                    Task<CommandReply> whole = Task.Run(() => harness.RunAsync("FLUSHDB"), token);
                    await Task.Delay(250, token).ConfigureAwait(false);
                    Check.Equal(shared, elsewhere.IsCompleted, "a command on another key");
                    Check.Equal(shared, second.IsCompleted, "a script on another key");
                    Check.False(same.IsCompleted, "a command on the script's key waits");
                    Check.False(whole.IsCompleted, "a command on the container waits");
                    finish.SetResult(true);
                    await Task.WhenAll(running, elsewhere, second, whole).WaitAsync(_Wait, token).ConfigureAwait(false);
                    string seen = EngineHarness.Text(await same.WaitAsync(_Wait, token).ConfigureAwait(false));
                    Check.True(seen == "2" || seen == "(nil)", "never the value from the middle of the script: " + seen);
                    CheckFree(harness.Store);
                }
            }
        }

        private static async Task RaceAsync(CancellationToken token)
        {
            foreach (bool shared in new bool[] { true, false })
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    ScriptHost host = NewHost(new TestScriptServer());
                    ScriptDefinition beside = Compile(host, _Increment, true);
                    ScriptDefinition alone = Compile(host, _IncrementAlone, false);
                    string[] counters = new string[] { "c0", "c1", "c2" };
                    foreach (string counter in counters) await harness.OkAsync("SET", counter, "0").ConfigureAwait(false);
                    const int rounds = 2000;
                    List<Task> tasks = new List<Task>();
                    for (int worker = 0; worker < 12; worker++)
                    {
                        int id = worker;
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < rounds; i++)
                            {
                                string counter = counters[(i + id) % counters.Length];
                                if (id % 4 < 2) await RunAsync(host, harness, id % 8 == 1 ? alone : beside, shared, token, counter).ConfigureAwait(false);
                                else if (id % 4 == 2) await harness.OkAsync("INCR", counter).ConfigureAwait(false);
                                else
                                {
                                    DataTypeTransactionRequest batch = new DataTypeTransactionRequest();
                                    batch.Entries.Add(new DataTypeTransactionEntry(harness.Context, DataTypeCommandParser.Parse(new string[] { "DECR", counter })));
                                    batch.Entries.Add(new DataTypeTransactionEntry(harness.Context, DataTypeCommandParser.Parse(new string[] { "INCRBY", counter, "2" })));
                                    await harness.Engine.TransactionExecuteAsync(harness.Context, batch, token).ConfigureAwait(false);
                                }
                            }
                        }, token));
                    }
                    await Task.WhenAll(tasks).WaitAsync(_Wait, token).ConfigureAwait(false);
                    Check.Equal(12L * rounds, await SumAsync(harness, counters).ConfigureAwait(false), "every increment counts, shared: " + shared);
                    CheckFree(harness.Store);
                }
            }
        }

        private static async Task ControlAsync(CancellationToken token)
        {
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
            {
                // What a script would do that is classed as shared, declares no key, and is not checked.
                MemoryDataTypeEngine view = harness.Engine.CreateTransactionView(new MemoryWriteScope(Array.Empty<string>(), false, false));
                long lost = 0;
                for (int round = 0; round < 50 && lost == 0; round++)
                {
                    await harness.OkAsync("SET", "n", "0").ConfigureAwait(false);
                    List<Task> tasks = new List<Task>();
                    for (int worker = 0; worker < 8; worker++)
                    {
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < 1000; i++)
                            {
                                long value = Int64.Parse(EngineHarness.Text(await DataTypeCommandParser.Parse(new string[] { "GET", "n" }).ExecuteAsync(view, harness.Context, token).ConfigureAwait(false)), CultureInfo.InvariantCulture);
                                await DataTypeCommandParser.Parse(new string[] { "SET", "n", (value + 1).ToString(CultureInfo.InvariantCulture) }).ExecuteAsync(view, harness.Context, token).ConfigureAwait(false);
                            }
                        }, token));
                    }
                    await Task.WhenAll(tasks).WaitAsync(_Wait, token).ConfigureAwait(false);
                    lost = 8000 - await SumAsync(harness, "n").ConfigureAwait(false);
                }
                Check.True(lost > 0, "updates are lost without locks");
            }
        }

        private static async Task OppositeAsync(CancellationToken token)
        {
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
            {
                ScriptHost host = NewHost(new TestScriptServer());
                ScriptDefinition transfer = Compile(host, _Transfer, true);
                ScriptDefinition loop = Compile(host, "for _, key in ipairs(KEYS) do redis.call('incrby', key, 1) end for _, key in ipairs(KEYS) do redis.call('decrby', key, 1) end", true);
                string[] accounts = Enumerable.Range(0, 6).Select(i => "acc" + i).ToArray();
                foreach (string account in accounts) await harness.OkAsync("SET", account, "1000").ConfigureAwait(false);
                List<Task> tasks = new List<Task>();
                for (int worker = 0; worker < 10; worker++)
                {
                    int id = worker;
                    tasks.Add(Task.Run(async () =>
                    {
                        Random random = new Random(id);
                        for (int i = 0; i < 2000; i++)
                        {
                            string from = accounts[random.Next(accounts.Length)];
                            string to = accounts[random.Next(accounts.Length)];
                            if (id < 6) await RunAsync(host, harness, transfer, true, token, from, to).ConfigureAwait(false);
                            else if (id < 8) await RunAsync(host, harness, loop, true, token, accounts.OrderBy(_ => random.Next()).ToArray()).ConfigureAwait(false);
                            else
                            {
                                DataTypeTransactionRequest batch = new DataTypeTransactionRequest();
                                batch.Entries.Add(new DataTypeTransactionEntry(harness.Context, DataTypeCommandParser.Parse(new string[] { "DECR", from })));
                                batch.Entries.Add(new DataTypeTransactionEntry(harness.Context, DataTypeCommandParser.Parse(new string[] { "INCR", to })));
                                if (i % 50 == 0) batch.Entries.Add(new DataTypeTransactionEntry(harness.Context, DataTypeCommandParser.Parse(new string[] { "DBSIZE" })));
                                await harness.Engine.TransactionExecuteAsync(harness.Context, batch, token).ConfigureAwait(false);
                            }
                        }
                    }, token));
                }
                await Task.WhenAll(tasks).WaitAsync(_Wait, token).ConfigureAwait(false);
                Check.Equal(6000L, await SumAsync(harness, accounts).ConfigureAwait(false), "the sum stays");
                CheckFree(harness.Store);
            }
        }

        private static async Task StopAsync(CancellationToken token)
        {
            using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(256L * 1024 * 1024, "noeviction")))
            {
                // A script that shares is short, so each command takes a moment here: after the first write in the server, and
                // before it, where a script has only a few milliseconds, in the rules.
                ScriptHost host = NewHost(new TestScriptServer { OnRecord = (spec, args) => { if (spec.IsWrite) Thread.Sleep(1); } });
                TestScriptPolicy slow = new TestScriptPolicy(harness.ContainerId, "exists") { Delay = TimeSpan.FromMicroseconds(50) };
                byte[][] arguments = Enumerable.Range(0, ScriptSharingLimits.MaxRounds).Select(i => Encoding.UTF8.GetBytes("a" + i)).ToArray();
                ScriptDefinition reader = Compile(host, "for _, v in ipairs(ARGV) do redis.call('exists', KEYS[1]) end return 'done'", true);
                ScriptDefinition writer = Compile(host, "for _, v in ipairs(ARGV) do redis.call('rpush', KEYS[1], v) end return 'done'", true);
                ScriptLimits unlimited = new ScriptLimits { MaxDuration = TimeSpan.FromMinutes(2), MaxCommands = 1000000 };

                ScriptResult late = await host.ExecuteAsync(harness.Engine, Call(writer, harness, arguments, new ScriptLimits { MaxDuration = TimeSpan.FromMilliseconds(5) }, null, "s"), token).ConfigureAwait(false);
                Check.Equal(ScriptOutcomeEnum.TimeLimit, late.Outcome, "time limit");
                CheckFree(harness.Store);
                ScriptResult many = await host.ExecuteAsync(harness.Engine, Call(writer, harness, arguments, new ScriptLimits { MaxCommands = 10 }, null, "ten"), token).ConfigureAwait(false);
                Check.Equal(ScriptOutcomeEnum.CommandLimit, many.Outcome, "command limit");
                Check.Equal("10", EngineHarness.Text(await harness.OkAsync("LLEN", "ten").ConfigureAwait(false)), "earlier writes stay, as for a script that runs alone");

                int killed = 0;
                int unkillable = 0;
                for (int i = 0; i < 40 && (killed < 3 || unkillable < 3); i++)
                {
                    bool writes = i % 2 == 1;
                    string key = "k" + i;
                    ScriptControl control = new ScriptControl(String.Empty, harness.ContainerId, null, Array.Empty<byte[]>(), false, Stopwatch.GetTimestamp());
                    ScriptCall call = Call(writes ? writer : reader, harness, arguments, unlimited, control, key);
                    if (!writes) call.Policy = slow;
                    Task<ScriptResult> running = Task.Run(() => host.ExecuteAsync(harness.Engine, call, token), token);
                    while (!running.IsCompleted && (writes ? harness.Entry(key) == null : control.Elapsed < TimeSpan.FromMilliseconds(1))) await Task.Yield();
                    ScriptKillResultEnum answer = control.Kill();
                    ScriptResult result = await running.WaitAsync(_Wait, token).ConfigureAwait(false);
                    if (answer == ScriptKillResultEnum.Killed)
                    {
                        Check.Equal(ScriptOutcomeEnum.Killed, result.Outcome, "killed");
                        Check.Equal("(nil)", EngineHarness.Text(await harness.RunAsync("LPOP", key).ConfigureAwait(false)), "a killed script wrote nothing");
                        killed++;
                    }
                    else
                    {
                        Check.Equal(ScriptOutcomeEnum.Completed, result.Outcome, "not killed: " + answer);
                        if (answer == ScriptKillResultEnum.Unkillable) unkillable++;
                    }
                    CheckFree(harness.Store);
                    Check.False((await harness.RunAsync("DEL", key).ConfigureAwait(false)).IsError, "its key is free");
                }
                Check.True(killed >= 3 && unkillable >= 3, "both answers were seen: " + killed + " killed, " + unkillable + " unkillable");

                using (CancellationTokenSource left = new CancellationTokenSource())
                {
                    // A caller that leaves while it waits for a key
                    int stripe = harness.Store.Locks.GetStripe(harness.ContainerId, "busy");
                    await harness.Store.Locks.WaitAsync(stripe, token).ConfigureAwait(false);
                    Task<ScriptResult> waiting = Task.Run(() => host.ExecuteAsync(harness.Engine, Call(reader, harness, arguments, unlimited, null, "busy"), left.Token), token);
                    await Task.Delay(100, token).ConfigureAwait(false);
                    Check.False(waiting.IsCompleted, "waits for its key");
                    left.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(() => waiting.WaitAsync(_Wait, token), "left").ConfigureAwait(false);
                    harness.Store.Locks.Release(stripe);
                    CheckFree(harness.Store);
                    Check.False((await harness.RunAsync("SET", "busy", "1").ConfigureAwait(false)).IsError, "the key is free");
                }
            }
        }

        private static async Task ServerAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, null, token).ConfigureAwait(false);
            using RespPushClient client = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            MemoryStore store = server.Server.MemoryStore!;
            await client.CommandAsync("SET", "warm", "1").ConfigureAwait(false);
            MemoryContainer container = store.GetContainers().Find(c => c.TryGetEntry("warm", out MemoryEntry _))!;
            const string beside = "return redis.call('incr', KEYS[1])";
            const string alone = "return redis.call('incr', KEYS[1] .. '')";
            string sha = ScriptHost.Sha(Encoding.UTF8.GetBytes(beside));
            string library = "#!lua name=sharing\nredis.register_function('bump', function(keys, args) return redis.call('incr', keys[1]) end)";
            Check.True((await client.CommandAsync("FUNCTION", "LOAD", library).ConfigureAwait(false)).Contains("sharing", StringComparison.Ordinal), "library");

            foreach (bool enabled in new bool[] { true, false, true })
            {
                // The switch also applies to scripts that are in the cache.
                server.Settings!.Resp.Scripting.SharedPathEnabled = enabled;
                string name = enabled ? "on: " : "off: ";
                Check.Equal(enabled, await RunsBesideAsync(client, container, token, new string[] { "EVAL", beside, "1", "n" }).ConfigureAwait(false), name + "EVAL");
                Check.Equal(enabled, await RunsBesideAsync(client, container, token, new string[] { "EVALSHA", sha, "1", "n" }).ConfigureAwait(false), name + "EVALSHA");
                Check.Equal(enabled, await RunsBesideAsync(client, container, token, new string[] { "MULTI" }, new string[] { "EVALSHA", sha, "1", "n" }, new string[] { "GET", "n" }, new string[] { "EXEC" }).ConfigureAwait(false), name + "in MULTI");
                Check.Equal(enabled, await RunsBesideAsync(client, container, token, new string[] { "MULTI" }, new string[] { "SCRIPT", "LOAD", "--" + enabled + "\n" + beside }, new string[] { "EVALSHA", ScriptHost.Sha(Encoding.UTF8.GetBytes("--" + enabled + "\n" + beside)), "1", "n" }, new string[] { "EXEC" }).ConfigureAwait(false), name + "loaded in the same MULTI");
                Check.False(await RunsBesideAsync(client, container, token, new string[] { "EVAL", alone, "1", "n" }).ConfigureAwait(false), name + "a script that computes its key");
                Check.False(await RunsBesideAsync(client, container, token, new string[] { "MULTI" }, new string[] { "EVALSHA", sha, "1", "n" }, new string[] { "EVAL", alone, "1", "n" }, new string[] { "EXEC" }).ConfigureAwait(false), name + "with a script alone in one MULTI");
                Check.False(await RunsBesideAsync(client, container, token, new string[] { "EVAL", "redis.call('select', 1) return redis.call('incr', KEYS[1])", "1", "n" }).ConfigureAwait(false), name + "a script that reaches another database");
                Check.False(await RunsBesideAsync(client, container, token, new string[] { "FCALL", "bump", "1", "n" }).ConfigureAwait(false), name + "a function");
            }
            // Eight increments in each of three rounds, and one more each where MULTI has two. SELECT counted in database 1.
            Check.Equal("$2\r\n24\r\n", await client.CommandAsync("GET", "n").ConfigureAwait(false), "every call ran once");
            CheckFree(store);

            server.Settings!.Resp.Scripting.SharedPathEnabled = true;
            Check.Equal("True -", await TraceAsync(client, "EVAL", beside, "1", "n").ConfigureAwait(false), "trace of a shared script");
            Check.Equal("False it calls INCR with a key that is not an element of KEYS", await TraceAsync(client, "EVAL", alone, "1", "n").ConfigureAwait(false), "trace of a script alone");
            server.Settings!.Resp.Scripting.SharedPathEnabled = false;
            Check.Equal("False Resp.Scripting.SharedPathEnabled is off", await TraceAsync(client, "EVAL", beside, "1", "n").ConfigureAwait(false), "trace with sharing off");
            server.Settings!.Resp.Scripting.SharedPathEnabled = true;

            // Scripts in MULTI race with scripts, commands, and a container-wide command.
            await client.CommandAsync("SET", "r", "0").ConfigureAwait(false);
            List<Task> tasks = new List<Task>();
            for (int worker = 0; worker < 8; worker++)
            {
                int id = worker;
                tasks.Add(Task.Run(async () =>
                {
                    using RespPushClient own = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
                    for (int i = 0; i < 500; i++)
                    {
                        if (id == 0) await own.CommandAsync("INCR", "r").ConfigureAwait(false);
                        else if (id % 2 == 0) Check.Equal("$-1\r\n", await own.CommandAsync("EVAL", _Increment, "1", "r").ConfigureAwait(false), "script");
                        else
                        {
                            await own.CommandAsync("MULTI").ConfigureAwait(false);
                            await own.CommandAsync("EVAL", id == 1 ? _IncrementAlone : _Increment, "1", "r").ConfigureAwait(false);
                            if (i % 20 == 0) await own.CommandAsync("DBSIZE").ConfigureAwait(false);
                            string reply = await own.CommandAsync("EXEC").ConfigureAwait(false);
                            Check.True(reply.StartsWith('*') && !reply.Contains("-ERR", StringComparison.Ordinal), "EXEC: " + reply);
                        }
                    }
                }, token));
            }
            await Task.WhenAll(tasks).WaitAsync(_Wait, token).ConfigureAwait(false);
            Check.Equal("$4\r\n4000\r\n", await client.CommandAsync("GET", "r").ConfigureAwait(false), "every increment counts");
            CheckFree(store);
        }

        // What the span of a script says about its class.
        private static async Task<string> TraceAsync(RespPushClient client, params string[] command)
        {
            string sha = ScriptHost.Sha(Encoding.UTF8.GetBytes(command[1]));
            TaskCompletionSource<string> seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ActivityListener listener = new ActivityListener())
            {
                listener.ShouldListenTo = source => source.Name == PepperXTelemetry.SourceName;
                listener.Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded;
                listener.ActivityStopped = activity =>
                {
                    if (activity.OperationName == ScriptTelemetry.SpanName && (string?)activity.GetTagItem("pepperx.script.sha") == sha)
                        seen.TrySetResult(activity.GetTagItem("pepperx.script.shared") + " " + (activity.GetTagItem("pepperx.script.exclusive_reason") ?? "-"));
                };
                ActivitySource.AddActivityListener(listener);
                await client.CommandAsync(command).ConfigureAwait(false);
                return await seen.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
        }

        // Whether the last command answers while another reader is inside the container.
        private static async Task<bool> RunsBesideAsync(RespPushClient client, MemoryContainer container, CancellationToken token, params string[][] commands)
        {
            for (int i = 0; i < commands.Length - 1; i++) await client.CommandAsync(commands[i]).ConfigureAwait(false);
            await container.Gate.EnterReadAsync(token).ConfigureAwait(false);
            bool beside;
            Task<string> reply;
            try
            {
                reply = client.CommandAsync(commands[commands.Length - 1]);
                // Ten seconds say that it waits for ever; a script that is alone waits for the reader.
                Stopwatch watch = Stopwatch.StartNew();
                while (!reply.IsCompleted && !container.Gate.WriterActive && watch.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(1, token).ConfigureAwait(false);
                beside = reply.IsCompleted;
            }
            finally
            {
                container.Gate.ExitRead();
            }
            string text = await reply.WaitAsync(_Wait, token).ConfigureAwait(false);
            Check.False(text.StartsWith('-') || text.Contains("-ERR", StringComparison.Ordinal), "answer: " + text);
            return beside;
        }

        #endregion

        #region Helpers

        private static ScriptHost NewHost(TestScriptServer server)
        {
            return new ScriptHost(_Table, server, RespInfoBuilder.RedisVersion, Environment.ProcessorCount);
        }

        private static string? Reason(ScriptHost host, string source)
        {
            return host.Compile(Encoding.UTF8.GetBytes(source), new ScriptLimits()).Code.ExclusiveReason;
        }

        private static ScriptDefinition Compile(ScriptHost host, string source, bool shared)
        {
            ScriptDefinition script = host.Compile(Encoding.UTF8.GetBytes(source), new ScriptLimits());
            Check.Equal(shared, script.Code.ExclusiveReason == null, "class of " + source + ": " + script.Code.ExclusiveReason);
            return script;
        }

        private static ScriptExecutionRequest Keyed(string containerId, ScriptBody body, params string[] keys)
        {
            return new ScriptExecutionRequest(body) { Keys = keys.Select(k => new DataTypeLockKey(containerId, k)).ToArray(), TouchesOnlyKeys = true };
        }

        private static ScriptCall Call(ScriptDefinition script, EngineHarness harness, byte[][] arguments, ScriptLimits limits, ScriptControl? control, params string[] keys)
        {
            return new ScriptCall(script, harness.Context) { Keys = keys.Select(Encoding.UTF8.GetBytes).ToArray(), Arguments = arguments, Limits = limits, Control = control };
        }

        private static async Task RunAsync(ScriptHost host, EngineHarness harness, ScriptDefinition script, bool shared, CancellationToken token, params string[] keys)
        {
            ScriptCall call = Call(script, harness, Array.Empty<byte[]>(), new ScriptLimits(), null, keys);
            call.IsShared = shared;
            ScriptResult result = await host.ExecuteAsync(harness.Engine, call, token).ConfigureAwait(false);
            Check.Equal(ScriptOutcomeEnum.Completed, result.Outcome, "script: " + EngineHarness.Text(result.Reply));
        }

        private static async Task<long> SumAsync(EngineHarness harness, params string[] counters)
        {
            long sum = 0;
            foreach (string counter in counters) sum += Int64.Parse(EngineHarness.Text(await harness.OkAsync("GET", counter).ConfigureAwait(false)), CultureInfo.InvariantCulture);
            return sum;
        }

        private static string FreeKey(EngineHarness harness, string held)
        {
            int taken = harness.Store.Locks.GetStripe(harness.ContainerId, held);
            for (int i = 0; ; i++)
            {
                if (harness.Store.Locks.GetStripe(harness.ContainerId, "free" + i) != taken) return "free" + i;
            }
        }

        private static void CheckFree(MemoryStore store)
        {
            foreach (MemoryContainer container in store.GetContainers())
            {
                Check.Equal(0, container.Gate.ReaderCount, "no reader left in " + container.GetName());
                Check.False(container.Gate.WriterActive, "no writer left in " + container.GetName());
                Check.True(container.Gate.ScriptHold == null, "no script left in " + container.GetName());
            }
            for (int i = 0; i < store.Locks.StripeCount; i++) Check.False(store.Locks.IsWriterHeld(i) || store.Locks.ReaderCount(i) > 0, "no key left locked");
        }

        #endregion
    }
}
