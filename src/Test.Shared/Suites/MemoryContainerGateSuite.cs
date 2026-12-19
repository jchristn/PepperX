namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// T-MCG: the container gate of Memory mode (archive/EVAL_SUPPORT_PLAN.md E4): exclusion, waits that give up, and the
    /// debug check against entering twice.
    /// </summary>
    public static class MemoryContainerGateSuite
    {
        private const string Suite = "MemoryContainerGate";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-MCG-01", "A wait for a script gives up after the threshold and leaves nothing in the queue", async ct =>
            {
                MemoryContainerGate gate = new MemoryContainerGate();
                TimeSpan busy = TimeSpan.FromMilliseconds(60);
                await gate.EnterWriteAsync(ct).ConfigureAwait(false);
                gate.SetScriptHold(new MemoryScriptHold(Session()));
                long start = Stopwatch.GetTimestamp();
                List<Task<bool>> waits = new List<Task<bool>>();
                for (int i = 0; i < 20; i++)
                {
                    waits.Add(gate.EnterReadAsync(busy, ct).AsTask());
                    waits.Add(gate.EnterWriteAsync(busy, ct));
                }

                foreach (bool entered in await Task.WhenAll(waits).WaitAsync(_Wait, ct).ConfigureAwait(false)) Check.False(entered, "gave up");
                Check.True(Stopwatch.GetElapsedTime(start) >= busy, "not before the threshold");
                Check.Equal(0, gate.ReaderCount, "no reader inside");
                gate.ExitWrite();
                Check.False(gate.WriterActive, "no writer left waiting");
                Check.True(gate.ScriptHold == null, "the hold ends with the write side");
                Check.True(gate.TryEnterWrite(), "the gate is free");
                gate.ExitWrite();
            }));

            cases.Add(Case("T-MCG-02", "A wait for anything but a script does not give up; a script that came later is timed from its own start", async ct =>
            {
                MemoryContainerGate gate = new MemoryContainerGate();
                TimeSpan busy = TimeSpan.FromMilliseconds(100);
                await gate.EnterWriteAsync(ct).ConfigureAwait(false);
                Task<bool> read = gate.EnterReadAsync(busy, ct).AsTask();
                await Task.Delay(300, ct).ConfigureAwait(false);
                Check.False(read.IsCompleted, "still waiting for a holder that is no script");
                gate.ExitWrite();
                Check.True(await read.WaitAsync(_Wait, ct).ConfigureAwait(false), "inside");
                gate.ExitRead();

                await gate.EnterWriteAsync(ct).ConfigureAwait(false);
                Task<bool> second = gate.EnterWriteAsync(busy, ct);
                await Task.Delay(300, ct).ConfigureAwait(false);
                gate.SetScriptHold(new MemoryScriptHold(Session()));
                await Task.Delay(20, ct).ConfigureAwait(false);
                gate.ExitWrite();
                Check.True(await second.WaitAsync(_Wait, ct).ConfigureAwait(false), "the script held the gate only briefly");
                gate.ExitWrite();
            }));

            cases.Add(Case("T-MCG-03", "Eviction enters ahead of a waiting writer, never past one that holds the gate", async ct =>
            {
                MemoryContainerGate gate = new MemoryContainerGate();
                Check.True(gate.TryEnterRead(), "reader");
                Task writer = gate.EnterWriteAsync(ct);
                Check.False(gate.TryEnterRead(), "a waiting writer holds new readers back");
                Check.True(gate.TryEnterReadAheadOfWriters(), "except eviction");
                gate.ExitRead();
                Check.False(writer.IsCompleted, "the first reader is inside");
                gate.ExitRead();
                await writer.WaitAsync(_Wait, ct).ConfigureAwait(false);
                Check.False(gate.TryEnterReadAheadOfWriters(), "a writer holds the gate");
                gate.ExitWrite();
                Check.Equal(0, gate.ReaderCount, "free");
            }));

            cases.Add(Case("T-MCG-04", "Readers, writers, cancellation, busy timeouts, and eviction entries mixed: exclusive, no hang, nothing left", async ct =>
            {
                MemoryContainerGate gate = new MemoryContainerGate();
                int readers = 0;
                int writers = 0;
                int violations = 0;
                long entered = 0;
                long gaveUp = 0;
                long canceled = 0;
                long until = Stopwatch.GetTimestamp() + (5 * Stopwatch.Frequency);
                List<Task> tasks = new List<Task>();
                for (int w = 0; w < 24; w++)
                {
                    Random random = new Random(1000 + w);
                    tasks.Add(Task.Run(async () =>
                    {
                        while (Stopwatch.GetTimestamp() < until)
                        {
                            bool write = random.Next(4) == 0;
                            TimeSpan busy = random.Next(2) == 0 ? TimeSpan.FromMilliseconds(1) : TimeSpan.Zero;
                            using (CancellationTokenSource source = new CancellationTokenSource())
                            {
                                if (random.Next(3) == 0) source.CancelAfter(random.Next(3));
                                bool inside;
                                try
                                {
                                    int kind = random.Next(8);
                                    if (!write && kind == 0) inside = gate.TryEnterReadAheadOfWriters();
                                    else if (!write && kind == 1) inside = gate.TryEnterRead();
                                    else inside = write ? await gate.EnterWriteAsync(busy, source.Token).ConfigureAwait(false) : await gate.EnterReadAsync(busy, source.Token).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException)
                                {
                                    Interlocked.Increment(ref canceled);
                                    continue;
                                }

                                if (!inside)
                                {
                                    Interlocked.Increment(ref gaveUp);
                                    continue;
                                }

                                Interlocked.Increment(ref entered);
                                if (write)
                                {
                                    if (random.Next(2) == 0) gate.SetScriptHold(new MemoryScriptHold(Session()));
                                    if (Interlocked.Increment(ref writers) != 1 || Volatile.Read(ref readers) != 0) Interlocked.Increment(ref violations);
                                    if (random.Next(20) == 0) await Task.Delay(3).ConfigureAwait(false);
                                    else await Task.Yield();
                                    if (Volatile.Read(ref writers) != 1 || Volatile.Read(ref readers) != 0) Interlocked.Increment(ref violations);
                                    Interlocked.Decrement(ref writers);
                                    gate.ExitWrite();
                                }
                                else
                                {
                                    Interlocked.Increment(ref readers);
                                    if (Volatile.Read(ref writers) != 0) Interlocked.Increment(ref violations);
                                    if (random.Next(4) == 0) await Task.Yield();
                                    if (Volatile.Read(ref writers) != 0) Interlocked.Increment(ref violations);
                                    Interlocked.Decrement(ref readers);
                                    gate.ExitRead();
                                }
                            }
                        }
                    }, ct));
                }

                await Task.WhenAll(tasks).WaitAsync(_Wait, ct).ConfigureAwait(false);
                Check.Equal(0, violations, "a writer is alone (" + entered + " entries, " + gaveUp + " gave up, " + canceled + " canceled)");
                Check.True(gaveUp > 0 && canceled > 0, "the run gave up and canceled waits");
                Check.Equal(0, gate.ReaderCount, "no reader left");
                Check.True(gate.TryEnterWrite(), "nobody left inside or waiting");
            }));

