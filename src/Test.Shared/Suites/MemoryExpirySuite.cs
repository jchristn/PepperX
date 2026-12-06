namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// T-EXP: Memory-mode expiry at the store level: lazy expiry on access, the active sampler for keys and hash
    /// fields (D17), its repeat rule and time budget, events, metrics, and precision. Protocol paths and
    /// command-level cases wait for the engine (M6).
    /// </summary>
    public static class MemoryExpirySuite
    {
        private const string Suite = "MemoryExpiry";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            string[] paths = new string[]
            {
                "RESP GET", "RESP EXISTS", "RESP TYPE", "RESP TTL", "RESP SCAN", "RESP KEYS", "RESP DBSIZE",
                "REST GET", "REST HEAD", "REST enumeration", "S3 GetObject", "S3 HeadObject", "S3 ListObjectsV2",
                "WebSocket read", "MCP read"
            };
            for (int i = 0; i < paths.Length; i++) cases.Add(Skip("T-EXP-" + (i + 1).ToString("D2"), "An expired key is invisible to " + paths[i]));

            cases.Add(Case("T-EXP-16", "Lazy expiry removes and reports once under 32 racing readers", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = Watch(store);
                    await MemoryTestHelper.PutAsync(store, c, "k", new MemoryStringValue(100), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(2));
                    List<Task<MemoryEntry?>> readers = new List<Task<MemoryEntry?>>();
                    using (ManualResetEventSlim gate = new ManualResetEventSlim(false))
                    {
                        for (int i = 0; i < 32; i++)
                        {
                            readers.Add(Task.Run(async () =>
                            {
                                gate.Wait(ct);
                                return await store.GetLiveEntryAsync(c, "k", ct).ConfigureAwait(false);
                            }, ct));
                        }
                        gate.Set();
                        await Task.WhenAll(readers).ConfigureAwait(false);
                    }
                    foreach (Task<MemoryEntry?> reader in readers) Check.True(reader.Result == null, "every reader sees no key");
                    Check.Equal(1, removed.Count, "one removal event");
                    Check.Equal(1L, store.Statistics.ExpiredKeys, "counted once");
                    Check.Equal(0L, store.Accountant.UsedBytes, "released");
                }
            }));

            cases.Add(Case("T-EXP-17", "Active expiry removes keys nobody reads", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    for (int i = 0; i < 100; i++) await MemoryTestHelper.PutAsync(store, c, "t" + i, new MemoryStringValue(10), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                    for (int i = 0; i < 100; i++) await MemoryTestHelper.PutAsync(store, c, "p" + i, new MemoryStringValue(10), null, null, null, 0, ct).ConfigureAwait(false);
                    long persistentBytes = 0;
                    for (int i = 0; i < 100; i++) persistentBytes += store.GetEntryIncludingExpired(c, "p" + i)!.AccountedBytes;

                    MemoryActiveExpiryResult early = active.RunPass();
                    Check.Equal(0L, early.Expired, "nothing due yet");
                    clock.Advance(TimeSpan.FromSeconds(2));
                    for (int pass = 0; pass < 50 && store.ExpiryIndex.Keys.Count > 0; pass++) active.RunPass();
                    Check.Equal(0, store.ExpiryIndex.Keys.Count, "every expiring key removed");
                    Check.Equal(100, c.EntryCount, "persistent keys untouched");
                    Check.Equal(100L, store.Statistics.ExpiredKeys, "counted");
                    Check.Equal(persistentBytes, store.Accountant.UsedBytes, "bytes released");
                }
            }));

            cases.Add(Case("T-EXP-18", "A pass samples again while more than 25% of a sample expired", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                {
                    active.BudgetMs = 10000;
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    for (int i = 0; i < 1000; i++) await MemoryTestHelper.PutAsync(store, c, "e" + i, new MemoryStringValue(1), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(2));
                    MemoryActiveExpiryResult all = active.RunPass();
                    Check.True(all.Rounds > 10, "kept sampling (" + all.Rounds + " rounds)");
                    Check.True(all.Expired > 900, "most expired in one pass (" + all.Expired + ")");

                    while (store.ExpiryIndex.Keys.Count > 0) active.RunPass();
                    for (int i = 0; i < 1000; i++)
                    {
                        DateTime expires = i % 20 == 0 ? clock.UtcNow.AddSeconds(1) : clock.UtcNow.AddHours(1);
                        await MemoryTestHelper.PutAsync(store, c, "f" + i, new MemoryStringValue(1), expires, null, null, 0, ct).ConfigureAwait(false);
                    }
                    clock.Advance(TimeSpan.FromSeconds(2));
                    MemoryActiveExpiryResult few = active.RunPass();
                    Check.Equal(1, few.Rounds, "one round when few keys are due (5%)");
                }
            }));

            cases.Add(Case("T-EXP-19", "A pass stays within its 25 ms budget with a million expiring keys", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    DateTime expires = clock.UtcNow.AddSeconds(1);
                    await Task.Run(() =>
                    {
                        for (int i = 0; i < 1000000; i++)
                        {
                            Extent metadata = new Extent { ContainerId = c.Id, Key = "m" + i, ExpiresUtc = expires };
                            store.InsertEntry(c, metadata, new MemoryStringValue(0), 0, 0);
                        }
                    }, ct).ConfigureAwait(false);
                    Check.Equal(1000000, store.ExpiryIndex.Keys.Count, "a million expiring keys");
                    clock.Advance(TimeSpan.FromSeconds(2));
                    active.RunPass();
                    MemoryActiveExpiryResult result = active.RunPass();
                    Check.True(result.BudgetExhausted, "stopped on the budget");
                    Check.True(result.ElapsedMs < active.BudgetMs + 25, "elapsed " + result.ElapsedMs + " ms");
                    Check.True(result.Expired > 0 && result.Expired < 1000000, "made progress without finishing (" + result.Expired + ")");
                }
            }));

            cases.Add(Case("T-EXP-20", "Lazy and active expiry raise EntryRemoved with reason Expired", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = Watch(store);
                    MemoryEntry lazy = await MemoryTestHelper.PutAsync(store, c, "lazy", new MemoryStringValue(5), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                    MemoryEntry sampled = await MemoryTestHelper.PutAsync(store, c, "active", new MemoryStringValue(5), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(2));
                    await store.GetLiveEntryAsync(c, "lazy", ct).ConfigureAwait(false);
                    active.RunPass();
                    Check.Equal(2, removed.Count, "two events");
                    HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (MemoryEntryRemovedEventArgs args in removed)
                    {
                        Check.Equal(MemoryRemovalReasonEnum.Expired, args.Reason, "reason");
                        Check.Equal(c.Id, args.ContainerId, "container");
                        keys.Add(args.Key);
                    }
                    Check.True(keys.Contains("lazy") && keys.Contains("active"), "both keys reported");
                    Check.True(lazy.Removed && sampled.Removed, "both removed");
                }
            }));

            cases.Add(Skip("T-EXP-21", "Expiry publishes Expired and the expired keyspace notification"));

            cases.Add(Case("T-EXP-22", "Active passes record the pepperx.expiry sweep metrics", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                long runs = 0;
                long swept = 0;
                using (MeterListener listener = new MeterListener())
                {
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (ReferenceEquals(instrument.Meter, PepperXTelemetry.Meter) && (instrument.Name == "pepperx.expiry.sweep.runs" || instrument.Name == "pepperx.expiry.swept"))
                            l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                    {
                        if (instrument.Name == "pepperx.expiry.sweep.runs") Interlocked.Add(ref runs, value);
                        else Interlocked.Add(ref swept, value);
                    });
                    listener.Start();

                    using (MemoryStore store = TestTarget.NewStore(clock: clock))
                    using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                    {
                        MemoryContainer c = MemoryTestHelper.NewContainer(store);
                        for (int i = 0; i < 5; i++) await MemoryTestHelper.PutAsync(store, c, "k" + i, new MemoryStringValue(5), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                        clock.Advance(TimeSpan.FromSeconds(2));
                        active.RunPass();
                        active.RunPass();
                        Check.Equal(2L, store.Statistics.ActiveExpiryPasses, "passes counted");
                    }
                }
                Check.True(Interlocked.Read(ref runs) >= 2, "sweep runs recorded");
                Check.True(Interlocked.Read(ref swept) >= 5, "swept keys recorded");
            }));

            cases.Add(Case("T-EXP-23", "Expiry has millisecond precision", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await MemoryTestHelper.PutAsync(store, c, "k", new MemoryStringValue(5), clock.UtcNow.AddMilliseconds(1500), null, null, 0, ct).ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromMilliseconds(1499));
                    Check.NotNull(await store.GetLiveEntryAsync(c, "k", ct).ConfigureAwait(false), "alive 1 ms before");
                    clock.Advance(TimeSpan.FromMilliseconds(1));
                    Check.True(await store.GetLiveEntryAsync(c, "k", ct).ConfigureAwait(false) == null, "gone at the expiry instant");
                }
            }));

            cases.Add(TypeCase("T-EXP-24", "hash", () =>
            {
                MemoryHashValue v = new MemoryHashValue();
                for (int i = 0; i < 50; i++) v.Set(Key("f" + i), Bytes("v" + i));
                return v;
            }));
            cases.Add(TypeCase("T-EXP-25", "list", () =>
            {
                MemoryListValue v = new MemoryListValue();
                for (int i = 0; i < 50; i++) v.PushTail(Bytes("e" + i));
                return v;
            }));
            cases.Add(TypeCase("T-EXP-26", "set", () =>
            {
                MemorySetValue v = new MemorySetValue();
                for (int i = 0; i < 50; i++) v.Add(Key("m" + i));
                return v;
            }));
            cases.Add(TypeCase("T-EXP-27", "sorted set", () =>
            {
                MemorySortedSetValue v = new MemorySortedSetValue();
                for (int i = 0; i < 50; i++) v.Set(Key("z" + i), i);
                return v;
            }));
            cases.Add(TypeCase("T-EXP-28", "stream", () =>
            {
                MemoryStreamValue v = new MemoryStreamValue();
                for (int i = 0; i < 50; i++) v.AddEntry(new MemoryStreamEntry(new StreamId((ulong)(i + 1), 0), new byte[][] { Bytes("f"), Bytes("v" + i) }));
                v.CreateGroup(Key("g"), new StreamId(0, 0));
                return v;
            }));

            cases.Add(Skip("T-EXP-29", "PERSIST on a structured value"));
            cases.Add(Skip("T-EXP-30", "RENAME keeps the expiry"));
            cases.Add(Skip("T-EXP-31", "COPY copies the expiry"));
            cases.Add(Skip("T-EXP-32", "The container default TTL applies to the first structured write"));
            cases.Add(Skip("T-EXP-33", "KEEPTTL keeps the expiry when replacing a structured value"));
            cases.Add(Skip("T-EXP-34", "INFO keyspace reports expires and avg_ttl"));
            cases.Add(Skip("T-EXP-35", "WATCH is aborted by expiry"));
            cases.Add(Skip("T-EXP-36", "A blocked client on an expiring key"));
            cases.Add(Skip("T-EXP-37", "Every ObjectExpirySuite and ExpiryProtocolSuite case on the Memory target"));
            cases.Add(new TestCaseDescriptor(Suite, "T-EXP-38", "T-EXP-38: The Durable sweeper removes expired structured values and their member rows", _ => Task.CompletedTask,
                skipReason: "Durable mode: needs the Durable data-type engine (outside the Memory phases)"));
            cases.Add(new TestCaseDescriptor(Suite, "T-EXP-39", "T-EXP-39: A 2N expiry is seen by both nodes", _ => Task.CompletedTask,
                skipReason: "Durable mode: needs the Durable data-type engine and two nodes (outside the Memory phases)"));

            cases.Add(Case("T-EXP-40", "Hash fields expire actively and lazily; the last field removes the key", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    ConcurrentQueue<MemoryFieldsExpiredEventArgs> fieldEvents = new ConcurrentQueue<MemoryFieldsExpiredEventArgs>();
                    store.HashFieldsExpired += (sender, args) => fieldEvents.Enqueue(args);
                    long dueMs = clock.UnixTimeMilliseconds + 1000;

                    MemoryEntry h1 = await HashWithFieldsAsync(store, c, "h1", new string[] { "a", "b", "c" }, new string[] { "a", "b" }, dueMs, ct).ConfigureAwait(false);
                    MemoryEntry h2 = await HashWithFieldsAsync(store, c, "h2", new string[] { "d" }, new string[] { "d" }, dueMs, ct).ConfigureAwait(false);
                    MemoryEntry h3 = await HashWithFieldsAsync(store, c, "h3", new string[] { "e", "f" }, new string[] { "e" }, dueMs, ct).ConfigureAwait(false);
                    Check.Equal(3, store.ExpiryIndex.HashFields.Count, "three hashes tracked");
                    Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "field expiry charged");

                    clock.Advance(TimeSpan.FromSeconds(2));
                    int stripe = store.Locks.GetStripe(c.Id, "h3");
                    await store.Locks.WaitAsync(stripe, ct).ConfigureAwait(false);
                    try
                    {
                        bool keyRemoved;
                        Check.Equal(1, store.ExpireHashFields(c, h3, 100, out keyRemoved), "lazy: one field");
                        Check.False(keyRemoved, "h3 keeps a field");
                    }
                    finally
                    {
                        store.Locks.Release(stripe);
                    }

                    MemoryActiveExpiryResult result = active.RunPass();
                    Check.Equal(3L, result.FieldsExpired, "active: a, b, and d");
                    Check.Equal(1L, result.KeysRemovedByFields, "h2 removed with its last field");
                    Check.True(h2.Removed, "h2 gone");
                    Check.False(h1.Removed, "h1 stays");
                    Check.Equal(1L, ((MemoryHashValue)h1.Value).MemberCount, "h1 keeps c");
                    Check.Equal(0, store.ExpiryIndex.HashFields.Count, "nothing left to track");
                    Check.Equal(4L, store.Statistics.ExpiredFields, "fields counted");
                    Check.Equal(3, fieldEvents.Count, "one event per hash");
                    Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "bytes settled");
                    Check.Equal(96 + 4 + 1 + 1 + 64L, h1.AccountedBytes, "h1 holds exactly c");
                }
            }));

            return new TestSuiteDescriptor(Suite, "Memory expiry (T-EXP)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private static TestCaseDescriptor Skip(string id, string name)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: MemoryTestHelper.NeedsEngine);
        }

        private static TestCaseDescriptor TypeCase(string id, string type, Func<MemoryValue> build)
        {
            return Case(id, "A " + type + " expires lazily and actively and releases its bytes", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = Watch(store);
                    MemoryEntry lazy = await MemoryTestHelper.PutAsync(store, c, "lazy", build(), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                    await MemoryTestHelper.PutAsync(store, c, "active", build(), clock.UtcNow.AddSeconds(1), null, null, 0, ct).ConfigureAwait(false);
                    Check.True(lazy.Value.MemberCount > 0, "members");
                    clock.Advance(TimeSpan.FromSeconds(2));
                    Check.True(await store.GetLiveEntryAsync(c, "lazy", ct).ConfigureAwait(false) == null, "lazy expiry on access");
                    active.RunPass();
                    Check.False(MemoryTestHelper.Has(store, c, "active"), "active expiry without access");
                    Check.Equal(2, removed.Count, "two expiry events");
                    Check.Equal(0L, store.Accountant.UsedBytes, "every byte released");
                    Check.Equal(0, c.EntryCount, "container empty");
                }
            });
        }

        private static async Task<MemoryEntry> HashWithFieldsAsync(MemoryStore store, MemoryContainer c, string key, string[] fields, string[] expiring, long dueMs, CancellationToken ct)
        {
            MemoryHashValue hash = new MemoryHashValue();
            foreach (string field in fields) hash.Set(Key(field), Bytes(field));
            MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, key, hash, null, null, null, 0, ct).ConfigureAwait(false);
            await MemoryTestHelper.MutateAsync(store, entry, 32L * expiring.Length, () =>
            {
                foreach (string field in expiring) hash.SetFieldExpiry(Key(field), dueMs);
                store.TrackFieldExpiry(entry);
            }, ct).ConfigureAwait(false);
            return entry;
        }

        private static ConcurrentQueue<MemoryEntryRemovedEventArgs> Watch(MemoryStore store)
        {
            ConcurrentQueue<MemoryEntryRemovedEventArgs> queue = new ConcurrentQueue<MemoryEntryRemovedEventArgs>();
            store.EntryRemoved += (sender, args) => queue.Enqueue(args);
            return queue;
        }

        private static ByteKey Key(string text)
        {
            return ByteKey.Copy(Encoding.UTF8.GetBytes(text));
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        #endregion
    }
}
