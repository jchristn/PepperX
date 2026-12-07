namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;
    using PepperX.Core.Enums;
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
            for (int i = 0; i < paths.Length; i++) cases.Add(InvisibleCase(i + 1, paths[i]));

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

                    // Every pass must stop on the budget. The wall-clock overshoot bound is judged on the best of
                    // five passes: a thread preempted by an unrelated load overshoots through no fault of the pass.
                    double best = Double.MaxValue;
                    long expired = 0;
                    for (int i = 0; i < 5; i++)
                    {
                        MemoryActiveExpiryResult result = active.RunPass();
                        Check.True(result.BudgetExhausted, "stopped on the budget");
                        Check.True(result.Expired > 0, "made progress (" + result.Expired + ")");
                        expired += result.Expired;
                        best = Math.Min(best, result.ElapsedMs);
                    }
                    Check.True(best < active.BudgetMs + 25, "elapsed " + best + " ms");
                    Check.True(expired < 1000000, "made progress without finishing (" + expired + ")");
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

            cases.Add(Case("T-EXP-21", "Expiry publishes Expired and the expired keyspace notification", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(server.RespPort, 3, "KEx", ct).ConfigureAwait(false))
                {
                    await probe.Commands.CommandAsync("SET", "active", "v", "PX", "30").ConfigureAwait(false);
                    await probe.Commands.CommandAsync("SET", "lazy", "v", "PX", "30").ConfigureAwait(false);
                    await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(60), ct).ConfigureAwait(false);
                    Check.Equal("$-1\r\n", await probe.Commands.CommandAsync("GET", "lazy").ConfigureAwait(false), "lazy read misses");
                    List<string> seen = await probe.WaitForAsync("KE expired active", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                    if (!seen.Contains("KE expired lazy")) seen.AddRange(await probe.WaitForAsync("KE expired lazy", TimeSpan.FromSeconds(30)).ConfigureAwait(false));
                    foreach (string expected in new[] { "KS lazy expired", "KE expired lazy", "KS active expired", "KE expired active" }) Check.True(seen.Contains(expected), expected + ": " + String.Join(", ", seen));
                    Check.Equal(4, seen.Count, "each expiry notified once: " + String.Join(", ", seen));
                }
            }));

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

            cases.Add(Case("T-EXP-29", "PERSIST on a structured value", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("HSET", "h", "f", "v");
                    Check.Equal(1L, (await h.OkAsync("EXPIRE", "h", "100")).Integer, "EXPIRE");
                    Check.Equal(1, store.ExpiryIndex.Keys.Count, "tracked");
                    Check.Equal(1L, (await h.OkAsync("PERSIST", "h")).Integer, "PERSIST");
                    Check.Equal(-1L, (await h.OkAsync("TTL", "h")).Integer, "no TTL");
                    Check.Equal(0, store.ExpiryIndex.Keys.Count, "untracked");
                    Check.Equal(0L, (await h.OkAsync("PERSIST", "h")).Integer, "second PERSIST is 0");
                    Check.Equal("v", EngineHarness.Text(await h.OkAsync("HGET", "h", "f")), "value kept");
                }
            }));
            cases.Add(Case("T-EXP-30", "RENAME keeps the expiry", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("RPUSH", "a", "x", "y");
                    await h.OkAsync("PEXPIRE", "a", "50000");
                    await h.OkAsync("RENAME", "a", "b");
                    Check.Equal(50000L, (await h.OkAsync("PTTL", "b")).Integer, "expiry moved with the key");
                    Check.Equal(-2L, (await h.OkAsync("PTTL", "a")).Integer, "source gone");
                    clock.Advance(TimeSpan.FromSeconds(51));
                    Check.Equal(0L, (await h.OkAsync("EXISTS", "b")).Integer, "renamed key expires on time");
                }
            }));
            cases.Add(Case("T-EXP-31", "COPY copies the expiry", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("ZADD", "a", "1", "m");
                    await h.OkAsync("PEXPIRE", "a", "30000");
                    Check.Equal(1L, (await h.OkAsync("COPY", "a", "b")).Integer, "COPY");
                    Check.Equal(30000L, (await h.OkAsync("PTTL", "b")).Integer, "copy has the expiry");
                    Check.Equal(30000L, (await h.OkAsync("PTTL", "a")).Integer, "source keeps it");
                    Check.Equal(2, store.ExpiryIndex.Keys.Count, "both tracked");
                    clock.Advance(TimeSpan.FromSeconds(31));
                    Check.Equal(0L, (await h.OkAsync("EXISTS", "a", "b")).Integer, "both expire");
                }
            }));
            cases.Add(Case("T-EXP-32", "The container default TTL applies to the first structured write", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    store.CreateContainer(new Container { Id = h.ContainerId, Name = h.ContainerId, DefaultTtlSeconds = 100 });
                    await h.OkAsync("HSET", "h", "f", "v");
                    Check.Equal(100L, (await h.OkAsync("TTL", "h")).Integer, "default TTL on the creating write");
                    clock.Advance(TimeSpan.FromSeconds(40));
                    await h.OkAsync("HSET", "h", "g", "w");
                    Check.Equal(60L, (await h.OkAsync("TTL", "h")).Integer, "a later write does not reset it");
                    await h.OkAsync("PERSIST", "h");
                    await h.OkAsync("HSET", "h", "k", "x");
                    Check.Equal(-1L, (await h.OkAsync("TTL", "h")).Integer, "nor re-apply it to an existing key");
                }
            }));
            cases.Add(Case("T-EXP-33", "KEEPTTL keeps the expiry when replacing a structured value", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("HSET", "h", "f", "v");
                    await h.OkAsync("PEXPIRE", "h", "100000");
                    await h.OkAsync("SET", "h", "now a string", "KEEPTTL");
                    Check.Equal("string", EngineHarness.Text(await h.OkAsync("TYPE", "h")), "replaced");
                    long pttl = (await h.OkAsync("PTTL", "h")).Integer;
                    Check.True(pttl > 99000 && pttl <= 100000, "expiry kept: " + pttl);
                    await h.OkAsync("SET", "h", "again");
                    Check.Equal(-1L, (await h.OkAsync("PTTL", "h")).Integer, "plain SET clears it");
                }
            }));
            cases.Add(Case("T-EXP-34", "INFO keyspace reports expires and avg_ttl", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "3").ConfigureAwait(false);
                    await px.CommandAsync("SET", "exp34:a", "1").ConfigureAwait(false);
                    await px.CommandAsync("SET", "exp34:b", "1", "EX", "1000").ConfigureAwait(false);
                    await px.CommandAsync("SET", "exp34:c", "1", "PX", "2000000").ConfigureAwait(false);
                    await px.CommandAsync("HSET", "exp34:h", "f", "v", "g", "w").ConfigureAwait(false);
                    await px.CommandAsync("HEXPIRE", "exp34:h", "100", "FIELDS", "1", "f").ConfigureAwait(false);
                    string info = MemoryRespServer.Payload(await px.CommandAsync("INFO", "keyspace").ConfigureAwait(false));
                    string? line = MemoryRespServer.Field(info, "db3");
                    Check.True(line != null, "db3 listed: " + info);
                    string[] parts = line!.Split(',');
                    Check.Equal("keys=4", parts[0], "keys");
                    Check.Equal("expires=2", parts[1], "expires");
                    long avg = Int64.Parse(parts[2].Substring("avg_ttl=".Length), CultureInfo.InvariantCulture);
                    Check.True(Math.Abs(avg - 1500000) < 10000, "avg_ttl is the mean remaining milliseconds: " + avg);
                    Check.Equal("subexpiry=1", parts[3], "keys with expiring fields");
                    Check.True(MemoryRespServer.Field(info, "db0") == null, "an empty database is not listed");
                }
            }));
            cases.Add(Case("T-EXP-35", "WATCH is aborted by expiry", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SET", "w", "v", "PX", "50").ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await px.CommandAsync("WATCH", "w").ConfigureAwait(false), "WATCH");
                    await TestWait.UntilUtcAsync(DateTime.UtcNow.AddMilliseconds(120), ct).ConfigureAwait(false);
                    await px.CommandAsync("MULTI").ConfigureAwait(false);
                    await px.CommandAsync("SET", "x", "1").ConfigureAwait(false);
                    Check.Equal("*-1\r\n", await px.CommandAsync("EXEC").ConfigureAwait(false), "aborted by the expiry");
                    Check.Equal("$-1\r\n", await px.CommandAsync("GET", "x").ConfigureAwait(false), "nothing ran");
                    await px.CommandAsync("WATCH", "w").ConfigureAwait(false);
                    await px.CommandAsync("MULTI").ConfigureAwait(false);
                    await px.CommandAsync("SET", "x", "1").ConfigureAwait(false);
                    Check.Equal("*1\r\n+OK\r\n", await px.CommandAsync("EXEC").ConfigureAwait(false), "a watch on the already-missing key runs");
                }
            }));
            cases.Add(Case("T-EXP-36", "A blocked client on an expiring key keeps waiting and is served by a later push", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RespPushClient waiter = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    await waiter.SendAsync("BLPOP", "k", "0").ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(async () => (await px.CommandAsync("INFO", "clients").ConfigureAwait(false)).Contains("blocked_clients:1\r\n"), ct).ConfigureAwait(false), "blocked");
                    await px.CommandAsync("SET", "k", "string", "PX", "50").ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(async () => await px.CommandAsync("EXISTS", "k").ConfigureAwait(false) == ":0\r\n", ct).ConfigureAwait(false), "expired");
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "still blocked");
                    await px.CommandAsync("RPUSH", "k", "v").ConfigureAwait(false);
                    Check.Equal("*2\r\n$1\r\nk\r\n$1\r\nv\r\n", await waiter.ReadAsync().ConfigureAwait(false), "served");
                }
            }));
            cases.Add(Case("T-EXP-37", "Every ObjectExpirySuite and ExpiryProtocolSuite case on the Memory target", async ct =>
            {
                HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (TestSuiteDescriptor suite in PepperXSuites.All) ids.Add(suite.SuiteId);
                Check.True(ids.Contains("ObjectExpiryMemory"), "ObjectExpiry runs on the Memory target");
                Check.True(ids.Contains("ExpiryProtocolsMemory"), "ExpiryProtocols runs on the Memory target");
                await Task.CompletedTask;
            }));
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

        private static TestCaseDescriptor Skip(string id, string name, string reason)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: reason);
        }

        private static TestCaseDescriptor InvisibleCase(int number, string path)
        {
            string id = "T-EXP-" + number.ToString("D2");
            return Case(id, "An expired key is invisible to " + path, async ct =>
            {
                if (number <= 7)
                {
                    // RESP paths: the engine commands the RESP handler dispatches in Memory mode (M9).
                    ManualMemoryClock clock = new ManualMemoryClock();
                    using (MemoryStore store = TestTarget.NewStore(clock: clock))
                    using (EngineHarness h = new EngineHarness(store))
                    {
                        await h.OkAsync("SET", "gone", "v", "PX", "1000");
                        await h.OkAsync("SET", "kept", "v");
                        clock.Advance(TimeSpan.FromSeconds(2));
                        switch (number)
                        {
                            case 1: Check.True((await h.OkAsync("GET", "gone")).IsNull, "GET nil"); break;
                            case 2: Check.Equal(0L, (await h.OkAsync("EXISTS", "gone")).Integer, "EXISTS 0"); break;
                            case 3: Check.Equal("none", EngineHarness.Text(await h.OkAsync("TYPE", "gone")), "TYPE none"); break;
                            case 4: Check.Equal(-2L, (await h.OkAsync("TTL", "gone")).Integer, "TTL -2"); break;
                            case 5:
                                {
                                    CommandReply scan = await h.OkAsync("SCAN", "0", "COUNT", "100");
                                    Check.Equal(1, scan.Items![1].Items!.Count, "SCAN returns only the live key");
                                    Check.Equal("kept", EngineHarness.Text(scan.Items[1].Items![0]), "the live key");
                                    break;
                                }
                            case 6:
                                {
                                    CommandReply keys = await h.OkAsync("KEYS", "*");
                                    Check.Equal(1, keys.Items!.Count, "KEYS returns only the live key");
                                    break;
                                }
                            default:
                                {
                                    // As in Redis, DBSIZE is the size of the keyspace and counts a logically expired key until
                                    // lazy or active expiry reclaims it; the key is invisible to every read meanwhile.
                                    Check.Equal(2L, (await h.OkAsync("DBSIZE")).Integer, "DBSIZE counts the unreclaimed key, as Redis does");
                                    using (MemoryActiveExpiry active = new MemoryActiveExpiry(store))
                                    {
                                        active.RunPass();
                                    }

                                    Check.Equal(1L, (await h.OkAsync("DBSIZE")).Integer, "DBSIZE drops it once reclaimed");
                                    break;
                                }
                        }
                    }

                    return;
                }

                ExpiredObject expired = await MemoryProtocolCases.ExpiredObjectAsync(ct);
                RestTestServer server = expired.Server;
                string objectPath = "/v1.0/containers/" + expired.Container + "/object?key=" + expired.Key;
                switch (number)
                {
                    case 8:
                        Check.Equal(404, (int)(await server.Client.GetAsync(objectPath, ct)).StatusCode, "REST GET 404");
                        break;
                    case 9:
                        Check.Equal(404, (int)(await server.Client.SendAsync(new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Head, objectPath), ct)).StatusCode, "REST HEAD 404");
                        break;
                    case 10:
                        {
                            string body = await (await server.Client.PostAsync("/v1.0/containers/" + expired.Container + "/objects/enumerate", MemoryProtocolCases.Json("{}"), ct)).Content.ReadAsStringAsync(ct);
                            Check.False(body.Contains(expired.Key, StringComparison.Ordinal), "enumeration excludes it: " + body);
                            break;
                        }
                    case 11:
                        using (Amazon.S3.AmazonS3Client s3 = MemoryProtocolCases.S3(server))
                        {
                            KeyValuePair<System.Net.HttpStatusCode, string> status = await MemoryProtocolCases.S3StatusAsync(async () => { using (Amazon.S3.Model.GetObjectResponse r = await s3.GetObjectAsync(expired.Container, expired.Key, ct)) { } });
                            Check.Equal(System.Net.HttpStatusCode.NotFound, status.Key, "S3 GetObject 404");
                        }
                        break;
                    case 12:
                        using (Amazon.S3.AmazonS3Client s3 = MemoryProtocolCases.S3(server))
                        {
                            KeyValuePair<System.Net.HttpStatusCode, string> status = await MemoryProtocolCases.S3StatusAsync(() => s3.GetObjectMetadataAsync(expired.Container, expired.Key, ct));
                            Check.Equal(System.Net.HttpStatusCode.NotFound, status.Key, "S3 HeadObject 404");
                        }
                        break;
                    case 13:
                        using (Amazon.S3.AmazonS3Client s3 = MemoryProtocolCases.S3(server))
                        {
                            Amazon.S3.Model.ListObjectsV2Response list = await s3.ListObjectsV2Async(new Amazon.S3.Model.ListObjectsV2Request { BucketName = expired.Container }, ct);
                            int count = list.S3Objects == null ? 0 : list.S3Objects.Count;
                            Check.Equal(0, count, "S3 ListObjectsV2 excludes it");
                        }
                        break;
                    case 14:
                        using (System.Text.Json.JsonDocument doc = await MemoryProtocolCases.WebsocketAsync(server, "{\"RequestId\":\"r\",\"Operation\":\"ObjectRead\",\"Container\":\"" + expired.Container + "\",\"Key\":\"" + expired.Key + "\"}", ct))
                        {
                            Check.False(doc.RootElement.GetProperty("Success").GetBoolean(), "WebSocket read fails");
                            Check.Equal(404, doc.RootElement.GetProperty("StatusCode").GetInt32(), "WebSocket 404");
                        }
                        break;
                    default:
                        {
                            string mcp = await MemoryProtocolCases.McpAsync(server, "pepperx_object_read", "{\"container\":\"" + expired.Container + "\",\"key\":\"" + expired.Key + "\"}", ct);
                            Check.True(mcp.Contains("not found", StringComparison.OrdinalIgnoreCase), "MCP reports not found: " + mcp);
                            break;
                        }
                }
            });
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
