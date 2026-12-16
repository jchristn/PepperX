namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Memory;
    using Touchstone.Core;

    /// <summary>
    /// T-HKW: hot-key writes in Memory mode (archive/WARDEN_PLAN.md PF5 follow-up). A writer that waits for a contended stripe
    /// may bring its critical section; the stripe's holder runs the queued sections at the head of the writer queue
    /// before releasing (flat combining), up to a budget, stopping at a writer without one and while readers wait.
    /// <c>INCR</c> and its family use it, so a hot counter's increments run back to back on one thread and stay exact.
    /// Statistics that every core updates on every read are striped and stay exact.
    /// </summary>
    public static class MemoryHotKeyWriteSuite
    {
        private const string Suite = "MemoryHotKeyWrite";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _Settle = TimeSpan.FromMilliseconds(150);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-HKW-01", "The holder runs queued work in order, stops at a plain writer, and hands it the stripe", async ct =>
            {
                MemoryLockTable locks = new MemoryLockTable(1);
                await locks.WaitAsync(0, ct).ConfigureAwait(false);
                List<string> ran = new List<string>();
                Task<bool> a = locks.WaitWorkAsync(0, new RecordingWork(ran, "a"), ct);
                Task<bool> b = locks.WaitWorkAsync(0, new RecordingWork(ran, "b"), ct);
                Task plain = locks.WaitAsync(0, ct);
                Task<bool> d = locks.WaitWorkAsync(0, new RecordingWork(ran, "d"), ct);
                Check.False(a.IsCompleted || b.IsCompleted || plain.IsCompleted || d.IsCompleted, "every writer waits for the holder");

                locks.ReleaseRunningWork(0, 32);
                Check.Equal("a,b", String.Join(",", ran), "the holder ran the two queued sections in order");
                Check.False(await a.WaitAsync(_Wait, ct).ConfigureAwait(false), "a was run by the holder");
                Check.False(await b.WaitAsync(_Wait, ct).ConfigureAwait(false), "b was run by the holder");
                await plain.WaitAsync(_Wait, ct).ConfigureAwait(false);
                Check.True(locks.IsWriterHeld(0), "the plain writer holds the stripe");
                Check.False(d.IsCompleted, "d waits behind the plain writer");

                locks.Release(0);
                Check.True(await d.WaitAsync(_Wait, ct).ConfigureAwait(false), "d is handed the stripe and runs itself");
                Check.Equal("a,b", String.Join(",", ran), "d's section was not run by anyone else");
                locks.ReleaseRunningWork(0, 32);
                Check.True(locks.TryWait(0), "the stripe is free afterwards");
                locks.Release(0);
            }));

            cases.Add(Case("T-HKW-02", "Waiting readers go first: the holder runs no work and the readers enter before the queued writer", async ct =>
            {
                MemoryLockTable locks = new MemoryLockTable(1);
                await locks.WaitAsync(0, ct).ConfigureAwait(false);
                List<string> ran = new List<string>();
                Task<bool> work = locks.WaitWorkAsync(0, new RecordingWork(ran, "w"), ct);
                Task reader = locks.WaitReadAsync(0, ct);

                locks.ReleaseRunningWork(0, 32);
                await reader.WaitAsync(_Wait, ct).ConfigureAwait(false);
                Check.Equal(0, ran.Count, "no section ran while a reader waited");
                Check.Equal(1, locks.ReaderCount(0), "the reader holds the stripe");
                await Task.Delay(_Settle, ct).ConfigureAwait(false);
                Check.False(work.IsCompleted, "the writer waits for the reader");

                locks.ReleaseRead(0);
                Check.True(await work.WaitAsync(_Wait, ct).ConfigureAwait(false), "the writer is handed the stripe");
                locks.ReleaseRunningWork(0, 32);
                Check.True(locks.TryWait(0), "the stripe is free afterwards");
                locks.Release(0);
            }));

            cases.Add(Case("T-HKW-03", "The budget bounds the work a holder runs; a canceled writer's work never runs", async ct =>
            {
                MemoryLockTable locks = new MemoryLockTable(1);
                await locks.WaitAsync(0, ct).ConfigureAwait(false);
                List<string> ran = new List<string>();
                Task<bool> first = locks.WaitWorkAsync(0, new RecordingWork(ran, "1"), ct);
                Task<bool> canceled;
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    canceled = locks.WaitWorkAsync(0, new RecordingWork(ran, "x"), cancel.Token);
                    cancel.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(() => canceled, "the canceled wait ends").ConfigureAwait(false);
                }

                Task<bool> second = locks.WaitWorkAsync(0, new RecordingWork(ran, "2"), ct);
                Task<bool> third = locks.WaitWorkAsync(0, new RecordingWork(ran, "3"), ct);
                locks.ReleaseRunningWork(0, 2);
                Check.Equal("1,2", String.Join(",", ran), "two sections ran; the canceled one never did");
                Check.False(await first.WaitAsync(_Wait, ct).ConfigureAwait(false), "1 was run by the holder");
                Check.False(await second.WaitAsync(_Wait, ct).ConfigureAwait(false), "2 was run by the holder");
                Check.True(await third.WaitAsync(_Wait, ct).ConfigureAwait(false), "past the budget, 3 is handed the stripe");
                locks.ReleaseRunningWork(0, 2);
                Check.True(locks.TryWait(0), "the stripe is free afterwards");
                locks.Release(0);
            }));

            cases.Add(Case("T-HKW-04", "INCR queued on a held stripe: every reply is distinct, the total is exact, and an error reaches only its caller", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "n", "0").ConfigureAwait(false);
                    int stripe = store.Locks.GetStripe(h.ContainerId, "n");
                    string other = SameStripeKey(store, h.ContainerId, "n", stripe);
                    await h.OkAsync("SET", other, "not a number").ConfigureAwait(false);

                    const int count = 100;
                    List<Task<CommandReply>> incrs = new List<Task<CommandReply>>();
                    Task<CommandReply> bad;
                    await store.Locks.WaitAsync(stripe, ct).ConfigureAwait(false);
                    try
                    {
                        for (int i = 0; i < count / 2; i++) incrs.Add(h.RunAsync(h.Context, ct, "INCR", "n"));
                        bad = h.RunAsync(h.Context, ct, "INCR", other);
                        for (int i = count / 2; i < count; i++) incrs.Add(h.RunAsync(h.Context, ct, "INCRBY", "n", "1"));
                        await Task.Delay(_Settle, ct).ConfigureAwait(false);
                        for (int i = 0; i < incrs.Count; i++) Check.False(incrs[i].IsCompleted, "INCR " + i + " waits for the stripe");
                    }
                    finally
                    {
                        store.Locks.Release(stripe);
                    }

                    CommandReply[] replies = await Task.WhenAll(incrs).WaitAsync(_Wait, ct).ConfigureAwait(false);
                    HashSet<long> seen = new HashSet<long>();
                    for (int i = 0; i < replies.Length; i++)
                    {
                        Check.False(replies[i].IsError, "INCR " + i + " succeeds: " + EngineHarness.Text(replies[i]));
                        Check.True(seen.Add(replies[i].Integer), "reply " + replies[i].Integer + " is given once");
                    }

                    for (long v = 1; v <= count; v++) Check.True(seen.Contains(v), "reply " + v + " was given");
                    CommandReply badReply = await bad.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.True(badReply.IsError && EngineHarness.Text(badReply).Contains("not an integer", StringComparison.Ordinal), "INCR of a string is refused: " + EngineHarness.Text(badReply));
                    Check.Equal(count.ToString(CultureInfo.InvariantCulture), EngineHarness.Text(await h.RunAsync("GET", "n").ConfigureAwait(false)), "every INCR counted");
                    Check.True(store.Locks.TryWait(stripe), "the stripe is free afterwards");
                    store.Locks.Release(stripe);
                }
            }));

            cases.Add(Case("T-HKW-05", "Concurrent INCR, DECR, and GET on one key stay exact; a canceled INCR is never applied", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "n", "0").ConfigureAwait(false);
                    const int writers = 8;
                    const int perWriter = 2000;
                    ConcurrentQueue<string> problems = new ConcurrentQueue<string>();
                    List<Task> tasks = new List<Task>();
                    for (int w = 0; w < writers; w++)
                    {
                        bool down = w % 4 == 3;
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < perWriter; i++)
                            {
                                CommandReply r = await h.RunAsync(h.Context, ct, down ? "DECR" : "INCR", "n").ConfigureAwait(false);
                                if (r.IsError) problems.Enqueue("write: " + EngineHarness.Text(r));
                            }
                        }, ct));
                    }

                    tasks.Add(Task.Run(async () =>
                    {
                        for (int i = 0; i < 500; i++)
                        {
                            CommandReply r = await h.RunAsync(h.Context, ct, "GET", "n").ConfigureAwait(false);
                            long value;
                            if (r.IsError || !Int64.TryParse(EngineHarness.Text(r), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                                problems.Enqueue("GET: " + EngineHarness.Text(r));
                        }
                    }, ct));

                    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(120), ct).ConfigureAwait(false);
                    string? first;
                    Check.False(problems.TryPeek(out first), "no failed command: " + first);
                    long expected = (long)perWriter * (writers - 2) - (long)perWriter * 2;
                    Check.Equal(expected.ToString(CultureInfo.InvariantCulture), EngineHarness.Text(await h.RunAsync("GET", "n").ConfigureAwait(false)), "the total is exact");

                    // A canceled INCR waiting on the held stripe is not applied.
                    int stripe = store.Locks.GetStripe(h.ContainerId, "n");
                    await store.Locks.WaitAsync(stripe, ct).ConfigureAwait(false);
                    Task<CommandReply> canceled;
                    Task<CommandReply> kept;
                    using (CancellationTokenSource cancel = new CancellationTokenSource())
                    {
                        canceled = h.RunAsync(h.Context, cancel.Token, "INCR", "n");
                        kept = h.RunAsync(h.Context, ct, "INCR", "n");
                        cancel.Cancel();
                        await Check.ThrowsAsync<OperationCanceledException>(() => canceled, "the canceled INCR ends").ConfigureAwait(false);
                    }

                    store.Locks.Release(stripe);
                    CommandReply keptReply = await kept.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal(expected + 1, keptReply.Integer, "only the INCR that was not canceled is applied");
                }
            }));

            cases.Add(Case("T-HKW-06", "Statistics counted from every core stay exact: keyspace hits and misses under concurrent GETs, then reset", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "hot", "v").ConfigureAwait(false);
                    store.Statistics.Reset();
                    const int readers = 8;
                    const int perReader = 2000;
                    List<Task> tasks = new List<Task>();
                    for (int r = 0; r < readers; r++)
                    {
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < perReader; i++)
                            {
                                await h.RunAsync(h.Context, ct, "GET", "hot").ConfigureAwait(false);
                                await h.RunAsync(h.Context, ct, "GET", "missing").ConfigureAwait(false);
                            }
                        }, ct));
                    }

                    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(120), ct).ConfigureAwait(false);
                    Check.Equal((long)readers * perReader, store.Statistics.KeyspaceHits, "every hit counted");
                    Check.Equal((long)readers * perReader, store.Statistics.KeyspaceMisses, "every miss counted");
                    store.Statistics.Reset();
                    Check.Equal(0L, store.Statistics.KeyspaceHits, "hits reset");
                    Check.Equal(0L, store.Statistics.KeyspaceMisses, "misses reset");
                }
            }));

            return new TestSuiteDescriptor(Suite, "Memory hot-key paths (T-HKW)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private static string SameStripeKey(MemoryStore store, string containerId, string key, int stripe)
        {
            for (int i = 0; i < 1000000; i++)
            {
                string candidate = "other" + i.ToString(CultureInfo.InvariantCulture);
                if (!String.Equals(candidate, key, StringComparison.Ordinal) && store.Locks.GetStripe(containerId, candidate) == stripe) return candidate;
            }

            throw new InvalidOperationException("No key shares stripe " + stripe);
        }

        #endregion
    }
}
