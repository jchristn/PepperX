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
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// T-SFZ: random scripts that mix Lua with <c>redis.call</c> and <c>redis.pcall</c>, compared with the pinned Redis by reply and by the state they
    /// leave. A seed names a session of <see cref="ScriptFuzzSession.Scripts"/> scripts on the same keys.
    /// <para>The default run is short. <c>LUA_FUZZ_SECONDS</c> makes T-SFZ-10 run longer, with <c>LUA_FUZZ_WORKERS</c> sessions at the same time
    /// (default 1). <c>LUA_FUZZ_SEED</c> sets its first seed, so that seed repeats one session with <c>LUA_FUZZ_SECONDS=0</c>.</para>
    /// </summary>
    public static class RespScriptFuzzSuite
    {
        #region Private-Members

        private const string Suite = "RespScriptFuzz";
        private const int FixedSeeds = 8;
        private const int SeedBase = 812100;
        private const int MaxDifferences = 25;
        private const int _SeedsPerRound = 1000;

        // Scripts cut down from what random ones found.
        private static readonly string[] _Text = new string[]
        {
            "local o={} for _,m in ipairs({'\\r\\n-nan','\\r\\nab','-\\r\\nab','\\r\\n-ab','\\n\\nA b\\n','-\\nA b\\n','\\nA\\nb\\n',' a','- a','\\r\\n a','--a','\\n--a b','-','- ','\\n- ','a\\n b','\\0a b','-\\0a b','a\\n\\0 b'}) do o[#o+1]=redis.error_reply(m).err..'|' end return o",
            "local r = redis.status_reply('a\\0b\\n') return {#r.ok}",
            "local r = redis.error_reply('-a\\0b\\r\\n\\n') return {#r.err, r.err}",
            "local r = redis.error_reply('\\0') return {#r.err, r.err}",
            "local r = redis.error_reply('') return {#r.err, r.err}",
            "local r = redis.error_reply('\\n') return {#r.err, r.err}",
            "local r = redis.error_reply('-\\n') return {#r.err, r.err}",
            "local r = redis.error_reply('A b\\nc\\n') return {#r.err, r.err}",
            "error({err='ab\\n\\n'})",
            "error({err='\\0'})",
            "error('\\0')",
            "error('x\\0', 0)",
            "error({err='x', source='a\\0b', line='1\\0'})",
            "redis.setresp(3) return {big_number='12\\0 3'}",
            "redis.setresp(3) return {big_number='12\\n'}",
            "redis.setresp(3) return {verbatim_string={format='a\\0b',string='x\\0y'}}",
            "return {{err='a\\0b'},{err='q\\r\\n'},{ok='z\\0'}}",
            "error(redis.error_reply('X\\0y'))",
            "return {redis.pcall('set', 'k', 'v', 'a\\0b')}",
            "return redis.pcall('get', 'a', 'b\\0')",
            "return {err='\\r\\nab\\r\\n\\r\\n'}",
            "return {err='ERR\\r\\nx\\n\\ny\\n'}",
            "return {ok='\\r\\nab\\r\\n\\r\\n'}",
            "return 'a\\0b'"
        };

        private static readonly string[] _Lines = new string[]
        {
            "local v1 = ('zz' + (1 + 0))\nlocal v2=1",
            "local v1 = ('zz' + (1 + 0\n))\nlocal v2=1",
            "local v1 = ('zz' + #[[long\nline]])\nlocal v2=1\nreturn 1",
            "local v1 = ('zz' + (select('#', [[long\nline]], nil)))\nlocal v2=1\nreturn 1",
            "local v1 = ('zz' + (select('#', [[long\nline]], nil) + (tonumber('abc', 7) or (0))))\nlocal v2=1\nreturn 1",
            "local v1 = ((bit.tohex(((10) * (255)))) + (select('#', [[long\nline]], nil) + (tonumber('abc', 7) or (0))))\nlocal v2=1\nreturn 1",
            "local v1 = ('zz' + (1 + (2 or (0))))\nlocal v2=1",
            "local v1 = ('zz' + (1 + (a or (0))))\nlocal v2=1",
            "local v1 = ('zz' + (a or 0))\nlocal v2=1",
            "local v1 = ('zz' + (a\n or 0\n))\nlocal v2=1",
            "local x = 1\nlocal y = x + x.y.z\n or 5",
            "local x='q'\nlocal v1 = (x + (x and x\n ))\n\nlocal v2=1",
            "local x='q'\nlocal v1 = x + x.y\n\nlocal v2=1",
            "local x={}\nreturn -\nx",
            "local x={}\nreturn -(x and\nx\n)",
            "local x={}\nreturn #(5 and\n5\n)",
            "local x={}\nreturn x ..\n'a' ..\nx\n ",
            "local x={}\nreturn 'a' .. 'b' .. (x and\nx\n)",
            "local x={}\nreturn 1 <\n(x and\nx\n)",
            "local x={}\nreturn (1 and\n1) < x",
            "local x={}\nreturn x\n < 1",
            "local x={}\nif x\n < 1\nthen return 1 end",
            "local x={}\nreturn x\n + 1",
            "local x={}\nreturn x\n +\n \n 1",
            "local x={}\nreturn x + 1 *\n2 +\n3",
            "local x={}\nreturn 1 + x *\n2 +\n3",
            "local x={}\nreturn x >= (2 and\n2)",
            "local x={}\nlocal y = x == 1 and\nx+1 or\n2",
            "local x={}\nreturn (x + 1\n+ 2)",
            "local x={}\nx.a = 1 + x\n+ 2",
            "local x={}\nreturn x.y.z\n + 1",
            "local x={}\nreturn x(\n1,\n2)",
            "local x={}\nreturn nope(\n1,\n2)",
            "local x={}\nreturn x.a(\n1,\n2\n)",
            "local x={}\nreturn {1,\nx+1,\n2}",
            "local x={}\nfor i = 1,\nx, 2\ndo end",
            "local x={}\nfor k, v in\nx\ndo end",
            "local x={}\nwhile x < 1\ndo end",
            "local x={}\nrepeat local y = 1\nuntil x\n < 1",
            "local x={}\nx.a.b\n= 1",
            "local x={}\nx.a\n.b = (1 and\n2)",
            "local x={}\nreturn x:foo(\n1)",
            "local x={}\nreturn x.a:foo(\n1)",
            "local x={}\nreturn x[nil\n] + 1",
            "local x={}\nlocal a, b = x + 1,\nx.y.z",
            "local x={}\nreturn not x + 1,\n2",
            "local x={}\nreturn 1 ^\nx",
            "local x={}\nreturn -x ^\n2",
            "local x={}\nreturn 2 ^ - (x and\nx)"
        };

        // Without STORE, Redis compares texts up to a NUL only.
        private static readonly string[] _Sorts = Sorts();

        // The array of a constructor has the size that Lua 5.1 gives it; '#' of a table with holes depends on it.
        private static readonly string[] _Constructors = Constructors();

        // Calls whose last argument gives several values, after a loop has used the registers above them.
        private static readonly string[] _Counts = new string[]
        {
            "local function f(...) for _ in ipairs({1, 2, 3}) do end local n = select('#', ...) return n end return {f(), f(1), f(1, 2), f(1, 2, 3)}",
            "local function f(...) for _ in pairs({1}) do end local a, b = select('#', ...), select('#', ...) return {a, b} end return f(1)",
            "local function f(...) for _ in string.gmatch('a b', '%w') do end if select('#', ...) <= select('#', ...) then return 'yes' end return 'no' end return f(1)",
            "local function g(...) return select('#', ...) end local function f(...) for _ in ipairs({1}) do end local n = g(...) return n end return {f(), f(1), f(nil, nil)}",
            "local function g() end local function f() for _ in ipairs({1}) do end local n = select('#', g()) return n end return f()",
            "local function g(...) return ... end local function f(...) for _ in ipairs({1}) do end local n = select('#', g(...)) return n end return {f(), f(1), f(1, 2)}",
            "local function f(...) for _ in ipairs({1}) do end local n = select('#', pcall(type, ...)) return n end return f(1)",
            "local function f(...) for _ in ipairs({1}) do end local t = {...} return #t end return {f(), f(1), f(1, 2)}",
            "local function f(...) for _ in ipairs({1}) do end return ... end return {select('#', f()), select('#', f(1)), (select('#', f(1, 2)))}",
            "local c = coroutine.wrap(function(...) for _ in ipairs({1}) do end local n = select('#', coroutine.yield(...)) return n end) c(1) return c()",
            "local function f(...) for _ in ipairs({1}) do end local n = redis.pcall('exists', ...) return n end return {f('a'), f('a', 'b')}"
        };

        private static readonly string[] _Wide = new string[]
        {
            "local o = {} for _, n in ipairs({1e100, -1e100, 1/0, -1/0, 0/0, 2^31, -2^31, 2^31 - 1, 2^32 + 2, -2^32 + 2, 2^53, 2^63, 1.9, -1.9}) do o[#o + 1] = string.format('%.17g', math.ldexp(1/3, n)) end return table.concat(o, ' ')",
            "local o = {} for _, n in ipairs({1e100, -1e100, 1/0, -1/0, 0/0, 2^31, -2^31 + 65, 2^31 - 1, 2^32 + 65, -2^32 + 65, 2^53 + 64, 65.9, -190.5, -191, 321, 0}) do o[#o + 1] = string.format('<%c%3c>', n, n) end return table.concat(o, ' ')"
        };

        // Command arguments that a script can send and few clients do.
        private static readonly string[] _Arguments = new string[]
        {
            "local k = 'sfz:z' redis.call('zadd', k, 0, 'a', 1, 'b', 2, 'c') local o = {} for _, m in ipairs({'', '\\0', '\\0z', '1\\0z', '(1\\0z', '(', '(\\0', '-inf\\0x', '1 ', ' 1', '1x', 'nan\\0'}) do local r = redis.pcall('zrangebyscore', k, m, '+inf') o[#o + 1] = r.err or table.concat(r, '') end redis.call('del', k) return o",
            "local k = 'sfz:z' redis.call('zadd', k, 0, 'a', 1, 'b', 2, 'c') local o = {#redis.call('zrevrangebyscore', k, '9\\0x', '0\\0'), redis.call('zcount', k, '1\\0', '5'), redis.call('zremrangebyscore', k, '1\\0', '9\\0')} redis.call('del', k) return o"
        };

        private static readonly string[] _NaN = new string[]
        {
            "return math.abs(0/0)..' '..(0/0)^1 ..' '..(-(0/0))^1 ..' '..(0/0)^0 ..' '..1^(0/0)..' '..(0/0)^(-(0/0))..' '..2^(0/0)..' '..2^(-(0/0)) ..' '..(-8)^(1/3)",
            "local n=0/0 return math.floor(n)..' '..math.ceil(n)..' '..math.sin(n)..' '..math.sin(1/0)..' '..math.log(-1)..' '..math.log(n)..' '..math.exp(n)..' '..math.max(n,1)..' '..math.max(1,n)..' '..math.min(-n,n)..' '..math.acos(2)..' '..math.asin(2)..' '..math.modf(n)..' '..math.cosh(n)..' '..math.atan2(n,1)..' '..math.log10(-1)..' '..math.tan(1/0)..' '..math.deg(n)..' '..math.fmod(1/0,1)..' '..math.fmod(1,n)..' '..math.frexp(n)",
            "local n=-(0/0) return math.floor(n)..' '..math.ceil(n)..' '..math.sin(n)..' '..math.cos(1/0)..' '..math.log(n)..' '..math.exp(n)..' '..math.sqrt(n)..' '..math.abs(n)..' '..math.modf(n)..' '..math.atan(n)..' '..math.atan2(n,1)..' '..math.atan2(1,n)..' '..math.deg(n)..' '..math.fmod(1,n)..' '..math.fmod(n,1)..' '..math.frexp(n)..' '..math.ldexp(n,1)..' '..math.sinh(n)..' '..math.tanh(n)",
            "local z,i=0,1/0 local n=z/z return tostring(n%3)..' '..tostring(-n%3)..' '..tostring(3%n)..' '..tostring(3%-n)..' '..tostring(n-n)..' '..tostring(n- -n)..' '..tostring(-n-n)..' '..tostring(n*-n)..' '..tostring(-n*n)..' '..tostring(-n/n)",
            "local n, o = 0/0, {} for _, x in ipairs({n, -n, 2, -2, 0, 1, 1/0, -1/0}) do for _, y in ipairs({n, -n, 0, 1, 2, 3, -1, -2, -3, 0.5, -0.5, 1/0, -1/0, 1e300}) do o[#o + 1] = tostring(x ^ y) end end return table.concat(o, ' ')"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            for (int i = 1; i <= FixedSeeds; i++)
            {
                int seed = SeedBase + i;
                cases.Add(Case("T-SFZ-" + i.ToString("00", CultureInfo.InvariantCulture), "Seed " + seed + ": " + ScriptFuzzSession.Scripts + " random scripts give the replies and state of Redis", (endpoint, ct) => RunAsync(endpoint, seed, 0, 1, ct)));
            }
            cases.Add(Case("T-SFZ-10", "Random scripts from a new seed; LUA_FUZZ_SECONDS makes the run longer", (endpoint, ct) =>
                RunAsync(endpoint, Number("LUA_FUZZ_SEED", Random.Shared.Next(1000000000)), Number("LUA_FUZZ_SECONDS", 5), Number("LUA_FUZZ_WORKERS", 1), ct)));
            cases.Add(new TestCaseDescriptor(Suite, "T-SFZ-11", "T-SFZ-11: Random scripts from a new seed with Resp.Scripting.SharedPathEnabled on", async ct =>
            {
                await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings => settings.Resp.Scripting.SharedPathEnabled = true, ct).ConfigureAwait(false);
                await RunAsync("127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), Number("LUA_FUZZ_SEED", Random.Shared.Next(1000000000)), Number("LUA_FUZZ_SECONDS", 5), Number("LUA_FUZZ_WORKERS", 1), ct).ConfigureAwait(false);
            }, skipReason: SkipReason()));
            cases.Add(Case("T-SFZ-21", "The text of err and ok ends at a NUL, and an error's last line ends are dropped", (endpoint, ct) => CompareAsync(endpoint, _Text, ct)));
            cases.Add(Case("T-SFZ-22", "The error of an operator over several lines names Redis's line", (endpoint, ct) => CompareAsync(endpoint, _Lines, ct)));
            cases.Add(Case("T-SFZ-23", "A NaN has the sign that Redis shows on x86-64, on every processor", (endpoint, ct) => CompareAsync(endpoint, _NaN, ct)));
            cases.Add(Case("T-SFZ-24", "Numbers that do not fit an int in math.ldexp and string.format('%c')", (endpoint, ct) => CompareAsync(endpoint, _Wide, ct)));
            cases.Add(Case("T-SFZ-25", "A score bound ends at a NUL", (endpoint, ct) => CompareAsync(endpoint, _Arguments, ct)));
            cases.Add(Case("T-SFZ-26", "A call after a loop gets the arguments that '...' and calls give, and no more", (endpoint, ct) => CompareAsync(endpoint, _Counts, ct)));
            cases.Add(Case("T-SFZ-27", "SORT ... ALPHA compares texts up to a NUL, unless it stores the result", (endpoint, ct) => CompareAsync(endpoint, _Sorts, ct)));
            cases.Add(Case("T-SFZ-28", "The length of a long table constructor, with and without holes", (endpoint, ct) => CompareAsync(endpoint, _Constructors, ct)));
            return new TestSuiteDescriptor(Suite, "RESP: random scripts against Redis", cases);
        }

        #endregion

        #region Private-Methods

        // Since 0.7.0 a key cannot hold NUL (F15): PepperX refuses such a key, a known incompatibility with Redis. So only
        // the elements without NUL get a weight key; an element holding NUL finds no weight on either server. The weights
        // live under sfz:v, not sfz:w, so the NUL-holding weight keys earlier runs left on Redis are never read.
        private static string[] Sorts()
        {
            List<string> scripts = new List<string>();
            foreach (string options in new string[] { "", ", 'DESC'", ", 'LIMIT', 0, 6", ", 'LIMIT', 1, 2", ", 'BY', 'sfz:v*'", ", 'BY', 'sfz:v*', 'DESC'", ", 'STORE', 'sfz:d'", ", 'BY', 'sfz:v*', 'STORE', 'sfz:d'" })
            {
                scripts.Add("redis.call('del', 'sfz:l', 'sfz:d') for _, k in ipairs({'a\\0z', 'a\\0b', 'a', 'a\\0c', 'B', 'b'}) do redis.call('rpush', 'sfz:l', k) if not string.find(k, '\\0', 1, true) then redis.call('set', 'sfz:v' .. k, 'x\\0' .. k) end end "
                    + "local v = redis.call('sort', 'sfz:l', 'ALPHA'" + options + ") if type(v) == 'number' then v = redis.call('lrange', 'sfz:d', 0, -1) end return v");
            }
            return scripts.ToArray();
        }

        private static string[] Constructors()
        {
            List<string> scripts = new List<string>();
            Random random = new Random(1);
            for (int n = 0; n < 400; n++)
            {
                double holes = random.NextDouble();
                int count = random.Next(1, n % 2 == 0 ? 70 : 1200);
                StringBuilder script = new StringBuilder("local t = {");
                for (int i = 0; i < count; i++) script.Append(random.NextDouble() < holes ? "nil," : "1,");
                for (int i = random.Next(0, 30); i > 0; i--) script.Append('k').Append(i).Append("=1,");
                scripts.Add(script.Append("} return #t").ToString());
            }
            StringBuilder big = new StringBuilder("local t = {");
            for (int i = 0; i < 300000; i++) big.Append("1,");
            scripts.Add(big.Append("} return #t").ToString());
            return scripts.ToArray();
        }

        private static TestCaseDescriptor Case(string id, string name, Func<string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await body("127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            }, skipReason: SkipReason());
        }

        private static string? SkipReason()
        {
            return !RedisReference.IsAvailable() ? RedisReference.SkipReason : PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
        }

        private static int Number(string variable, int standard)
        {
            return Int32.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : standard;
        }

        private static async Task CompareAsync(string endpoint, string[] scripts, CancellationToken token)
        {
            using RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, token).ConfigureAwait(false);
            using RawResp pepperx = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false);
            List<string> differences = new List<string>();
            foreach (string script in scripts)
            {
                string expected = await redis.CommandAsync("EVAL", script, "0").ConfigureAwait(false);
                string actual = await pepperx.CommandAsync("EVAL", script, "0").ConfigureAwait(false);
                if (expected != actual) differences.Add(script + Environment.NewLine + "  Redis   " + RedisParityRunner.Escape(expected) + Environment.NewLine + "  PepperX " + RedisParityRunner.Escape(actual));
            }
            Check.True(differences.Count == 0, differences.Count + " scripts differ from Redis:" + Environment.NewLine + String.Join(Environment.NewLine, differences));
        }

        // SCRIPT LOAD keeps its scripts for good, and a long run would fill Resp.Scripting.MaxCacheBytes and Redis's memory.
        // So two long runs must not use one Redis at the same time.
        private static async Task FlushAsync(string endpoint, CancellationToken token)
        {
            using RawResp client = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("SCRIPT", "FLUSH").ConfigureAwait(false), "SCRIPT FLUSH");
        }

        private static async Task RunAsync(string endpoint, int seed, int seconds, int workers, CancellationToken token)
        {
            Stopwatch clock = Stopwatch.StartNew();
            List<string> differences = new List<string>();
            int next = seed - 1;
            long scripts = 0;
            long errors = 0;
            long shared = 0;
            do
            {
                int last = next + _SeedsPerRound;
                await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
                {
                    do
                    {
                        ScriptFuzzSession session = new ScriptFuzzSession(Interlocked.Increment(ref next), endpoint);
                        string? difference = await session.RunAsync(token).ConfigureAwait(false);
                        Interlocked.Add(ref scripts, session.Ran);
                        Interlocked.Add(ref errors, session.Errors);
                        Interlocked.Add(ref shared, session.Shared);
                        if (difference == null) continue;
                        lock (differences) differences.Add(difference);
                    }
                    while (clock.Elapsed < TimeSpan.FromSeconds(seconds) && differences.Count < MaxDifferences && Volatile.Read(ref next) < last);
                }, token))).ConfigureAwait(false);
                if (next < last) continue;
                await FlushAsync(endpoint, token).ConfigureAwait(false);
                await FlushAsync(RedisReference.Endpoint, token).ConfigureAwait(false);
            }
            while (clock.Elapsed < TimeSpan.FromSeconds(seconds) && differences.Count < MaxDifferences);
            if (seconds > 0) Console.WriteLine("Script fuzz: " + scripts + " scripts (" + errors + " with an error reply, " + shared + " on the shared path when it is on), seeds " + seed + " to " + next + ", " + differences.Count + " differences");
            Check.True(differences.Count == 0, differences.Count + " sessions differ from Redis:" + Environment.NewLine + String.Join(Environment.NewLine, differences));
            if (scripts > 1000) Check.True(shared * 8 > scripts, "only " + shared + " of " + scripts + " scripts can use the shared path");
        }

        #endregion
    }
}
