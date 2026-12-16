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
    /// T-SRL: shared read locks in Memory mode (archive/WARDEN_PLAN.md PF5). A lock stripe is an async reader-writer lock:
    /// readers of one key share it, writers wait for them, waiting writers hold new readers back, and a leaving
    /// writer lets the waiting readers in first. Read-only commands hold the stripe shared, except when the key needs
    /// lazy work (an expired key, a hash with field expiries, a set with member expiries), where they take it
    /// exclusively. Concurrent readers and writers on one key keep every reply consistent.
    /// </summary>
    public static class MemorySharedReadSuite
    {
        private const string Suite = "MemorySharedRead";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _Settle = TimeSpan.FromMilliseconds(150);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-SRL-01", "Readers share a stripe; a writer waits for all of them and holds new readers back", async ct =>
            {
                MemoryLockTable locks = new MemoryLockTable(1);
                for (int i = 0; i < 3; i++) Check.True(locks.WaitReadAsync(0, ct).IsCompletedSuccessfully, "reader " + i + " enters at once");
                Check.Equal(3, locks.ReaderCount(0), "three readers inside");
                Check.False(locks.TryWait(0), "TryWait (evictor, active expiry) skips a stripe readers hold");

                Task writer = locks.WaitAsync(0, ct);
                Check.False(writer.IsCompleted, "the writer waits for the readers");
                Task lateReader = locks.WaitReadAsync(0, ct);
                Check.False(lateReader.IsCompleted, "a new reader waits behind the waiting writer");

                locks.ReleaseRead(0);
                locks.ReleaseRead(0);
                await Task.Delay(_Settle, ct).ConfigureAwait(false);
                Check.False(writer.IsCompleted, "one reader is still inside");
                locks.ReleaseRead(0);
                await writer.WaitAsync(_Wait, ct).ConfigureAwait(false);
                Check.True(locks.IsWriterHeld(0), "the writer holds the stripe");
                Check.False(lateReader.IsCompleted, "the late reader still waits");

                Task nextWriter = locks.WaitAsync(0, ct);
                locks.Release(0);
                await lateReader.WaitAsync(_Wait, ct).ConfigureAwait(false);
                Check.Equal(1, locks.ReaderCount(0), "the waiting reader goes before the next writer");
                await Task.Delay(_Settle, ct).ConfigureAwait(false);
                Check.False(nextWriter.IsCompleted, "the next writer waits for that reader");

                locks.ReleaseRead(0);
                await nextWriter.WaitAsync(_Wait, ct).ConfigureAwait(false);
                locks.Release(0);
                Check.True(locks.TryWait(0), "the stripe is free afterwards");
                locks.Release(0);
            }));

            cases.Add(Case("T-SRL-02", "A canceled waiting writer never holds the stripe and lets the readers behind it in", async ct =>
            {
                MemoryLockTable locks = new MemoryLockTable(1);
                await locks.WaitReadAsync(0, ct).ConfigureAwait(false);
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    Task writer = locks.WaitAsync(0, cancel.Token);
                    Task reader = locks.WaitReadAsync(0, ct);
                    Check.False(reader.IsCompleted, "the reader waits behind the writer");
                    cancel.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(() => writer, "the writer's wait is canceled").ConfigureAwait(false);
                    await reader.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal(2, locks.ReaderCount(0), "both readers inside");
                    Check.False(locks.IsWriterHeld(0), "the canceled writer holds nothing");
                }

                locks.ReleaseRead(0);
                locks.ReleaseRead(0);
                Check.True(locks.TryWait(0), "the stripe is free afterwards");
                locks.Release(0);

                // A canceled exclusive wait over several stripes releases the ones it took.
                MemoryLockTable many = new MemoryLockTable(4);
                await many.WaitAsync(2, ct).ConfigureAwait(false);
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    Task all = many.WaitAllReadAsync(new int[] { 0, 1, 2, 3 }, cancel.Token);
                    await Task.Delay(_Settle, ct).ConfigureAwait(false);
                    Check.Equal(1, many.ReaderCount(1), "stripes below the held one are taken");
                    cancel.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(() => all, "the multi-stripe wait is canceled").ConfigureAwait(false);
                }

                Check.Equal(0, many.ReaderCount(0), "stripe 0 released");
                Check.Equal(0, many.ReaderCount(1), "stripe 1 released");
                many.Release(2);
                for (int i = 0; i < 4; i++)
                {
                    Check.True(many.TryWait(i), "stripe " + i + " free");
                    many.Release(i);
                }
            }));

            cases.Add(Case("T-SRL-03", "Read commands run while a reader holds the key's stripe; writes wait for it", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "k", "v1").ConfigureAwait(false);
                    await h.OkAsync("HSET", "h", "a", "1").ConfigureAwait(false);
                    await h.OkAsync("ZADD", "z", "1", "m").ConfigureAwait(false);
                    await h.OkAsync("GEOADD", "g", "13.361389", "38.115556", "Palermo").ConfigureAwait(false);
                    await h.OkAsync("RPUSH", "l", "x").ConfigureAwait(false);
                    await h.OkAsync("SADD", "s", "x").ConfigureAwait(false);

                    string[][] reads = new string[][]
                    {
                        new string[] { "GET", "k" }, new string[] { "STRLEN", "k" }, new string[] { "EXISTS", "k" },
                        new string[] { "TTL", "k" }, new string[] { "TYPE", "k" }, new string[] { "HGET", "h", "a" },
                        new string[] { "HGETALL", "h" }, new string[] { "ZSCORE", "z", "m" }, new string[] { "ZRANGE", "z", "0", "-1" },
                        new string[] { "GEOSEARCH", "g", "FROMLONLAT", "15", "37", "BYRADIUS", "200", "km", "ASC" },
                        new string[] { "LRANGE", "l", "0", "-1" }, new string[] { "SISMEMBER", "s", "x" }, new string[] { "MGET", "k" }
                    };

                    foreach (string[] read in reads)
                    {
                        int stripe = store.Locks.GetStripe(h.ContainerId, read[1]);
                        await store.Locks.WaitReadAsync(stripe, ct).ConfigureAwait(false);
                        try
                        {
                            CommandReply reply = await h.RunAsync(h.Context, ct, read).WaitAsync(_Wait, ct).ConfigureAwait(false);
                            Check.False(reply.IsError, read[0] + " succeeds: " + EngineHarness.Text(reply));
                        }
                        finally
                        {
                            store.Locks.ReleaseRead(stripe);
                        }
                    }

                    int kStripe = store.Locks.GetStripe(h.ContainerId, "k");
                    await store.Locks.WaitReadAsync(kStripe, ct).ConfigureAwait(false);
                    Task<CommandReply> set;
                    try
                    {
                        set = h.RunAsync(h.Context, ct, "SET", "k", "v2");
                        await Task.Delay(_Settle, ct).ConfigureAwait(false);
                        Check.False(set.IsCompleted, "SET waits for the reader");
                    }
                    finally
                    {
                        store.Locks.ReleaseRead(kStripe);
                    }

                    await set.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal("v2", EngineHarness.Text(await h.RunAsync("GET", "k").ConfigureAwait(false)), "the write applied after the reader left");
                }
            }));

            cases.Add(Case("T-SRL-04", "A read of an expired key takes the stripe exclusively and expires it once", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = new ConcurrentQueue<MemoryEntryRemovedEventArgs>();
                    store.EntryRemoved += (sender, args) => removed.Enqueue(args);
                    await h.OkAsync("SET", "k", "v", "PX", "1000").ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(2));

                    int stripe = store.Locks.GetStripe(h.ContainerId, "k");
                    await store.Locks.WaitReadAsync(stripe, ct).ConfigureAwait(false);
                    List<Task<CommandReply>> gets = new List<Task<CommandReply>>();
                    try
                    {
                        for (int i = 0; i < 8; i++) gets.Add(h.RunAsync(h.Context, ct, "GET", "k"));
                        await Task.Delay(_Settle, ct).ConfigureAwait(false);
                        foreach (Task<CommandReply> get in gets) Check.False(get.IsCompleted, "GET of an expired key waits to take the stripe exclusively");
                        Check.NotNull(h.Entry("k"), "nothing removed under the shared stripe");
                    }
                    finally
                    {
                        store.Locks.ReleaseRead(stripe);
                    }

                    foreach (Task<CommandReply> get in gets) Check.True((await get.WaitAsync(_Wait, ct).ConfigureAwait(false)).IsNull, "GET answers nil");
                    Check.True(h.Entry("k") == null, "the key is removed");
                    int expired = 0;
                    foreach (MemoryEntryRemovedEventArgs args in removed) if (args.Reason == MemoryRemovalReasonEnum.Expired) expired++;
                    Check.Equal(1, expired, "Expired reported once");
                    Check.True(store.Locks.TryWait(stripe), "the stripe is free afterwards");
                    store.Locks.Release(stripe);
                }
            }));

            cases.Add(Case("T-SRL-05", "Reads of a hash with field expiries or a set with member expiries take the stripe exclusively", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("HSET", "h", "a", "1", "b", "2").ConfigureAwait(false);
                    await h.OkAsync("HPEXPIRE", "h", "1000", "FIELDS", "1", "a").ConfigureAwait(false);
                    await h.OkAsync("SADD", "s", "a", "b").ConfigureAwait(false);
                    await h.OkAsync("SPEXPIRE", "s", "1000", "MEMBERS", "1", "a").ConfigureAwait(false);
                    await h.OkAsync("HSET", "plain", "a", "1").ConfigureAwait(false);
                    await h.OkAsync("SADD", "plainset", "a").ConfigureAwait(false);

                    string[][] reads = new string[][]
                    {
                        new string[] { "HGET", "h", "a" }, new string[] { "HGET", "plain", "a" },
                        new string[] { "SISMEMBER", "s", "a" }, new string[] { "SISMEMBER", "plainset", "a" }
                    };

                    foreach (string[] read in reads)
                    {
                        bool exclusive = read[1] == "h" || read[1] == "s";
                        int stripe = store.Locks.GetStripe(h.ContainerId, read[1]);
                        await store.Locks.WaitReadAsync(stripe, ct).ConfigureAwait(false);
                        Task<CommandReply> get;
                        try
                        {
                            get = h.RunAsync(h.Context, ct, read);
                            await Task.Delay(_Settle, ct).ConfigureAwait(false);
                            if (exclusive) Check.False(get.IsCompleted, read[0] + " " + read[1] + " waits for the exclusive stripe");
                            else Check.True(get.IsCompleted, read[0] + " " + read[1] + " shares the stripe");
                        }
                        finally
                        {
                            store.Locks.ReleaseRead(stripe);
                        }

                        CommandReply reply = await get.WaitAsync(_Wait, ct).ConfigureAwait(false);
                        Check.True(EngineHarness.Text(reply) == "1", read[0] + " " + read[1] + " answers 1");
                    }

                    clock.Advance(TimeSpan.FromSeconds(2));
                    Check.Equal("0", EngineHarness.Text(await h.RunAsync("SISMEMBER", "s", "a").ConfigureAwait(false)), "the due member is gone");

                    clock.Advance(TimeSpan.FromSeconds(2));
                    Check.True((await h.RunAsync("HGET", "h", "a").ConfigureAwait(false)).IsNull, "the due field is gone");
                    Check.Equal(1L, ((MemoryHashValue)h.Entry("h")!.Value).MemberCount, "lazy field expiry removed it");
                }
            }));

            cases.Add(Case("T-SRL-06", "Concurrent INCR writers and GET readers on one key: every read is a count, nondecreasing, and the total is exact", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore(policy: "allkeys-lfu"))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "n", "0").ConfigureAwait(false);
                    const int writers = 8;
                    const int perWriter = 1500;
                    int writersDone = 0;
                    ConcurrentQueue<string> problems = new ConcurrentQueue<string>();
                    List<Task> tasks = new List<Task>();
                    for (int w = 0; w < writers; w++)
                    {
                        tasks.Add(Task.Run(async () =>
                        {
                            for (int i = 0; i < perWriter; i++)
                            {
                                CommandReply r = await h.RunAsync(h.Context, ct, "INCR", "n").ConfigureAwait(false);
                                if (r.IsError) problems.Enqueue("INCR: " + EngineHarness.Text(r));
                            }

                            Interlocked.Increment(ref writersDone);
                        }, ct));
                    }

                    long reads = 0;
                    for (int r = 0; r < 8; r++)
                    {
                        tasks.Add(Task.Run(async () =>
                        {
                            long last = -1;
                            while (Volatile.Read(ref writersDone) < writers)
                            {
                                CommandReply reply = await h.RunAsync(h.Context, ct, "GET", "n").ConfigureAwait(false);
                                long value;
                                if (reply.IsError || !Int64.TryParse(EngineHarness.Text(reply), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                                {
                                    problems.Enqueue("GET: " + EngineHarness.Text(reply));
                                    return;
                                }

                                if (value < last) problems.Enqueue("GET went back from " + last + " to " + value);
                                last = value;
                                Interlocked.Increment(ref reads);
                            }
                        }, ct));
                    }

                    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(120), ct).ConfigureAwait(false);
                    string? first;
                    Check.False(problems.TryPeek(out first), "no inconsistent reply: " + first);
                    Check.True(Interlocked.Read(ref reads) > 0, "readers ran");
                    Check.Equal((writers * perWriter).ToString(CultureInfo.InvariantCulture), EngineHarness.Text(await h.RunAsync("GET", "n").ConfigureAwait(false)), "every INCR counted");
                    CommandReply freq = await h.RunAsync("OBJECT", "FREQ", "n").ConfigureAwait(false);
                    Check.True(!freq.IsError && freq.Integer >= 0 && freq.Integer <= 255, "the LFU counter stays in range under concurrent touches");
                }
            }));

            cases.Add(Case("T-SRL-07", "Concurrent HSET writers and HLEN, HGETALL, and GEOSEARCH readers never see a half-applied write", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("GEOADD", "g", "13.0", "38.0", "p0", "13.0", "38.0", "q0").ConfigureAwait(false);
                    int done = 0;
                    ConcurrentQueue<string> problems = new ConcurrentQueue<string>();
                    List<Task> tasks = new List<Task>();
                    tasks.Add(Task.Run(async () =>
                    {
                        for (int i = 1; i <= 1500; i++)
                        {
                            string n = i.ToString(CultureInfo.InvariantCulture);
                            // Each write adds two fields or two members at once: a reader must see an even count.
                            CommandReply a = await h.RunAsync(h.Context, ct, "HSET", "h", "a" + n, "1", "b" + n, "2").ConfigureAwait(false);
                            CommandReply b = await h.RunAsync(h.Context, ct, "GEOADD", "g", "13.0", "38.0", "p" + n, "13.0", "38.0", "q" + n).ConfigureAwait(false);
                            if (a.IsError || b.IsError) problems.Enqueue("write failed");
                        }

                        Interlocked.Exchange(ref done, 1);
                    }, ct));

                    for (int r = 0; r < 6; r++)
                    {
                        int kind = r % 3;
                        tasks.Add(Task.Run(async () =>
                        {
                            while (Volatile.Read(ref done) == 0)
                            {
                                CommandReply reply;
                                long count;
                                if (kind == 0)
                                {
                                    reply = await h.RunAsync(h.Context, ct, "HLEN", "h").ConfigureAwait(false);
                                    count = reply.Integer;
                                }
                                else if (kind == 1)
                                {
                                    reply = await h.RunAsync(h.Context, ct, "HGETALL", "h").ConfigureAwait(false);
                                    count = FieldCount(reply);
                                }
                                else
                                {
                                    reply = await h.RunAsync(h.Context, ct, "GEOSEARCH", "g", "FROMLONLAT", "13.0", "38.0", "BYRADIUS", "1", "km", "ASC").ConfigureAwait(false);
                                    count = Count(reply);
                                }

                                if (reply.IsError) problems.Enqueue("read failed: " + EngineHarness.Text(reply));
                                else if (count % 2 != 0) problems.Enqueue("odd count " + count + " (kind " + kind + ")");
                            }
                        }, ct));
                    }

                    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(120), ct).ConfigureAwait(false);
                    string? first;
                    Check.False(problems.TryPeek(out first), "no half-applied write seen: " + first);
                    Check.Equal(3000L, (await h.RunAsync("HLEN", "h").ConfigureAwait(false)).Integer, "every field written");
                    Check.Equal(3002L, (await h.RunAsync("ZCARD", "g").ConfigureAwait(false)).Integer, "every member written");
                }
            }));

            cases.Add(Case("T-SRL-08", "MGET over a live key and an expired key takes every stripe exclusively and expires the expired one", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "live", "v").ConfigureAwait(false);
                    await h.OkAsync("SET", "gone", "v", "PX", "1000").ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(2));

                    int stripe = store.Locks.GetStripe(h.ContainerId, "live");
                    await store.Locks.WaitReadAsync(stripe, ct).ConfigureAwait(false);
                    Task<CommandReply> mget;
                    try
                    {
                        mget = h.RunAsync(h.Context, ct, "MGET", "live", "gone");
                        await Task.Delay(_Settle, ct).ConfigureAwait(false);
                        Check.False(mget.IsCompleted, "MGET waits for exclusive stripes");
                    }
                    finally
                    {
                        store.Locks.ReleaseRead(stripe);
                    }

                    CommandReply reply = await mget.WaitAsync(_Wait, ct).ConfigureAwait(false);
                    Check.Equal(2, reply.Items!.Count, "two values");
                    Check.Equal("v", EngineHarness.Text(reply.Items[0]), "live value");
                    Check.True(reply.Items[1].IsNull, "expired value is nil");
                    Check.True(h.Entry("gone") == null, "the expired key is removed");

                    // With nothing to expire, MGET shares the stripes with a reader.
                    await store.Locks.WaitReadAsync(stripe, ct).ConfigureAwait(false);
                    try
                    {
                        CommandReply shared = await h.RunAsync(h.Context, ct, "MGET", "live", "gone").WaitAsync(_Wait, ct).ConfigureAwait(false);
                        Check.Equal("v", EngineHarness.Text(shared.Items![0]), "MGET under a shared stripe");
                    }
                    finally
                    {
                        store.Locks.ReleaseRead(stripe);
                    }
                }
            }));

            return new TestSuiteDescriptor(Suite, "Memory shared read locks (T-SRL)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private static long Count(CommandReply reply)
        {
            return reply.Items != null ? reply.Items.Count : 0;
        }

        private static long FieldCount(CommandReply reply)
        {
            // HGETALL is a map in RESP3 and a flat field, value array in RESP2.
            if (reply.Entries != null) return reply.Entries.Count;
            return reply.Items != null ? reply.Items.Count / 2 : 0;
        }

        #endregion
    }
}
