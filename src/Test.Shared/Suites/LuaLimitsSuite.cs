namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Reflection;
    using System.Runtime.ExceptionServices;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// Scripts that try to run for ever, use all memory, overflow the stack, or catch the limit that stops them.
    /// A stack overflow or an exhausted heap ends the test process, so it cannot pass unnoticed. Needs no server.
    /// </summary>
    public static class LuaLimitsSuite
    {
        private const string Suite = "LuaLimits";
        private const long MemoryLimit = 64L * 1024 * 1024;
        private static readonly TimeSpan _TimeLimit = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan _Grace = TimeSpan.FromMilliseconds(250);
        private static readonly LuaStatePool _Pool = new LuaStatePool(0, OpenWait);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string line in Encoding.UTF8.GetString(ScriptFixtures.Read("hostile.txt")).Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab < 1 || line[0] == '#') continue;
                string source = Expand(line.Substring(tab + 1));
                cases.Add(new TestCaseDescriptor(Suite, line.Substring(0, tab), "Ends within its limits: " + (source.Length > 80 ? source.Substring(0, 80) + "..." : source), ct => HostileAsync(source, ct)));
            }
            cases.Add(new TestCaseDescriptor(Suite, "NotCatchable", "pcall, xpcall, and coroutines cannot catch a limit", NotCatchableAsync));
            cases.Add(new TestCaseDescriptor(Suite, "Memory", "The counted memory is close to the real memory, whatever holds it", MemoryAsync));
            cases.Add(new TestCaseDescriptor(Suite, "CaughtErrors", "Errors caught inside library functions leave no memory counted", CaughtErrorsAsync));
            cases.Add(new TestCaseDescriptor(Suite, "CompilerMemory", "Huge scripts leave no buffers behind in the compiler", CompilerMemoryAsync));
            cases.Add(new TestCaseDescriptor(Suite, "Constants", "Constants that collide in .NET compile within the limit", ConstantsAsync));
            cases.Add(new TestCaseDescriptor(Suite, "Requested", "Another thread can stop a script", RequestedAsync));
            cases.Add(new TestCaseDescriptor(Suite, "Cancelled", "The cancellation token stops a script", CancelledAsync));
            cases.Add(new TestCaseDescriptor(Suite, "Fuzz", "Random changes to real scripts cause no internal error; LUA_FUZZ_SECONDS makes the run longer", FuzzAsync));
            return new TestSuiteDescriptor(Suite, "Lua interpreter limits", cases);
        }

        private static async Task HostileAsync(string source, CancellationToken token)
        {
            // A busy test machine can delay one run, so a slow one gets a second chance. A real gap is slow every time.
            TimeSpan elapsed = TimeSpan.Zero;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                elapsed = await MeasureAsync(source, token).ConfigureAwait(false);
                if (elapsed <= _TimeLimit + _Grace) return;
            }
            Check.True(false, "ran for " + elapsed.TotalMilliseconds + " ms with a limit of " + _TimeLimit.TotalMilliseconds);
        }

        private static async Task<TimeSpan> MeasureAsync(string source, CancellationToken token)
        {
            GC.Collect();
            LuaState state = _Pool.Rent();
            state.Budget.Start(MemoryLimit, _TimeLimit, token);
            Stopwatch watch = Stopwatch.StartNew();
            Task run = Task.Run(() => RunAsync(state, source, token), token);
            if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15), token)).ConfigureAwait(false) != run) throw new TimeoutException("the script did not stop");
            watch.Stop();
            await run.ConfigureAwait(false);
            Check.True(state.Budget.LiveBytes <= MemoryLimit * 3 / 2, "the script reached " + state.Budget.LiveBytes + " bytes");
            return watch.Elapsed;
        }

        private static async Task RunAsync(LuaState state, string source, CancellationToken token)
        {
            try
            {
                await state.ExecuteAsync(state.LoadCore(source, "@user_script"), token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is LuaRuntimeException or LuaCompileException or OperationCanceledException)
            {
                // Any ordinary end is fine. Other exceptions fail the case.
            }
        }

        private static async Task NotCatchableAsync(CancellationToken token)
        {
            string[] sources = new string[]
            {
                "pcall(function() while true do end end) mark()",
                "xpcall(function() while true do end end, function() mark() end) mark()",
                "coroutine.resume(coroutine.create(function() while true do end end)) mark()",
                "pcall(coroutine.wrap(function() while true do end end)) mark()",
                "pcall(string.gsub, 'a', 'a', function() while true do end end) mark()",
                "pcall(table.sort, {2, 1}, function() while true do end end) mark()",
                "pcall(string.find, ('a'):rep(40), ('a?'):rep(40) .. ('a'):rep(40)) pcall(function() local s = 'x' while true do s = s .. s end end) mark()",
                "pcall(load, function() while true do end end) mark()",
                "pcall(tostring, setmetatable({}, {__tostring = function() while true do end end})) mark()"
            };
            for (int i = 0; i < sources.Length; i++)
            {
                int marks = 0;
                LuaStatePool pool = new LuaStatePool(0, state => state.Environment["mark"] = new LuaFunction("mark", (context, _) =>
                {
                    Interlocked.Increment(ref marks);
                    return new ValueTask<int>(context.Return());
                }));
                LuaState target = pool.Rent();
                target.Budget.Start(MemoryLimit, TimeSpan.FromMilliseconds(100), token);
                await Check.ThrowsAsync<OperationCanceledException>(async () => await target.ExecuteAsync(target.LoadCore(sources[i], "@user_script"), token).ConfigureAwait(false), "stops: " + sources[i]).ConfigureAwait(false);
                Check.Equal(0, marks, "runs nothing after the limit: " + sources[i]);
                Check.True(target.Budget.Reason != LuaAbortReason.None, "the budget says why");
            }
        }

        private static string Expand(string source)
        {
            return Regex.Replace(source, @"\{\{(\d+)\|(.*?)\}\}", m => new StringBuilder().Insert(0, m.Groups[2].Value, Int32.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToString());
        }

        private static async Task MemoryAsync(CancellationToken token)
        {
            const long limit = 256L * 1024 * 1024;
            List<string> failures = new List<string>();
            foreach (string line in Encoding.UTF8.GetString(ScriptFixtures.Read("memory.txt")).Split('\n'))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                string source = line.Substring(line.IndexOf('\t') + 1);
                long real = Int64.MinValue;
                long counted = 0;
                long before = 0;
                LuaStatePool pool = new LuaStatePool(0, opened => opened.Environment["probe"] = new LuaFunction("probe", (context, _) =>
                {
                    real = LiveHeap() - before;
                    context.State.Budget.Measure(0);
                    counted = context.State.Budget.UsedBytes;
                    return new ValueTask<int>(context.Return());
                }));
                LuaState state = pool.Rent();
                state.Budget.Start(limit, TimeSpan.FromSeconds(60), token);
                LiveHeap();
                GC.WaitForPendingFinalizers();
                before = LiveHeap();
                await RunAsync(state, source, token).ConfigureAwait(false);
                GC.KeepAlive(state);
                Check.True(real != Int64.MinValue, "reaches the end: " + line);
                // Native frames can hide up to an eighth of the limit until they are unwound.
                if (real > (counted * 3 / 2) + (limit / 8) + (4 * 1024 * 1024)) failures.Add((real >> 20) + " MB are in use, but " + (counted >> 20) + " MB are counted: " + line);
            }
            Check.True(failures.Count == 0, String.Join(Environment.NewLine, failures));
        }

        // GC.GetTotalMemory reports up to twice the size of many small objects, so ask the collector.
        private static long LiveHeap()
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            GCMemoryInfo info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            return info.HeapSizeBytes - info.FragmentedBytes;
        }

        private static async Task CaughtErrorsAsync(CancellationToken token)
        {
            foreach (string source in new string[]
            {
                "local s=('x'):rep(400000) for i=1,300 do pcall(string.gsub,'aaaab','.',function(c) if c=='b' then error('x') end return s end) end",
                "local s=('x'):rep(400000) for i=1,300 do pcall(string.format,s..'%y',1) end",
                "local s=('x'):rep(400000) for i=1,300 do pcall(table.concat,{s,s,{}}) end",
                "local s=('x'):rep(400000) for i=1,300 do local n=0 pcall(load,function() n=n+1 if n==5 then error('x') end return s end) end"
            })
            {
                LuaState state = _Pool.Rent();
                state.Budget.Start(MemoryLimit, TimeSpan.FromSeconds(60), token);
                await state.ExecuteAsync(state.LoadCore(source, "@user_script"), token).ConfigureAwait(false);
                Check.Equal(LuaAbortReason.None, state.Budget.Reason, source);
            }
        }

        private static Task CompilerMemoryAsync(CancellationToken token)
        {
            LuaStatePool pool = new LuaStatePool(1);
            StringBuilder nested = new StringBuilder();
            for (int i = 0; i < 60; i++) nested.Append("local f").Append(i).Append("=function() return 1 end ");
            StringBuilder table = new StringBuilder("local t={");
            for (int i = 0; i < 100000; i++) table.Append(i).Append(".5,");
            table.Append("} ");
            pool.Compile(Encoding.UTF8.GetBytes(nested.ToString()), "user_script", 1L << 30, TimeSpan.FromSeconds(30), token);
            long before = LiveHeap();
            for (int i = 0; i < 60; i++)
            {
                string source = nested.ToString(0, nested.Length / 60 * i / 2).TrimEnd() + " ";
                int end = source.LastIndexOf("end ", StringComparison.Ordinal);
                source = (end < 0 ? String.Empty : source.Substring(0, end + 4)) + "local g=function() " + table + "end " + nested;
                pool.Compile(Encoding.UTF8.GetBytes(source), "user_script", 1L << 30, TimeSpan.FromSeconds(30), token);
            }
            long kept = LiveHeap() - before;
            Check.True(kept < 16 * 1024 * 1024, (kept >> 20) + " MB stay in use after the scripts are gone");
            return Task.CompletedTask;
        }

        private static Task ConstantsAsync(CancellationToken token)
        {
            StringBuilder source = new StringBuilder("return {");
            for (long i = 0; i < 58000; i++) source.Append(4503599627370496L + (i * 4294967297L)).Append(',');
            source.Append('}');
            new LuaStatePool(0).Compile(Encoding.UTF8.GetBytes(source.ToString()), "user_script", 256L * 1024 * 1024, TimeSpan.FromSeconds(1), token);
            return Task.CompletedTask;
        }

        private static async Task RequestedAsync(CancellationToken token)
        {
            LuaState state = _Pool.Rent();
            state.Budget.Start(MemoryLimit, TimeSpan.FromSeconds(30), token);
            Task run = Task.Run(() => RunAsync(state, "while true do pcall(function() while true do end end) end", token), token);
            await Task.Delay(50, token).ConfigureAwait(false);
            Check.False(run.IsCompleted, "the script is running");
            state.Budget.RequestAbort();
            await run.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            Check.Equal(LuaAbortReason.Requested, state.Budget.Reason, "reason");
        }

        private static async Task CancelledAsync(CancellationToken token)
        {
            using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(token);
            LuaState state = _Pool.Rent();
            state.Budget.Start(MemoryLimit, TimeSpan.FromSeconds(30), source.Token);
            Task run = Task.Run(() => RunAsync(state, "while true do end", source.Token), token);
            await Task.Delay(50, token).ConfigureAwait(false);
            Check.False(run.IsCompleted, "the script is running");
            source.Cancel();
            await run.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            Check.Equal(LuaAbortReason.Requested, state.Budget.Reason, "reason");
        }

        private static async Task FuzzAsync(CancellationToken token)
        {
            int seconds = Int32.TryParse(Environment.GetEnvironmentVariable("LUA_FUZZ_SECONDS"), out int configured) ? configured : 5;
            int seed = Int32.TryParse(Environment.GetEnvironmentVariable("LUA_FUZZ_SEED"), out int fixedSeed) ? fixedSeed : Random.Shared.Next();
            LuaScriptMutator mutator = new LuaScriptMutator(seed);
            LuaStatePool pool = new LuaStatePool(1, OpenWait);
            string current = String.Empty;
            ConcurrentQueue<string> problems = new ConcurrentQueue<string>();
            EventHandler<FirstChanceExceptionEventArgs> watch = (_, e) =>
            {
                // A script can catch any error, so look at each one when it is thrown.
                if (e.Exception is NullReferenceException or IndexOutOfRangeException or InvalidCastException or ArgumentOutOfRangeException or OverflowException or KeyNotFoundException
                    && new StackTrace(e.Exception, false).ToString().Contains("PepperX.Core.Scripting", StringComparison.Ordinal))
                    problems.Enqueue(e.Exception.GetType().Name + " at " + Origin(new StackTrace(e.Exception, true)) + " in: " + current);
            };
            AppDomain.CurrentDomain.FirstChanceException += watch;
            int runs = 0;
            try
            {
                Stopwatch clock = Stopwatch.StartNew();
                while (clock.Elapsed < TimeSpan.FromSeconds(seconds) && problems.Count < 10)
                {
                    current = mutator.Next();
                    LuaState state = pool.Rent();
                    state.Budget.Start(16L * 1024 * 1024, TimeSpan.FromMilliseconds(50), token);
                    ScriptSandbox.SetArguments(state, new LuaTable(), new LuaTable());
                    Task run = Task.Run(() => RunAsync(state, current, token), token);
                    if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10), token)).ConfigureAwait(false) != run) throw new TimeoutException("seed " + seed + ", script did not stop: " + current);
                    await run.ConfigureAwait(false);
                    pool.Return(state);
                    runs++;
                }
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException -= watch;
            }
            Check.True(problems.IsEmpty, "seed " + seed + ", " + runs + " runs:" + Environment.NewLine + String.Join(Environment.NewLine, problems));
            if (seconds > 60) Console.WriteLine("Lua fuzz: " + runs + " scripts, seed " + seed);
        }

        private static string Origin(StackTrace trace)
        {
            foreach (StackFrame frame in trace.GetFrames())
            {
                MethodBase? method = frame.GetMethod();
                if (method?.DeclaringType?.FullName?.StartsWith("PepperX.", StringComparison.Ordinal) == true) return method.DeclaringType.Name + "." + method.Name + ":" + frame.GetFileLineNumber();
            }
            return "?";
        }

        private static void OpenWait(LuaState state)
        {
            state.Environment["wait"] = new LuaFunction("wait", static async (context, _) =>
            {
                await Task.Yield();
                return context.Return(context.ArgumentCount);
            });
        }
    }
}
