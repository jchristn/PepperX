namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// The Lua interpreter against answers captured from the pinned Redis: every script in the corpus compiles, and every
    /// language probe gives the same values and error texts. Needs no server.
    /// </summary>
    public static class LuaConformanceSuite
    {
        private const string Suite = "LuaConformance";
        private const long MemoryLimit = 256L * 1024 * 1024;
        private static readonly TimeSpan _TimeLimit = TimeSpan.FromSeconds(10);

        // Probes that PepperX answers differently, by a distinctive part of their source, and why.
        private static readonly Dictionary<string, string> _Skips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "math.asin(1), math.acos(1)", "the last digit of tan depends on the C library of the platform" },
            { "return coroutine.wrap(f)()", "nested coroutines stop at a lower depth" },
            { "m.__index = function(t, k) d = d + 1 return t[k] end", "nested metamethods count as Lua calls, so they stop at a greater depth" },
            { "string.dump(function() end)", "string.dump always raises an error (accepted difference 2)" },
            { "for k in pairs(_G) do t[#t + 1] = k end", "the Redis libraries are opened by the script host, not by the interpreter" }
        };

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(Suite, "Lua interpreter conformance", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(Suite, "Corpus", "Every script of the client libraries compiles", ct => { Corpus(ct); return Task.CompletedTask; }),
                new TestCaseDescriptor(Suite, "Probes", "Every language probe answers as the pinned Redis does", ProbesOnLargeStackAsync),
                new TestCaseDescriptor(Suite, "SharedPrototype", "One compiled script runs on many states at the same time", SharedPrototypeAsync),
                new TestCaseDescriptor(Suite, "PoolReset", "A reused state keeps nothing of the script before", PoolResetAsync),
                new TestCaseDescriptor(Suite, "PoolDiscard", "A state that reached a limit is not reused", PoolDiscardAsync)
            });
        }

        private static void Corpus(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1);
            List<string> names = ScriptFixtures.CorpusNames();
            Check.True(names.Count >= 655, "corpus has " + names.Count + " scripts");
            List<string> failures = new List<string>();
            foreach (string name in names)
            {
                try
                {
                    pool.Compile(ScriptFixtures.Read(name), "user_script", MemoryLimit, _TimeLimit, token);
                }
                catch (LuaCompileException e)
                {
                    failures.Add(name + ": " + e.Message);
                }
            }
            Check.True(failures.Count == 0, "scripts that do not compile: " + String.Join("; ", failures));
        }

        // The probes of the nesting limit need more stack than a pool thread has when the frames are those of a Debug build.
        private static Task ProbesOnLargeStackAsync(CancellationToken token)
        {
            TaskCompletionSource done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread thread = new Thread(() =>
            {
                try
                {
                    ProbesAsync(token).GetAwaiter().GetResult();
                    done.SetResult();
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            }, 16777216);
            thread.IsBackground = true;
            thread.Start();
            return done.Task;
        }

        private static async Task ProbesAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1, state => state.Environment["redis"] = new LuaTable());
            using JsonDocument document = JsonDocument.Parse(ScriptFixtures.Read("probes.x86-64.json"));
            string wrapper = document.RootElement.GetProperty("wrapper").GetString()!;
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
                compared++;
                string? skip = _Skips.Keys.FirstOrDefault(s => probe.Contains(s, StringComparison.Ordinal));
                if (skip != null) skipsUsed.Add(skip);
                else if (!String.Equals(expected, actual, StringComparison.Ordinal)) failures.Add(Environment.NewLine + probe + Environment.NewLine + "  expected " + expected + Environment.NewLine + "  actual   " + actual);
            }
            Check.True(compared >= 968, "only " + compared + " probes");
            Check.Equal(_Skips.Count, skipsUsed.Count, "every skip still matches a probe");
            Check.True(failures.Count == 0, failures.Count + " probes differ:" + String.Join(String.Empty, failures.Take(20)));
        }

        private static async Task SharedPrototypeAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(8);
            CompiledScript script = pool.Compile(Encoding.UTF8.GetBytes("local t = {} for i = 1, 200 do t[i] = ARGV[1] .. i end return #table.concat(t)"), "user_script", MemoryLimit, _TimeLimit, token);
            List<Task> tasks = new List<Task>();
            for (int worker = 0; worker < 16; worker++)
            {
                string text = new string('x', worker + 1);
                tasks.Add(Task.Run(async () =>
                {
                    for (int i = 0; i < 100; i++)
                    {
                        LuaState state = pool.Rent();
                        ScriptSandbox.SetArguments(state, new LuaTable(), List(text));
                        LuaValue value = await RunAsync(state, script, token).ConfigureAwait(false);
                        pool.Return(state);
                        Check.Equal((double)(492 + (200 * text.Length)), value.Read<double>(), "length for " + text);
                    }
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            Check.True(pool.Idle <= 8, "the pool keeps at most 8 states, has " + pool.Idle);
        }

        private static async Task PoolResetAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1);
            CompiledScript seed = pool.Compile(Encoding.UTF8.GetBytes("math.randomseed(1) return math.random()"), "user_script", MemoryLimit, _TimeLimit, token);
            CompiledScript draw = pool.Compile(Encoding.UTF8.GetBytes("return math.random()"), "user_script", MemoryLimit, _TimeLimit, token);
            CompiledScript keys = pool.Compile(Encoding.UTF8.GetBytes("KEYS.extra = 1 ARGV[1] = 'changed' return KEYS[1]"), "user_script", MemoryLimit, _TimeLimit, token);
            CompiledScript missing = pool.Compile(Encoding.UTF8.GetBytes("local ok, e = pcall(function() return KEYS end) return e"), "user_script", MemoryLimit, _TimeLimit, token);
            CompiledScript failing = pool.Compile(Encoding.UTF8.GetBytes("local function f(n) if n == 0 then error('deep') end return 1 + f(n - 1) end return f(50)"), "user_script", MemoryLimit, _TimeLimit, token);

            LuaState first = pool.Rent();
            ScriptSandbox.SetArguments(first, List("secret"), List("argument"));
            Check.Equal("secret", (await RunAsync(first, keys, token).ConfigureAwait(false)).ToString(), "the script sees its key");
            pool.Return(first);
            Check.Equal(1, pool.Idle, "the state went back");

            LuaState second = pool.Rent();
            Check.True(Object.ReferenceEquals(first, second), "the state is reused");
            Check.True((await RunAsync(second, missing, token).ConfigureAwait(false)).ToString().Contains("nonexistent global variable 'KEYS'", StringComparison.Ordinal), "KEYS of the script before is gone");
            double seeded = (await RunAsync(second, seed, token).ConfigureAwait(false)).Read<double>();
            double next = (await RunAsync(second, draw, token).ConfigureAwait(false)).Read<double>();
            pool.Return(second);

            LuaState third = pool.Rent();
            Check.Equal(seeded, (await RunAsync(third, seed, token).ConfigureAwait(false)).Read<double>(), "a seed gives the same number again");
            pool.Return(third);
            LuaState fourth = pool.Rent();
            Check.True((await RunAsync(fourth, draw, token).ConfigureAwait(false)).Read<double>() != next, "the seed of the script before is gone");
            await Check.ThrowsAsync<LuaRuntimeException>(() => RunAsync(fourth, failing, token), "an ordinary error").ConfigureAwait(false);
            pool.Return(fourth);
            Check.Equal(1, pool.Idle, "a state is reused after an ordinary error");

            for (int i = 0; i < 20000; i++)
            {
                LuaState state = pool.Rent();
                ScriptSandbox.SetArguments(state, List("k"), List("v"));
                Check.Equal("k", (await RunAsync(state, keys, token).ConfigureAwait(false)).ToString(), "run " + i);
                pool.Return(state);
            }
            LuaState last = pool.Rent();
            last.Budget.Start(MemoryLimit, _TimeLimit, token);
            Check.True(last.Budget.UsedBytes < 256 * 1024, "20,000 runs leave " + last.Budget.UsedBytes + " bytes in the state");
        }

        private static async Task PoolDiscardAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(4);
            CompiledScript endless = pool.Compile(Encoding.UTF8.GetBytes("while true do end"), "user_script", MemoryLimit, _TimeLimit, token);
            Check.Equal(1, pool.Idle, "compiling returns the state");
            LuaState state = pool.Rent();
            state.Budget.Start(MemoryLimit, TimeSpan.FromMilliseconds(50), token);
            await Check.ThrowsAsync<OperationCanceledException>(async () => await state.ExecuteAsync(new LuaClosure(state, endless.Prototype), token).ConfigureAwait(false), "the time limit stops the script").ConfigureAwait(false);
            pool.Return(state);
            Check.Equal(0, pool.Idle, "the state is dropped");
        }

        private static async Task<string> RunProbeAsync(LuaStatePool pool, string source, CancellationToken token)
        {
            CompiledScript script;
            try
            {
                script = pool.Compile(Encoding.UTF8.GetBytes(source), "user_script", MemoryLimit, _TimeLimit, token);
            }
            catch (LuaCompileException e)
            {
                return "-ERR Error compiling script (new function): " + e.Message;
            }

            LuaState state = pool.Rent();
            ScriptSandbox.SetArguments(state, new LuaTable(), new LuaTable());
            try
            {
                LuaTable table = (await RunAsync(state, script, token).ConfigureAwait(false)).Read<LuaTable>();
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

        private static async Task<LuaValue> RunAsync(LuaState state, CompiledScript script, CancellationToken token)
        {
            state.Budget.Start(MemoryLimit, _TimeLimit, token);
            LuaValue[] values = await state.ExecuteAsync(new LuaClosure(state, script.Prototype), token).ConfigureAwait(false);
            return values.Length == 0 ? LuaValue.Nil : values[0];
        }

        private static LuaTable List(params string[] values)
        {
            LuaTable table = new LuaTable();
            for (int i = 0; i < values.Length; i++) table[i + 1] = values[i];
            return table;
        }
    }
}