#if DEBUG
            cases.Add(Case("T-MCG-05", "Debug builds refuse to enter a gate the caller already holds, on any thread", async ct =>
            {
                MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction");
                MemoryContainer container = MemoryTestHelper.NewContainer(store);
                using (MemoryKeyLock held = await store.LockKeyAsync(container, "a", ct).ConfigureAwait(false))
                {
                    await Task.Yield();
                    await Check.ThrowsAsync<InvalidOperationException>(() => store.GetLiveEntryAsync(container, "b", ct), "entering again").ConfigureAwait(false);
                    using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store))
                    {
                        DataTypeContext context = new DataTypeContext(new DataTypeContainer(container.Id, container.GetName(), null));
                        foreach (string[] args in new string[][] { new string[] { "GET", "b" }, new string[] { "SET", "b", "1" }, new string[] { "INCR", "b" }, new string[] { "MGET", "a", "b" }, new string[] { "DBSIZE" } })
                            await Check.ThrowsAsync<InvalidOperationException>(() => PepperX.Core.DataTypes.Parsing.DataTypeCommandParser.Parse(args).ExecuteAsync(engine, context, ct), args[0]).ConfigureAwait(false);
                    }

                    Task<MemoryEntry?> detached = Task.Run(() =>
                    {
                        MemoryGateAudit.Detach();
                        return store.GetLiveEntryAsync(container, "b", ct);
                    }, ct);
                    await detached.WaitAsync(_Wait, ct).ConfigureAwait(false);
                }

                await store.GetLiveEntryAsync(container, "b", ct).ConfigureAwait(false);
                Check.Equal(0, container.Gate.ReaderCount, "nothing left inside");
            }));
#endif

            return new TestSuiteDescriptor(Suite, "Memory mode container gate (T-MCG)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private static IScriptSession Session()
        {
            MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction");
            ScriptExecutionRequest request = new ScriptExecutionRequest((session, token) => Task.FromResult(PepperX.Core.DataTypes.CommandReply.Nil));
            return new MemoryScriptSession(store, new DataTypeContext(new DataTypeContainer("c", "c", null)), request);
        }

        #endregion
    }
}
