namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Runtime.ExceptionServices;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Libraries;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// The Lua libraries cjson, cmsgpack, struct, and bit against answers captured from the pinned Redis, and hostile scripts that use
    /// them. Needs no server. Set <c>LUA_LIBRARY_REDIS</c> to the host and port of a disposable Redis to compare random calls with it, and
    /// <c>LUA_FUZZ_SECONDS</c> to do so for longer.
    /// </summary>
    public static class LuaLibrarySuite
    {
        private const string Suite = "LuaLibrary";
        private const long MemoryLimit = 64L * 1024 * 1024;
        private static readonly TimeSpan _ProbeTimeLimit = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _TimeLimit = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan _Grace = TimeSpan.FromMilliseconds(250);

        // Probes that PepperX answers differently, by a distinctive part of their source, and why.
        private static readonly Dictionary<string, string> _Skips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "return #cmsgpack.unpack('\\148\\192\\1\\2\\192')", "the length of a table with holes depends on how Lua stores the table" }
        };

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(Suite, "Probes", "Every library probe answers as the pinned Redis does", ProbesAsync),
                new TestCaseDescriptor(Suite, "Reset", "The cjson options of one script do not reach the next", ResetAsync),
                new TestCaseDescriptor(Suite, "Sealed", "Scripts cannot change the libraries, only what cjson.new returns", SealedAsync),
                new TestCaseDescriptor(Suite, "ErrorsReleaseMemory", "Errors that a script catches do not count toward its memory for ever", ErrorsReleaseMemoryAsync),
                new TestCaseDescriptor(Suite, "Fuzz", "Random calls cause no internal error, and give Redis's answer if LUA_LIBRARY_REDIS is set", FuzzAsync)
            };
            foreach (string line in Encoding.UTF8.GetString(ScriptFixtures.Read("library-hostile.txt")).Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab < 1 || line[0] == '#') continue;
                string source = line.Substring(tab + 1);
                cases.Add(new TestCaseDescriptor(Suite, line.Substring(0, tab), "Ends within its limits: " + (source.Length > 80 ? source.Substring(0, 80) + "..." : source), ct => HostileAsync(source, ct)));
            }
            return new TestSuiteDescriptor(Suite, "Lua libraries of Redis", cases);
        }

        private static async Task ProbesAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1, OpenLibraries);
            using JsonDocument document = JsonDocument.Parse(ScriptFixtures.Read("library-probes.json"));
            string wrapper = document.RootElement.GetProperty("wrapper").GetString()!;
            bool captureIsX64 = document.RootElement.GetProperty("processor").GetString() == "x86-64";
            List<string> failures = new List<string>();
            HashSet<string> skipsUsed = new HashSet<string>(StringComparer.Ordinal);
            int compared = 0;
            foreach (JsonElement result in document.RootElement.GetProperty("results").EnumerateArray())
            {
                string probe = result.GetProperty("probe").GetString()!;
                JsonElement reply = result.GetProperty("reply");
                string expected = reply.ValueKind == JsonValueKind.String
                    ? reply.GetString()!
                    : String.Join(" | ", reply.EnumerateArray().Select(v => v.GetString()));
                string actual = await RunProbeAsync(pool, wrapper.Replace("PROBE", probe, StringComparison.Ordinal), token).ConfigureAwait(false);
                // PepperX gives the answers of x86-64 on every processor, so a capture from another one says nothing here.
                if (!captureIsX64 && result.TryGetProperty("processorDependent", out _)) continue;
                compared++;
                string? skip = _Skips.Keys.FirstOrDefault(s => probe.Contains(s, StringComparison.Ordinal));
                if (skip != null) skipsUsed.Add(skip);
                else if (!String.Equals(expected, actual, StringComparison.Ordinal)) failures.Add(Environment.NewLine + probe + Environment.NewLine + "  expected " + Visible(expected) + Environment.NewLine + "  actual   " + Visible(actual));
            }
            Check.True(compared >= 1000, "only " + compared + " probes");
            Check.Equal(_Skips.Count, skipsUsed.Count, "every skip still matches a probe");
            Check.True(failures.Count == 0, failures.Count + " probes differ:" + String.Join(String.Empty, failures.Take(40)));
        }

        private static async Task ResetAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1, OpenLibraries);
            const string read = "local a, b, c = cjson.encode_sparse_array() return table.concat({tostring(a), b, c, cjson.encode_max_depth(), cjson.decode_max_depth(), cjson.encode_number_precision(),"
                + " tostring(cjson.encode_keep_buffer()), tostring(cjson.encode_invalid_numbers()), tostring(cjson.decode_invalid_numbers()), tostring(cjson.decode_array_with_array_mt())}, ' ')";
            const string change = "cjson.encode_sparse_array(true, 3, 4) cjson.encode_max_depth(5) cjson.decode_max_depth(6) cjson.encode_number_precision(7) cjson.encode_keep_buffer(false)"
                + " cjson.encode_invalid_numbers('null') cjson.decode_invalid_numbers(false) cjson.decode_array_with_array_mt(true) ";
            const string defaults = "false 2 10 1000 1000 14 true false true false";
            Check.Equal(defaults, await RunProbeAsync(pool, "return {" + "(function() " + read + " end)()}", token).ConfigureAwait(false), "defaults");
            Check.Equal("true 3 4 5 6 7 false null false true", await RunProbeAsync(pool, change + "return {(function() " + read + " end)()}", token).ConfigureAwait(false), "changed");
            Check.Equal(1, pool.Idle, "the state went back");
            Check.Equal(defaults, await RunProbeAsync(pool, "return {" + "(function() " + read + " end)()}", token).ConfigureAwait(false), "defaults after a reset");
            RedisLibraries.Reset(new LuaStatePool(0).Rent());
        }

        private static async Task SealedAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1, OpenLibraries);
            foreach (string library in new string[] { "cjson", "cmsgpack", "struct", "bit" })
            {
                foreach (string change in new string[] { library + ".x = 1", "rawset(" + library + ", 'x', 1)", "setmetatable(" + library + ", {})", library + " = {}" })
                {
                    string answer = await RunProbeAsync(pool, "return {tostring(select(2, pcall(function() " + change + " end)))}", token).ConfigureAwait(false);
                    Check.True(answer.EndsWith("Attempt to modify a readonly table", StringComparison.Ordinal), change + ": " + answer);
                }
            }
            Check.Equal("1", await RunProbeAsync(pool, "local c = cjson.new() c.x = 1 return {tostring(c.x)}", token).ConfigureAwait(false), "a new instance can be changed");
        }

        private static async Task ErrorsReleaseMemoryAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1, OpenLibraries);
            string[] sources = new string[]
            {
                "local t = {('x'):rep(100000), function() end} for i = 1, 3000 do pcall(cjson.encode, t) end return {'done'}",
                "local s = '\"' .. ('\\\\n'):rep(50000) .. '\\\\q\"' for i = 1, 1000 do pcall(cjson.decode, s) end return {'done'}",
                "local s = ('['):rep(900) for i = 1, 10000 do pcall(cjson.decode, s) end return {'done'}",
                "local s = ('\\145'):rep(3000) for i = 1, 3000 do pcall(cmsgpack.unpack, s) end return {'done'}",
                "local s = ('x'):rep(100000) for i = 1, 3000 do pcall(struct.pack, 'sb', s, 'x') end return {'done'}"
            };
            foreach (string source in sources) Check.Equal("done", await RunProbeAsync(pool, source, token).ConfigureAwait(false), source);
        }

        private static async Task FuzzAsync(CancellationToken token)
        {
            string? endpoint = Environment.GetEnvironmentVariable("LUA_LIBRARY_REDIS");
            int seconds = Int32.TryParse(Environment.GetEnvironmentVariable("LUA_FUZZ_SECONDS"), out int configured) ? configured : 5;
            int seed = Int32.TryParse(Environment.GetEnvironmentVariable("LUA_FUZZ_SEED"), out int fixedSeed) ? fixedSeed : Random.Shared.Next();
            LuaLibraryProbeGenerator generator = new LuaLibraryProbeGenerator(seed);
            LuaStatePool pool = new LuaStatePool(1, OpenLibraries);
            List<string> problems = new List<string>();
            string current = String.Empty;
            EventHandler<FirstChanceExceptionEventArgs> watch = (_, e) =>
            {
                // A script can catch any error, so look at each one when it is thrown.
                if (e.Exception is NullReferenceException or IndexOutOfRangeException or InvalidCastException or ArgumentException or OverflowException or InvalidOperationException
                    && new StackTrace(e.Exception, false).ToString().Contains("PepperX.Core.Scripting.Libraries", StringComparison.Ordinal))
                    problems.Add(Environment.NewLine + e.Exception + Environment.NewLine + "  in " + current);
            };
            RawResp? redis = String.IsNullOrEmpty(endpoint) ? null : await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false);
            int runs = 0;
            AppDomain.CurrentDomain.FirstChanceException += watch;
            try
            {
                Stopwatch clock = Stopwatch.StartNew();
                while (clock.Elapsed < TimeSpan.FromSeconds(seconds) && problems.Count < 20)
                {
                    current = generator.Next();
                    string source = LuaLibraryProbeGenerator.Prelude + current;
                    string actual = await RunProbeAsync(pool, source, token).ConfigureAwait(false);
                    runs++;
                    if (redis == null) continue;
                    if (current.Contains("cjson.", StringComparison.Ordinal)) await redis.CommandAsync("SCRIPT", "FLUSH", "SYNC").ConfigureAwait(false);
                    string reply = await redis.CommandAsync("EVAL", source, "0").ConfigureAwait(false);
                    string expected = "$" + actual.Length + "\r\n" + actual + "\r\n";
                    if (reply != expected) problems.Add(Environment.NewLine + current + Environment.NewLine + "  expected " + Visible(reply) + Environment.NewLine + "  actual   " + Visible(expected));
                }
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= watch;
                redis?.Dispose();
            }
            Check.True(problems.Count == 0, "seed " + seed + ", " + runs + " runs:" + String.Join(String.Empty, problems));
            if (seconds > 60 || redis != null) Console.WriteLine("Lua library fuzz: " + runs + " calls, seed " + seed + (redis == null ? String.Empty : ", compared with Redis"));
        }

        private static async Task HostileAsync(string source, CancellationToken token)
        {
            // A busy test machine can delay one run, so a slow one gets a second chance. A real gap is slow every time.
            TimeSpan elapsed = TimeSpan.Zero;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                GC.Collect();
                LuaState state = new LuaStatePool(0, OpenLibraries).Rent();
                state.Budget.Start(MemoryLimit, _TimeLimit, token);
                Stopwatch watch = Stopwatch.StartNew();
                Task run = Task.Run(() => RunHostileAsync(state, source, token), token);
                if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15), token)).ConfigureAwait(false) != run) throw new TimeoutException("the script did not stop");
                elapsed = watch.Elapsed;
                await run.ConfigureAwait(false);
                Check.True(state.Budget.LiveBytes <= MemoryLimit * 3 / 2, "the script reached " + state.Budget.LiveBytes + " bytes");
                if (elapsed <= _TimeLimit + _Grace) return;
            }
            Check.True(false, "ran for " + elapsed.TotalMilliseconds + " ms with a limit of " + _TimeLimit.TotalMilliseconds);
        }

        private static async Task RunHostileAsync(LuaState state, string source, CancellationToken token)
        {
            try
            {
                await state.ExecuteAsync(state.LoadCore(source, "@user_script"), token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is LuaRuntimeException or OperationCanceledException)
            {
                // Any ordinary end is fine. Other exceptions fail the case.
            }
        }

        private static async Task<string> RunProbeAsync(LuaStatePool pool, string source, CancellationToken token)
        {
            CompiledScript script;
            try
            {
                script = pool.Compile(Encoding.UTF8.GetBytes(source), "user_script", MemoryLimit, _ProbeTimeLimit, token);
            }
            catch (LuaCompileException e)
            {
                return "-ERR Error compiling script (new function): " + e.Message;
            }

            LuaState state = pool.Rent();
            RedisLibraries.Reset(state);
            state.Budget.Start(MemoryLimit, _ProbeTimeLimit, token);
            try
            {
                LuaValue[] values = await state.ExecuteAsync(new LuaClosure(state, script.Prototype), token).ConfigureAwait(false);
                if (!values[0].TryRead(out LuaTable table)) return values[0].ToString();
                return String.Join(" | ", Enumerable.Range(1, table.ArrayLength).Select(i => table[i].ToString()));
            }
            catch (Exception e) when (e is LuaRuntimeException or OperationCanceledException)
            {
                return e.GetType().Name + ": " + e.Message;
            }
            finally
            {
                pool.Return(state);
            }
        }

        private static string Visible(string text)
        {
            StringBuilder visible = new StringBuilder();
            foreach (char value in text.Length > 600 ? text.Substring(0, 600) : text)
            {
                if (value is >= ' ' and <= '~') visible.Append(value);
                else visible.Append("\\x").Append(((int)value).ToString("x2"));
            }
            return visible.ToString();
        }

        private static void OpenLibraries(LuaState state)
        {
            RedisLibraries.Open(state);
        }
    }
}
