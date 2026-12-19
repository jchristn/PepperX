namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Scripting;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// T-MSE: <c>ScriptExecuteAsync</c> in Memory mode (archive/EVAL_SUPPORT_PLAN.md E4), with C# delegates in the interpreter's
    /// place.
    /// </summary>
    public static class MemoryScriptEngineSuite
    {
        private const string Suite = "MemoryScriptEngine";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(90);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-MSE-01", "Session: reply, HasWritten, fixed clock, read-only, and commands that fail", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    IScriptSession? seen = null;
                    ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                    {
                        seen = s;
                        Check.True(ReferenceEquals(s, harness.Store.GetContainer(harness.ContainerId)!.Gate.ScriptHold!.Session), "the gate names the script");
                        Check.False(s.HasWritten, "nothing written yet");
                        DateTime clock = s.Context.NowUtc!.Value;
                        await Run(s, "GET", "k").ConfigureAwait(false);
                        Check.False(s.HasWritten, "a read does not count");
                        await Run(s, "SET", "k", "v", "PX", "50").ConfigureAwait(false);
                        Check.True(s.HasWritten, "a write does");
                        await Task.Delay(120, t).ConfigureAwait(false);
                        Check.Equal("v", EngineHarness.Text(await Run(s, "GET", "k").ConfigureAwait(false)), "time stands still for the script");
                        Check.Equal(clock, s.Context.NowUtc!.Value, "clock");
                        CommandReply wrong = await Run(s, "LPUSH", "k", "x").ConfigureAwait(false);
                        Check.True(wrong.IsError && wrong.AsString()!.StartsWith("WRONGTYPE", StringComparison.Ordinal), "a failed command is an error reply");
                        return CommandReply.Int(7);
                    });
                    request.ScriptId = "abc";
                    ScriptExecutionResult result = await harness.Engine.ScriptExecuteAsync(harness.Context, request, ct).ConfigureAwait(false);
                    Check.Equal(7L, result.Reply.Integer, "reply");
                    Check.True(result.HasWritten, "result says it wrote");
                    Check.Equal("abc", seen!.ScriptId, "id");
                    Check.Equal("(nil)", EngineHarness.Text(await harness.OkAsync("GET", "k").ConfigureAwait(false)), "expired by the real clock afterwards");
                    await Check.ThrowsAsync<InvalidOperationException>(() => Run(seen, "GET", "k"), "use after the end").ConfigureAwait(false);

                    ScriptExecutionRequest readOnly = new ScriptExecutionRequest((s, t) => Run(s, "SET", "k", "v")) { ReadOnly = true };
                    ScriptExecutionResult refused = await harness.Engine.ScriptExecuteAsync(harness.Context, readOnly, ct).ConfigureAwait(false);
                    Check.Equal(RedisErrors.WriteInReadOnlyScript, refused.Reply.AsString(), "write in a read-only script");
                    Check.False(refused.HasWritten, "nothing written");
                    CheckFree(harness.Store);
                }
            }));

            cases.Add(Case("T-MSE-02", "A body that throws keeps its writes and releases the container, also with a command still running", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                    {
                        await Run(s, "SET", "a", "1").ConfigureAwait(false);
                        Task<CommandReply> abandoned = Task.Run(() => Run(s, "SET", "b", "2"), t);
                        throw new InvalidDataException("stop");
                    });
                    for (int i = 0; i < 200; i++)
                        await Check.ThrowsAsync<InvalidDataException>(() => harness.Engine.ScriptExecuteAsync(harness.Context, request, ct), "the body's exception").ConfigureAwait(false);
                    Check.Equal("1", EngineHarness.Text(await harness.OkAsync("GET", "a").ConfigureAwait(false)), "kept");
                    CheckFree(harness.Store);

                    using (CancellationTokenSource canceled = new CancellationTokenSource())
                    {
                        canceled.Cancel();
                        bool ran = false;
                        ScriptExecutionRequest never = new ScriptExecutionRequest((s, t) =>
                        {
                            ran = true;
                            return Task.FromResult(CommandReply.Nil);
                        });
                        await Check.ThrowsAsync<OperationCanceledException>(() => harness.Engine.ScriptExecuteAsync(harness.Context, never, canceled.Token), "canceled").ConfigureAwait(false);
                        Check.False(ran, "a canceled caller runs nothing");
                        CheckFree(harness.Store);
                    }
                }
            }));

            cases.Add(Case("T-MSE-03", "A single-database script that leaves its container is an internal error, even when the body hides it", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    DataTypeContext other = harness.Context.Clone(new DataTypeContainer("other", "other", 1));
                    await harness.RunAsync(other, ct, "SET", "x", "1").ConfigureAwait(false);
                    harness.Context.ContainerResolver = new ListedContainerResolver(new List<DataTypeContainer> { harness.Context.Container, other.Container }, true);
                    List<Func<IScriptSession, Task>> escapes = new List<Func<IScriptSession, Task>>
                    {
                        s => s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "GET", "x" }), other),
                        s => s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "SET", "x", "2" }), other),
                        s => Run(s, "FLUSHALL"),
                        s => Run(s, "COPY", "k", "x", "DB", "1", "REPLACE"),
                        s => Run(s, "MOVE", "k", "1")
                    };
                    await harness.OkAsync("SET", "k", "v").ConfigureAwait(false);
                    foreach (Func<IScriptSession, Task> escape in escapes)
                    {
                        ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                        {
                            try
                            {
                                await escape(s).ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                                // A script's pcall.
                            }

                            return CommandReply.Nil;
                        });
                        await Check.ThrowsAsync<ScriptIsolationException>(() => harness.Engine.ScriptExecuteAsync(harness.Context, request, ct), "left its container").ConfigureAwait(false);
                    }

                    Check.Equal("1", EngineHarness.Text(await harness.RunAsync(other, ct, "GET", "x").ConfigureAwait(false)), "the other container is untouched");
                    CheckFree(harness.Store);
                }
            }));

            cases.Add(Case("T-MSE-04", "BUSY: commands, EXEC, and scripts that wait too long for a script; other containers go on", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    harness.Store.BusyReplyThresholdMs = 100;
                    DataTypeContext other = harness.Context.Clone(new DataTypeContainer("other", "other", 1));
                    TaskCompletionSource<bool> inside = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource<bool> finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ScriptExecutionRequest slow = new ScriptExecutionRequest(async (s, t) =>
                    {
                        inside.TrySetResult(true);
                        await finish.Task.ConfigureAwait(false);
                        return CommandReply.Nil;
                    });
                    Task<ScriptExecutionResult> running = harness.Engine.ScriptExecuteAsync(harness.Context, slow, ct);
                    await inside.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    foreach (string[] args in new string[][] { new string[] { "GET", "k" }, new string[] { "SET", "k", "v" }, new string[] { "INCR", "k" }, new string[] { "MGET", "a", "b" }, new string[] { "MSET", "a", "1", "b", "2" }, new string[] { "DBSIZE" }, new string[] { "FLUSHDB" } })
                        Check.Equal(RedisErrors.ScriptBusy, EngineHarness.Text(await harness.RunAsync(harness.Context, ct, args).ConfigureAwait(false)), args[0]);
                    DataTypeTransactionRequest batch = Batch(harness.Context, new string[] { "SET", "k", "v" });
                    await Check.ThrowsAsync<ScriptBusyException>(() => harness.Engine.TransactionExecuteAsync(harness.Context, batch, ct), "EXEC").ConfigureAwait(false);
                    await Check.ThrowsAsync<ScriptBusyException>(() => harness.Engine.ScriptExecuteAsync(harness.Context, slow, ct), "script").ConfigureAwait(false);
                    ScriptExecutionRequest all = new ScriptExecutionRequest((s, t) => Task.FromResult(CommandReply.Nil)) { ReachesOtherDatabases = true };
                    await Check.ThrowsAsync<ScriptBusyException>(() => harness.Engine.ScriptExecuteAsync(other, all, ct), "multi-database script").ConfigureAwait(false);
                    Check.Equal("OK", EngineHarness.Text(await harness.RunAsync(other, ct, "SET", "k", "v").ConfigureAwait(false)), "another container");

                    finish.SetResult(true);
                    await running.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal("(nil)", EngineHarness.Text(await harness.OkAsync("GET", "k").ConfigureAwait(false)), "no BUSY command ran");
                    CheckFree(harness.Store);
                }
            }));

            cases.Add(Case("T-MSE-05", "Scripts that hold the container and scripts that hold their keys raced against RESP, EXEC, objects, expiry, and eviction: exact counts", async ct =>
            {
                using (ServiceStack stack = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
                {
                    MemoryStore store = stack.MemoryStore!;
                    store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = MemoryTestHelper.SixteenMiB, EvictionPolicy = "volatile-lru" });
                    MemoryDataTypeEngine engine = (MemoryDataTypeEngine)stack.DataTypes!;
                    MemoryContainer container = store.CreateContainer(new Container { Name = DbTest.NewContainerName() });
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(container.Id, container.GetName(), null));
                    string[] counters = new string[] { "c0", "c1", "c2", "c3" };
                    foreach (string counter in counters) await ExecuteAsync(engine, context, ct, "SET", counter, "0").ConfigureAwait(false);

                    const int scripts = 4;
                    const int perScript = 1500;
                    long until = 0;
                    List<Task> tasks = new List<Task>();
                    for (int w = 0; w < scripts; w++)
                    {
                        int seed = w;
                        tasks.Add(Task.Run(async () =>
                        {
                            Random random = new Random(seed);
                            for (int i = 0; i < perScript; i++)
                            {
                                string first = counters[random.Next(counters.Length)];
                                string second = counters[(i + seed) % counters.Length];
                                ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                                {
                                    await IncrementAsync(s, s.Context, first).ConfigureAwait(false);
                                    await IncrementAsync(s, s.Context, second).ConfigureAwait(false);
                                    return CommandReply.Nil;
                                });
                                // Half of them hold the container, the others only their keys, in any order.
                                request.Keys = new DataTypeLockKey[] { new DataTypeLockKey(container.Id, first), new DataTypeLockKey(container.Id, second) };
                                request.TouchesOnlyKeys = seed % 2 == 0;
                                await engine.ScriptExecuteAsync(context, request, ct).ConfigureAwait(false);
                            }
                        }, ct));
                    }

                    for (int w = 0; w < 2; w++)
                    {
                        int seed = w;
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < 3000; i++) await ExecuteAsync(engine, context, ct, "INCR", counters[(i + seed) % counters.Length]).ConfigureAwait(false);
                        }, ct));
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < 1500; i++)
                            {
                                DataTypeTransactionRequest batch = Batch(context, new string[] { "INCR", counters[(i + seed) % counters.Length] }, i % 10 == 0 ? new string[] { "DBSIZE" } : new string[] { "INCR", counters[i % counters.Length] });
                                await engine.TransactionExecuteAsync(context, batch, ct).ConfigureAwait(false);
                            }
                        }, ct));
                    }

                    Task counted = Task.WhenAll(tasks);
                    Task churn = Task.Run(async () =>
                    {
                        byte[] filler = new byte[20000];
                        for (int i = 0; !counted.IsCompleted; i++)
                        {
                            Interlocked.Increment(ref until);
                            string key = "fill" + (i % 3000).ToString(CultureInfo.InvariantCulture);
                            try
                            {
                                using (MemoryStream payload = new MemoryStream(filler))
                                    await stack.Writes.WriteAsync(container.GetName(), key, payload, "text/plain", null, null, null, false, ct, expiry: ObjectExpiry.At(DateTime.UtcNow.AddMilliseconds(i % 5 == 0 ? 5 : 300000))).ConfigureAwait(false);
                            }
                            catch (ArgumentException) when (i % 5 == 0)
                            {
                                // A busy machine took longer than the 5 ms before the write looked at the expiry.
                            }
                            if (i % 50 == 0)
                            {
                                using (MemoryActiveExpiry expiry = new MemoryActiveExpiry(store)) expiry.RunPass();
                            }
                        }
                    }, ct);
                    await counted.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    await churn.WaitAsync(_Wait, ct).ConfigureAwait(false);

                    long total = 0;
                    foreach (string counter in counters) total += Int64.Parse(EngineHarness.Text(await ExecuteAsync(engine, context, ct, "GET", counter).ConfigureAwait(false)), CultureInfo.InvariantCulture);
                    long expected = (2L * scripts * perScript) + (2 * 3000) + (2 * (1500 + 1350));
                    Check.Equal(expected, total, "every increment counted, beside " + until + " object writes and " + store.Statistics.EvictedKeys + " evictions");
                    Check.True(store.Statistics.EvictedKeys > 0, "the run evicted");
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "back under the limit");
                    CheckFree(store);
                }
            }));

            cases.Add(Case("T-MSE-06", "Long mixed run over databases: multi-database scripts both ways, EXEC, MOVE, FLUSHALL, containers created and deleted; exact sums, no hang", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(64L * 1024 * 1024, "noeviction")))
                {
                    MemoryDataTypeEngine engine = harness.Engine;
                    List<DataTypeContainer> databases = new List<DataTypeContainer>();
                    for (int i = 0; i < 3; i++) databases.Add(new DataTypeContainer("db" + i, "db" + i, i));
                    DataTypeContainer scratch = new DataTypeContainer("a-scratch", "a-scratch", null);
                    List<DataTypeContext> contexts = new List<DataTypeContext>();
                    foreach (DataTypeContainer database in databases)
                    {
                        DataTypeContext context = new DataTypeContext(database) { ContainerResolver = new ListedContainerResolver(databases, true) };
                        contexts.Add(context);
                        await ExecuteAsync(engine, context, ct, "SET", "bank", "1000000").ConfigureAwait(false);
                    }

                    DataTypeContext flush = new DataTypeContext(scratch) { ContainerResolver = new ListedContainerResolver(new List<DataTypeContainer> { scratch }, true) };
                    long until = Stopwatch.GetTimestamp() + (15 * Stopwatch.Frequency);
                    long scripts = 0;
                    long singles = 0;
                    long others = 0;
                    List<Task> tasks = new List<Task>();
                    for (int w = 0; w < 4; w++)
                    {
                        int seed = w;
                        tasks.Add(Task.Run(async () =>
                        {
                            Random random = new Random(seed);
                            while (Stopwatch.GetTimestamp() < until)
                            {
                                int from = seed % 2 == 0 ? random.Next(0, 2) : random.Next(1, 3);
                                int to = seed % 2 == 0 ? from + 1 : from - 1;
                                ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                                {
                                    await AddAsync(s, contexts[from], "bank", -5).ConfigureAwait(false);
                                    if (random.Next(10) == 0) await Task.Delay(1, t).ConfigureAwait(false);
                                    await AddAsync(s, contexts[to], "bank", 5).ConfigureAwait(false);
                                    return CommandReply.Nil;
                                }) { ReachesOtherDatabases = true };
                                await engine.ScriptExecuteAsync(contexts[from], request, ct).ConfigureAwait(false);
                                Interlocked.Increment(ref scripts);
                            }
                        }, ct));
                    }

                    for (int w = 0; w < 3; w++)
                    {
                        DataTypeContext own = contexts[w];
                        DataTypeContext next = contexts[(w + 1) % 3];
                        tasks.Add(Task.Run(async () =>
                        {
                            while (Stopwatch.GetTimestamp() < until)
                            {
                                ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                                {
                                    await IncrementAsync(s, s.Context, "bank").ConfigureAwait(false);
                                    return CommandReply.Nil;
                                })
                                {
                                    Keys = new DataTypeLockKey[] { new DataTypeLockKey(own.Container.Id, "bank") },
                                    TouchesOnlyKeys = Interlocked.Read(ref singles) % 2 == 0
                                };
                                await engine.ScriptExecuteAsync(own, request, ct).ConfigureAwait(false);
                                Interlocked.Increment(ref singles);
                            }
                        }, ct));
                        tasks.Add(Task.Run(async () =>
                        {
                            while (Stopwatch.GetTimestamp() < until)
                            {
                                DataTypeTransactionRequest batch = Batch(own, new string[] { "DECRBY", "bank", "3" });
                                batch.Entries.Add(new DataTypeTransactionEntry(next, DataTypeCommandParser.Parse(new string[] { "INCRBY", "bank", "3" })));
                                await engine.TransactionExecuteAsync(own, batch, ct).ConfigureAwait(false);
                                await ExecuteAsync(engine, own, ct, "SET", "mover", "1").ConfigureAwait(false);
                                await ExecuteAsync(engine, own, ct, "MOVE", "mover", next.Container.DatabaseIndex!.Value.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                                Interlocked.Increment(ref others);
                            }
                        }, ct));
                    }

                    tasks.Add(Task.Run(async () =>
                    {
                        while (Stopwatch.GetTimestamp() < until)
                        {
                            await ExecuteAsync(engine, flush, ct, "SET", "x", "1").ConfigureAwait(false);
                            await ExecuteAsync(engine, flush, ct, "FLUSHALL").ConfigureAwait(false);
                            await harness.Store.DeleteContainerAsync(scratch.Id, ct).ConfigureAwait(false);
                            Interlocked.Increment(ref others);
                        }
                    }, ct));
                    for (int w = 0; w < 2; w++)
                    {
                        int seed = w;
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; Stopwatch.GetTimestamp() < until; i++)
                            {
                                // Names before and after the databases, so a script meets new gates on both sides of those it holds.
                                string name = (i % 2 == 0 ? "aa" : "zz") + seed + "-" + (i % 7);
                                DataTypeContext context = new DataTypeContext(new DataTypeContainer(name, name, null));
                                await ExecuteAsync(engine, context, ct, "INCR", "n").ConfigureAwait(false);
                                if (i % 3 == 0) await harness.Store.DeleteContainerAsync(name, ct).ConfigureAwait(false);
                                Interlocked.Increment(ref others);
                            }
                        }, ct));
                    }

                    await Task.WhenAll(tasks).WaitAsync(_Wait, ct).ConfigureAwait(false);
                    long total = 0;
                    foreach (DataTypeContext context in contexts) total += Int64.Parse(EngineHarness.Text(await ExecuteAsync(engine, context, ct, "GET", "bank").ConfigureAwait(false)), CultureInfo.InvariantCulture);
                    Check.Equal(3000000 + singles, total, "the sum over databases after " + scripts + " multi-database scripts, " + singles + " single, " + others + " other operations");
                    Check.True(scripts > 100 && singles > 100 && others > 100, "every side made progress: " + scripts + ", " + singles + ", " + others);
                    CheckFree(harness.Store);
                }
            }));

            cases.Add(Case("T-MSE-07", "A container created during a multi-database script: creation does not wait, use does, the script can use it", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    DataTypeContext fresh = harness.Context.Clone(new DataTypeContainer("0-new", "0-new", 5));
                    TaskCompletionSource<bool> inside = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource<bool> go = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                    {
                        inside.SetResult(true);
                        await go.Task.ConfigureAwait(false);
                        CommandReply before = await s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "GET", "k" }), fresh, t).ConfigureAwait(false);
                        await s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "SET", "k", "script" }), fresh, t).ConfigureAwait(false);
                        return before;
                    }) { ReachesOtherDatabases = true };
                    Task<ScriptExecutionResult> script = harness.Engine.ScriptExecuteAsync(harness.Context, request, ct);
                    await inside.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    MemoryContainer created = harness.Store.CreateContainer(new Container { Id = "0-new", Name = "0-new", RespDatabaseIndex = 5 });
                    Check.True(created.Gate.WriterHeld && created.Gate.ScriptHold != null, "born held by the script");
                    Task<CommandReply> append = harness.RunAsync(fresh, ct, "APPEND", "k", "+resp");
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    Check.False(append.IsCompleted, "using it waits");
                    go.SetResult(true);
                    Check.True((await script.WaitAsync(_Wait, ct).ConfigureAwait(false)).Reply.IsNull, "the script saw no other write");
                    await append.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal("script+resp", EngineHarness.Text(await harness.RunAsync(fresh, ct, "GET", "k").ConfigureAwait(false)), "in order");
                    Check.False(harness.Store.CreateContainer(new Container { Id = "1-new", Name = "1-new" }).Gate.WriterActive, "later containers are born free");

                    harness.Context.ContainerResolver = new ListedContainerResolver(new List<DataTypeContainer> { harness.Context.Container, fresh.Container }, true);
                    await harness.OkAsync("SET", "own", "1").ConfigureAwait(false);
                    ScriptExecutionRequest flush = new ScriptExecutionRequest(async (s, t) =>
                    {
                        Check.Equal("1", EngineHarness.Text(await Run(s, "COPY", "own", "copied", "DB", "1").ConfigureAwait(false)), "COPY to another database");
                        Check.Equal("1", EngineHarness.Text(await s.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "GET", "copied" }), fresh, t).ConfigureAwait(false)), "copied");
                        return await Run(s, "FLUSHALL").ConfigureAwait(false);
                    }) { ReachesOtherDatabases = true };
                    await harness.Engine.ScriptExecuteAsync(harness.Context, flush, ct).ConfigureAwait(false);
                    Check.Equal("(nil)", EngineHarness.Text(await harness.RunAsync(fresh, ct, "GET", "k").ConfigureAwait(false)), "FLUSHALL emptied every database");
                    CheckFree(harness.Store);
                }
            }));

            cases.Add(Case("T-MSE-08", "Memory pressure: the first write over the limit is refused, a script that has written may finish over it, and eviction follows", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    MemoryStore store = harness.Store;
                    string mib = new string('x', 1024 * 1024);
                    ScriptExecutionRequest grow = new ScriptExecutionRequest(async (s, t) =>
                    {
                        for (int i = 0; i < 20; i++)
                        {
                            CommandReply reply = await Run(s, "SET", "g" + i, mib).ConfigureAwait(false);
                            if (reply.IsError) return reply;
                        }

                        return CommandReply.Ok;
                    });
                    Check.Equal("OK", EngineHarness.Text((await harness.Engine.ScriptExecuteAsync(harness.Context, grow, ct).ConfigureAwait(false)).Reply), "started under the limit");
                    Check.True(store.Accountant.UsedBytes > store.MaxMemoryBytes, "over the limit");

                    ScriptExecutionResult refused = await harness.Engine.ScriptExecuteAsync(harness.Context, grow, ct).ConfigureAwait(false);
                    Check.Equal(RedisErrors.OutOfMemory, refused.Reply.AsString(), "first write over the limit");
                    Check.False(refused.HasWritten, "a refused write is none");
                    ScriptExecutionRequest allowed = new ScriptExecutionRequest((s, t) => Run(s, "SET", "a", "1")) { AllowOom = true };
                    Check.Equal("OK", EngineHarness.Text((await harness.Engine.ScriptExecuteAsync(harness.Context, allowed, ct).ConfigureAwait(false)).Reply), "allow-oom");
                    ScriptExecutionRequest deleteFirst = new ScriptExecutionRequest(async (s, t) =>
                    {
                        await Run(s, "DEL", "a").ConfigureAwait(false);
                        return await Run(s, "SET", "a", "2").ConfigureAwait(false);
                    });
                    Check.Equal("OK", EngineHarness.Text((await harness.Engine.ScriptExecuteAsync(harness.Context, deleteFirst, ct).ConfigureAwait(false)).Reply), "after another write, as in Redis");
                    await Check.ThrowsAsync<InsufficientStorageException>(() => harness.RunAsync("SET", "b", "1"), "an ordinary write is still refused").ConfigureAwait(false);

                    store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = MemoryTestHelper.SixteenMiB, EvictionPolicy = "allkeys-lru" });
                    await store.Evictor.StartBackground().WaitAsync(_Wait, ct).ConfigureAwait(false);
                    long peak = 0;
                    ScriptExecutionRequest over = new ScriptExecutionRequest(async (s, t) =>
                    {
                        for (int i = 0; i < 20; i++) await Run(s, "SET", "h" + i, mib).ConfigureAwait(false);
                        peak = store.Accountant.UsedBytes;
                        for (int i = 0; i < 20; i++) Check.False((await Run(s, "GET", "h" + i).ConfigureAwait(false)).IsNull, "nothing the script wrote is evicted under it");
                        return CommandReply.Ok;
                    });
                    await harness.Engine.ScriptExecuteAsync(harness.Context, over, ct).ConfigureAwait(false);
                    Check.True(peak > store.MaxMemoryBytes, "over the limit while it ran");
                    await store.Evictor.BackgroundTask.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "evicted afterwards");
                    CheckFree(store);
                }
            }));

            cases.Add(Case("T-MSE-09", "Eviction and expiry pass over a container a script holds; EXEC and SORT evict in the container they hold", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru")))
                {
                    MemoryStore store = harness.Store;
                    string mib = new string('x', 1024 * 1024);
                    for (int i = 0; i < 12; i++) await harness.OkAsync("SET", "k" + i, mib).ConfigureAwait(false);
                    await harness.OkAsync("SET", "due", "1", "PX", "20").ConfigureAwait(false);
                    DataTypeContext other = harness.Context.Clone(new DataTypeContainer("other", "other", 1));
                    MemoryContainer container = store.GetContainer(harness.ContainerId)!;
                    ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                    {
                        int before = container.EntryCount;
                        await Task.Delay(40, t).ConfigureAwait(false);
                        for (int i = 0; i < 10; i++) Check.False((await harness.RunAsync(other, t, "SET", "o" + i, mib).ConfigureAwait(false)).IsError, "a write elsewhere evicts elsewhere");
                        using (MemoryActiveExpiry expiry = new MemoryActiveExpiry(store)) Check.True(expiry.RunPass().Skipped > 0, "expiry skips the key");
                        Check.Equal(before, container.EntryCount, "nothing removed under the script");
                        return CommandReply.Nil;
                    });
                    await Detached(() => harness.Engine.ScriptExecuteAsync(harness.Context, request, ct)).ConfigureAwait(false);

                    await store.DeleteContainerAsync("other", ct).ConfigureAwait(false);
                    for (int i = 0; i < 16; i++) await harness.OkAsync("SET", "k" + i, mib).ConfigureAwait(false);
                    DataTypeTransactionRequest batch = Batch(harness.Context, new string[] { "DBSIZE" }, new string[] { "SET", "e0", mib }, new string[] { "SET", "e1", mib });
                    DataTypeTransactionResult result = await harness.Engine.TransactionExecuteAsync(harness.Context, batch, ct).ConfigureAwait(false);
                    foreach (CommandReply reply in result.Replies) Check.False(reply.IsError, "EXEC evicts in the container it holds: " + EngineHarness.Text(reply));
                    await harness.OkAsync("RPUSH", "ids", "1", "2", "3").ConfigureAwait(false);
                    for (int i = 0; i < 16; i++) await harness.OkAsync("SET", "k" + i, mib).ConfigureAwait(false);
                    await harness.OkAsync("RPUSH", "ids", "1", "2", "3").ConfigureAwait(false);
                    foreach (int i in new int[] { 1, 2, 3 }) await harness.OkAsync("SET", "w" + i, mib).ConfigureAwait(false);
                    CommandReply sorted = await harness.RunAsync("SORT", "ids", "BY", "nosort", "GET", "w*", "STORE", "sorted").ConfigureAwait(false);
                    Check.False(sorted.IsError, "SORT STORE evicts in the container it holds: " + EngineHarness.Text(sorted));
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "under the limit");
                    CheckFree(store);
                }
            }));

            cases.Add(Case("T-MSE-10", "A script inside EXEC runs when the batch holds the container, and is refused otherwise; scripts do not nest", async ct =>
            {
                using (EngineHarness harness = new EngineHarness(MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction")))
                {
                    await harness.OkAsync("SET", "n", "1").ConfigureAwait(false);
                    ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                    {
                        await IncrementAsync(s, s.Context, "n").ConfigureAwait(false);
                        return CommandReply.Nil;
                    });
                    MemoryDataTypeEngine holds = harness.Engine.CreateTransactionView(new MemoryWriteScope(new string[] { harness.ContainerId }, false, false));
                    MemoryDataTypeEngine lacks = harness.Engine.CreateTransactionView(new MemoryWriteScope(Array.Empty<string>(), false, false));
                    MemoryDataTypeEngine script = harness.Engine.CreateTransactionView(new MemoryWriteScope(new string[] { harness.ContainerId }, true, false));
                    await holds.ScriptExecuteAsync(harness.Context, request, ct).ConfigureAwait(false);
                    Check.Equal("2", EngineHarness.Text(await harness.OkAsync("GET", "n").ConfigureAwait(false)), "ran");
                    await Check.ThrowsAsync<InvalidOperationException>(() => lacks.ScriptExecuteAsync(harness.Context, request, ct), "no gate").ConfigureAwait(false);
                    await Check.ThrowsAsync<InvalidOperationException>(() => script.ScriptExecuteAsync(harness.Context, request, ct), "nested").ConfigureAwait(false);
                }
            }));

            cases.Add(Case("T-MSE-11", "A blocked BLPOP is served only after the script that pushed ends, and waits out a script past the busy threshold", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, null, ct).ConfigureAwait(false))
                using (StackExchange.Redis.ConnectionMultiplexer blocked = await MemoryProtocolCases.RedisAsync(server).ConfigureAwait(false))
                {
                    MemoryStore store = server.Server.MemoryStore!;
                    StackExchange.Redis.IDatabase client = blocked.GetDatabase(0);
                    await client.StringSetAsync("warm", "1").ConfigureAwait(false);
                    store.BusyReplyThresholdMs = 100;
                    MemoryContainer container = store.GetContainers().Find(c => c.TryGetEntry("warm", out MemoryEntry _))!;
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(container.Id, container.GetName(), 0));
                    Task<StackExchange.Redis.RedisResult> pop = client.ExecuteAsync("BLPOP", "q", "4");
                    await Task.Delay(300, ct).ConfigureAwait(false);
                    bool early = false;
                    ScriptExecutionRequest request = new ScriptExecutionRequest(async (s, t) =>
                    {
                        await Run(s, "RPUSH", "q", "taken back").ConfigureAwait(false);
                        await Task.Delay(700, t).ConfigureAwait(false);
                        early = pop.IsCompleted;
                        await Run(s, "LPOP", "q").ConfigureAwait(false);
                        return await Run(s, "RPUSH", "q", "final").ConfigureAwait(false);
                    });
                    await ((MemoryDataTypeEngine)server.Server.DataTypes!).ScriptExecuteAsync(context, request, ct).ConfigureAwait(false);
                    StackExchange.Redis.RedisResult popped = await pop.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.False(early, "not served while the script ran");
                    Check.Equal("final", (string?)((StackExchange.Redis.RedisResult[])popped!)[1], "the value the script left");
                }
            }));

            return new TestSuiteDescriptor(Suite, "Memory mode script execution (T-MSE)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        /// <summary>
        /// Run a command as a script's pcall does: its error is a reply.
        /// </summary>
        private static async Task<CommandReply> Run(IScriptSession session, params string[] args)
        {
            try
            {
                return await session.ExecuteAsync(DataTypeCommandParser.Parse(args)).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
        }

        private static async Task<CommandReply> ExecuteAsync(MemoryDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            CommandReply reply = await DataTypeCommandParser.Parse(args).ExecuteAsync(engine, context, token).ConfigureAwait(false);
            Check.False(reply.IsError, args[0] + ": " + EngineHarness.Text(reply));
            return reply;
        }

        private static Task IncrementAsync(IScriptSession session, DataTypeContext context, string key)
        {
            return AddAsync(session, context, key, 1);
        }

        /// <summary>
        /// A read-modify-write that loses updates unless the script is alone, resuming on another thread in the middle.
        /// </summary>
        private static async Task AddAsync(IScriptSession session, DataTypeContext context, string key, long amount)
        {
            CommandReply current = await session.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "GET", key }), context).ConfigureAwait(false);
            long value = Int64.Parse(EngineHarness.Text(current), CultureInfo.InvariantCulture) + amount;
            await Task.Yield();
            CommandReply set = await session.ExecuteAsync(DataTypeCommandParser.Parse(new string[] { "SET", key, value.ToString(CultureInfo.InvariantCulture) }), context).ConfigureAwait(false);
            Check.False(set.IsError, "SET in a script: " + EngineHarness.Text(set));
        }

        private static DataTypeTransactionRequest Batch(DataTypeContext context, params string[][] commands)
        {
            DataTypeTransactionRequest request = new DataTypeTransactionRequest();
            foreach (string[] command in commands) request.Entries.Add(new DataTypeTransactionEntry(context, DataTypeCommandParser.Parse(command)));
            return request;
        }

        private static Task<ScriptExecutionResult> Detached(Func<Task<ScriptExecutionResult>> run)
        {
            return Task.Run(run);
        }

        private static void CheckFree(MemoryStore store)
        {
            foreach (MemoryContainer container in store.GetContainers())
            {
                Check.Equal(0, container.Gate.ReaderCount, "no reader left in " + container.GetName());
                Check.False(container.Gate.WriterActive, "no writer left in " + container.GetName());
                Check.True(container.Gate.ScriptHold == null, "no script left in " + container.GetName());
            }

            Check.False(store.AllContainersGate.WriterActive, "no multi-database script left");
        }

        #endregion
    }
}
