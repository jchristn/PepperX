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
    using PepperX.Core.Database.Memory;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Storage.Memory;
    using Touchstone.Core;

    /// <summary>
    /// T-ACC: Memory-mode accounting. Every case checks the accountant against the formula in V020_PLAN.md
    /// section 3.3 and against a recount of the entries.
    /// </summary>
    public static class MemoryAccountingSuite
    {
        private const string Suite = "MemoryAccounting";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            long[] sizes = new long[] { 0, 1000, 65536, 200000 };
            for (int i = 0; i < sizes.Length; i++)
            {
                long size = sizes[i];
                cases.Add(Case("T-ACC-0" + (i + 1), "String of " + size + " bytes is charged exactly", async ct =>
                {
                    using (MemoryStore store = TestTarget.NewStore())
                    {
                        MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                        MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                        Container c = await DbTest.NewContainerAsync(meta, ct).ConfigureAwait(false);
                        ExtentWriteResult written = await WriteAsync(storage, StorageTestHelper.NewHeader(c.Id, c.Name, "key1"), (int)size, ct).ConfigureAwait(false);
                        long valueBytes = MemoryAccountant.StringValueBytes(size);
                        Check.Equal(valueBytes, store.Accountant.StagedBytes, "staged after the write");

                        await meta.Extents.CreateAsync(StringExtent(c.Id, "key1", written), ct).ConfigureAwait(false);
                        long expected = 96 + (2 * 4) + valueBytes;
                        Check.Equal(expected, store.Accountant.UsedBytes, "used");
                        Check.Equal(expected, store.Accountant.EntryBytes, "entry bytes");
                        Check.Equal(0L, store.Accountant.StagedBytes, "moved from staged");
                        Check.Equal(expected, MemoryTestHelper.RecountEntryBytes(store), "recount");
                    }
                }));
            }

            cases.Add(StoreCase("T-ACC-05", "Labels are charged at twice their length plus 24 each", async (store, c, ct) =>
            {
                MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "k", new MemoryStringValue(10), null, new List<string> { "ab", "cde" }, null, 0, ct).ConfigureAwait(false);
                long expected = 96 + 2 + MemoryAccountant.StringValueBytes(10) + (4 + 24) + (6 + 24);
                Check.Equal(expected, entry.AccountedBytes, "entry");
                Check.Equal(expected, store.Accountant.UsedBytes, "used");
            }));

            cases.Add(StoreCase("T-ACC-06", "Tags are charged at twice key plus value length plus 48 each", async (store, c, ct) =>
            {
                MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "k", new MemoryStringValue(10), null, null, new Dictionary<string, string> { { "k", "vv" }, { "team", "x" } }, 0, ct).ConfigureAwait(false);
                long expected = 96 + 2 + MemoryAccountant.StringValueBytes(10) + (6 + 48) + (10 + 48);
                Check.Equal(expected, entry.AccountedBytes, "entry");
                Check.Equal(expected, store.Accountant.UsedBytes, "used");
            }));

            cases.Add(Case("T-ACC-07", "The metadata object is charged with the entry", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                    Container c = await DbTest.NewContainerAsync(meta, ct).ConfigureAwait(false);
                    ExtentHeader header = StorageTestHelper.NewHeader(c.Id, c.Name, "obj");
                    header.Object = new Dictionary<string, object> { { "owner", "someone" }, { "n", 42 } };
                    ExtentWriteResult written = await WriteAsync(storage, header, 100, ct).ConfigureAwait(false);
                    MemoryPayloadRecord record;
                    Check.True(store.TryGetPayloadRecord(written.Location, out record), "record");
                    Check.True(record.ObjectBytes > 0, "object bytes measured");

                    Extent extent = StringExtent(c.Id, "obj", written);
                    extent.HasMetadataObject = true;
                    await meta.Extents.CreateAsync(extent, ct).ConfigureAwait(false);
                    long expected = 96 + 6 + record.ObjectBytes + MemoryAccountant.StringValueBytes(100);
                    Check.Equal(expected, store.Accountant.UsedBytes, "used");
                    Check.Equal(expected, MemoryTestHelper.RecountEntryBytes(store), "recount");
                }
            }));

            cases.Add(SizedCase("T-ACC-08", ValueTypeEnum.Hash, n =>
            {
                MemoryHashValue v = new MemoryHashValue();
                long expected = 0;
                for (int i = 0; i < n; i++)
                {
                    v.Set(Key("f" + i), Bytes("v" + i));
                    expected += ("f" + i).Length + ("v" + i).Length + 64;
                }
                return new SizedValue(v, expected);
            }));
            cases.Add(SizedCase("T-ACC-09", ValueTypeEnum.List, n =>
            {
                MemoryListValue v = new MemoryListValue();
                long expected = 0;
                for (int i = 0; i < n; i++)
                {
                    v.PushTail(Bytes("e" + i));
                    expected += ("e" + i).Length + 32;
                }
                return new SizedValue(v, expected);
            }));
            cases.Add(SizedCase("T-ACC-10", ValueTypeEnum.Set, n =>
            {
                MemorySetValue v = new MemorySetValue();
                long expected = 0;
                for (int i = 0; i < n; i++)
                {
                    v.Add(Key("m" + i));
                    expected += ("m" + i).Length + 48;
                }
                return new SizedValue(v, expected);
            }));
            cases.Add(SizedCase("T-ACC-11", ValueTypeEnum.SortedSet, n =>
            {
                MemorySortedSetValue v = new MemorySortedSetValue();
                long expected = 0;
                for (int i = 0; i < n; i++)
                {
                    v.Set(Key("z" + i), i * 1.5);
                    expected += ("z" + i).Length + 96;
                }
                return new SizedValue(v, expected);
            }));
            cases.Add(SizedCase("T-ACC-12", ValueTypeEnum.Stream, n =>
            {
                MemoryStreamValue v = new MemoryStreamValue();
                long expected = 0;
                for (int i = 0; i < n; i++)
                {
                    byte[] field = Bytes("f");
                    byte[] value = Bytes("value" + i);
                    v.AddEntry(new MemoryStreamEntry(new StreamId((ulong)(1000 + i), 0), new byte[][] { field, value }));
                    expected += field.Length + value.Length + 48 + 64;
                }
                return new SizedValue(v, expected);
            }));
            cases.Add(SizedCase("T-ACC-13", ValueTypeEnum.VectorSet, n =>
            {
                MemoryVectorSetValue v = new MemoryVectorSetValue();
                long expected = 0;
                for (int i = 0; i < n; i++)
                {
                    v.SetElement(Key("el" + i), 128, 10, 4);
                    expected += ("el" + i).Length + 128 + 10 + (16 * 4) + 64;
                }
                return new SizedValue(v, expected);
            }));

            cases.Add(Case("T-ACC-14", "Replace releases the prior entry", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    Container c = await DbTest.NewContainerAsync(meta, ct).ConfigureAwait(false);
                    await meta.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k", 5000), ct).ConfigureAwait(false);
                    await meta.Extents.ReplaceAsync(DbTest.MakeExtent(c.Id, "k", 300), ct).ConfigureAwait(false);
                    long expected = 96 + 2 + MemoryAccountant.StringValueBytes(300);
                    Check.Equal(expected, store.Accountant.UsedBytes, "only the new entry");
                    Check.Equal(expected, MemoryTestHelper.RecountEntryBytes(store), "recount");
                }
            }));

            cases.Add(Case("T-ACC-15", "Delete releases the entry", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    Container c = await DbTest.NewContainerAsync(meta, ct).ConfigureAwait(false);
                    await meta.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k", 5000), ct).ConfigureAwait(false);
                    await meta.Extents.MarkDeletingAsync(c.Id, "k", ct).ConfigureAwait(false);
                    Check.Equal(0L, store.Accountant.UsedBytes, "released");
                }
            }));

            cases.Add(Case("T-ACC-16", "Expiry releases the entry", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(clock: clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    MemoryHashValue hash = new MemoryHashValue();
                    hash.Set(Key("f"), Bytes("v"));
                    await MemoryTestHelper.PutAsync(store, c, "k", hash, clock.UtcNow.AddSeconds(5), null, null, 0, ct).ConfigureAwait(false);
                    Check.True(store.Accountant.UsedBytes > 0, "charged");
                    clock.Advance(TimeSpan.FromSeconds(6));
                    Check.True(await store.GetLiveEntryAsync(c, "k", ct).ConfigureAwait(false) == null, "expired on access");
                    Check.Equal(0L, store.Accountant.UsedBytes, "released");
                    Check.Equal(1L, store.Statistics.ExpiredKeys, "counted");
                }
            }));

            cases.Add(StoreCase("T-ACC-17", "Hash mutations adjust exactly, including field expiry", async (store, c, ct) =>
            {
                MemoryHashValue hash = new MemoryHashValue();
                MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "h", hash, null, null, null, 0, ct).ConfigureAwait(false);
                long baseBytes = 96 + 2;
                await MemoryTestHelper.MutateAsync(store, entry, 70, () => hash.Set(Key("a"), Bytes("12345")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 1 + 5 + 64, "add field");
                await MemoryTestHelper.MutateAsync(store, entry, 10, () => hash.Set(Key("a"), Bytes("1234567890")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 1 + 10 + 64, "grow value");
                await MemoryTestHelper.MutateAsync(store, entry, 32, () => hash.SetFieldExpiry(Key("a"), 1), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 1 + 10 + 64 + 32, "field expiry");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => hash.ClearFieldExpiry(Key("a")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 1 + 10 + 64, "persist field");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => hash.Remove(Key("a")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes, "remove field");
            }));

            cases.Add(StoreCase("T-ACC-18", "List mutations adjust exactly", async (store, c, ct) =>
            {
                MemoryListValue list = new MemoryListValue();
                MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "l", list, null, null, null, 0, ct).ConfigureAwait(false);
                long baseBytes = 96 + 2;
                await MemoryTestHelper.MutateAsync(store, entry, 100, () => { list.PushTail(Bytes("aaa")); list.PushHead(Bytes("b")); }, ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 3 + 32 + 1 + 32, "push");
                await MemoryTestHelper.MutateAsync(store, entry, 10, () => list.Set(0, Bytes("bbbbbb")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 3 + 32 + 6 + 32, "set");
                await MemoryTestHelper.MutateAsync(store, entry, 40, () => list.Insert(1, Bytes("cc")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 3 + 32 + 6 + 32 + 2 + 32, "insert");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => { list.RemoveAt(1); list.PopHead(); }, ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 3 + 32, "remove and pop");
            }));

            cases.Add(StoreCase("T-ACC-19", "Set mutations adjust exactly", async (store, c, ct) =>
            {
                MemorySetValue set = new MemorySetValue();
                MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "s", set, null, null, null, 0, ct).ConfigureAwait(false);
                long baseBytes = 96 + 2;
                await MemoryTestHelper.MutateAsync(store, entry, 120, () => { set.Add(Key("one")); set.Add(Key("two")); set.Add(Key("one")); }, ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + (3 + 48) * 2, "add, duplicate ignored");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => set.Remove(Key("one")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 3 + 48, "remove");
            }));

            cases.Add(StoreCase("T-ACC-20", "Sorted set mutations adjust exactly", async (store, c, ct) =>
            {
                MemorySortedSetValue zset = new MemorySortedSetValue();
                MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "z", zset, null, null, null, 0, ct).ConfigureAwait(false);
                long baseBytes = 96 + 2;
                await MemoryTestHelper.MutateAsync(store, entry, 200, () => { zset.Set(Key("a"), 1); zset.Set(Key("bb"), 2); }, ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + (1 + 96) + (2 + 96), "add");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => zset.Set(Key("a"), 9), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + (1 + 96) + (2 + 96), "score update costs nothing");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => zset.Remove(Key("bb")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + 1 + 96, "remove");
            }));

            cases.Add(StoreCase("T-ACC-21", "Stream mutations adjust exactly: entries, groups, consumers, pending", async (store, c, ct) =>
            {
                MemoryStreamValue stream = new MemoryStreamValue();
                MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "x", stream, null, null, null, 0, ct).ConfigureAwait(false);
                long baseBytes = 96 + 2;
                StreamId id = new StreamId(1, 0);
                await MemoryTestHelper.MutateAsync(store, entry, 200, () => stream.AddEntry(new MemoryStreamEntry(id, new byte[][] { Bytes("ab"), Bytes("cde") })), ct).ConfigureAwait(false);
                long entryBytes = 2 + 3 + 48 + 64;
                Expect(store, entry, baseBytes + entryBytes, "entry");
                MemoryStreamGroup? group = null;
                await MemoryTestHelper.MutateAsync(store, entry, 128, () => group = stream.CreateGroup(Key("g"), new StreamId(0, 0)), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + entryBytes + 128, "group");
                MemoryStreamConsumer? consumer = null;
                bool created;
                await MemoryTestHelper.MutateAsync(store, entry, 96, () => consumer = stream.GetOrCreateConsumer(group!, Key("c1"), 0, out created), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + entryBytes + 128 + 96, "consumer");
                await MemoryTestHelper.MutateAsync(store, entry, 80, () => stream.Deliver(group!, consumer!, id, 0), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + entryBytes + 128 + 96 + 80, "pending");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => stream.Acknowledge(group!, id), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + entryBytes + 128 + 96, "ack");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => stream.DestroyGroup(Key("g")), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes + entryBytes, "destroy group");
                await MemoryTestHelper.MutateAsync(store, entry, 0, () => stream.RemoveEntry(id), ct).ConfigureAwait(false);
                Expect(store, entry, baseBytes, "remove entry");
            }));

            cases.Add(StoreCase("T-ACC-22", "JSON, sketch, and time series sizes adjust exactly", async (store, c, ct) =>
            {
                MemoryJsonValue json = new MemoryJsonValue();
                MemoryEntry j = await MemoryTestHelper.PutAsync(store, c, "j", json, null, null, null, 0, ct).ConfigureAwait(false);
                await MemoryTestHelper.MutateAsync(store, j, 1000, () => json.SetSize(100, 7), ct).ConfigureAwait(false);
                Expect(store, j, 96 + 2 + 200 + (32 * 7), "json");

                MemorySketchValue bloom = new MemorySketchValue(ValueTypeEnum.BloomFilter);
                MemoryEntry b = await MemoryTestHelper.PutAsync(store, c, "b", bloom, null, null, null, 0, ct).ConfigureAwait(false);
                await MemoryTestHelper.MutateAsync(store, b, 5000, () => bloom.SetAllocatedBytes(4096), ct).ConfigureAwait(false);
                Expect(store, b, 96 + 2 + 4096 + 128, "sketch");

                MemoryTimeSeriesValue ts = new MemoryTimeSeriesValue();
                MemoryEntry t = await MemoryTestHelper.PutAsync(store, c, "t", ts, null, null, null, 0, ct).ConfigureAwait(false);
                await MemoryTestHelper.MutateAsync(store, t, 5000, () => ts.SetSize(100, 2, 40, 1), ct).ConfigureAwait(false);
                Expect(store, t, 96 + 2 + 1600 + 128 + 40 + 96, "time series");
                Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "store total");
            }));

            cases.Add(Case("T-ACC-23", "Removing every container returns usage to zero (store-level FLUSHALL)", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++)
                    {
                        Container c = await DbTest.NewContainerAsync(meta, ct).ConfigureAwait(false);
                        MemoryContainer mc = store.GetContainer(c.Id)!;
                        ExtentWriteResult w = await WriteAsync(storage, StorageTestHelper.NewHeader(c.Id, c.Name, "s"), 70000, ct).ConfigureAwait(false);
                        await meta.Extents.CreateAsync(StringExtent(c.Id, "s", w), ct).ConfigureAwait(false);
                        MemoryHashValue hash = new MemoryHashValue();
                        hash.Set(Key("f"), Bytes("v"));
                        await MemoryTestHelper.PutAsync(store, mc, "h", hash, null, new List<string> { "x" }, null, 0, ct).ConfigureAwait(false);
                    }
                    Check.True(store.Accountant.UsedBytes > 0, "charged");
                    foreach (MemoryContainer mc in store.GetContainers()) await store.DeleteContainerAsync(mc.Id, ct).ConfigureAwait(false);
                    Check.Equal(0L, store.Accountant.UsedBytes, "zero");
                    Check.Equal(0L, store.Accountant.EntryBytes, "no entry bytes");
                    Check.Equal(0L, store.Accountant.StagedBytes, "no staged bytes");
                }
            }));

            cases.Add(Case("T-ACC-24", "Per-container and per-type totals", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryContainer a = MemoryTestHelper.NewContainer(store);
                    MemoryContainer b = MemoryTestHelper.NewContainer(store);
                    MemoryEntry s1 = await MemoryTestHelper.PutAsync(store, a, "s", new MemoryStringValue(100), null, null, null, 0, ct).ConfigureAwait(false);
                    MemorySetValue set = new MemorySetValue();
                    set.Add(Key("m"));
                    MemoryEntry s2 = await MemoryTestHelper.PutAsync(store, a, "set", set, null, null, null, 0, ct).ConfigureAwait(false);
                    MemoryEntry s3 = await MemoryTestHelper.PutAsync(store, b, "s", new MemoryStringValue(50), null, null, null, 0, ct).ConfigureAwait(false);
                    Check.Equal(s1.AccountedBytes + s2.AccountedBytes, a.AccountedBytes, "container a");
                    Check.Equal(s3.AccountedBytes, b.AccountedBytes, "container b");
                    Check.Equal(s1.AccountedBytes + s3.AccountedBytes, store.Accountant.GetTypeBytes(ValueTypeEnum.String), "strings");
                    Check.Equal(s2.AccountedBytes, store.Accountant.GetTypeBytes(ValueTypeEnum.Set), "sets");
                    await MemoryTestHelper.MutateAsync(store, s2, 100, () => set.Add(Key("more")), ct).ConfigureAwait(false);
                    Check.Equal(s1.AccountedBytes + s2.AccountedBytes, a.AccountedBytes, "container a after a mutation");
                    Check.Equal(s2.AccountedBytes, store.Accountant.GetTypeBytes(ValueTypeEnum.Set), "sets after a mutation");
                }
            }));

            cases.Add(Case("T-ACC-25", "200 concurrent mixed writers match a recount", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    List<Task> writers = new List<Task>();
                    for (int w = 0; w < 200; w++)
                    {
                        int writer = w;
                        writers.Add(Task.Run(async () =>
                        {
                            Random random = new Random(writer);
                            for (int i = 0; i < 50; i++)
                            {
                                string key = "k" + random.Next(40);
                                int op = random.Next(4);
                                if (op == 0)
                                {
                                    await MemoryTestHelper.PutAsync(store, c, key, new MemoryStringValue(random.Next(1, 100000)), null, null, null, 0, ct).ConfigureAwait(false);
                                }
                                else if (op == 1)
                                {
                                    MemorySetValue set = new MemorySetValue();
                                    for (int m = 0; m < random.Next(1, 20); m++) set.Add(Key("m" + m));
                                    await MemoryTestHelper.PutAsync(store, c, key, set, null, null, null, 0, ct).ConfigureAwait(false);
                                }
                                else if (op == 2)
                                {
                                    await MutateAnyAsync(store, c, key, random, ct).ConfigureAwait(false);
                                }
                                else
                                {
                                    await RemoveAsync(store, c, key, ct).ConfigureAwait(false);
                                }
                            }
                        }, ct));
                    }
                    await Task.WhenAll(writers).ConfigureAwait(false);
                    long recount = MemoryTestHelper.RecountEntryBytes(store);
                    Check.Equal(recount, store.Accountant.EntryBytes, "entry bytes");
                    Check.Equal(recount, store.Accountant.UsedBytes, "used bytes");
                    Check.Equal(recount, c.AccountedBytes, "container");
                }
            }));

            cases.Add(Case("T-ACC-26", "Failed writes change nothing", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    MemoryHashValue hash = new MemoryHashValue();
                    MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "h", hash, null, null, null, 0, ct).ConfigureAwait(false);
                    await MemoryTestHelper.PutAsync(store, c, "big", new MemoryStringValue(15L * 1024 * 1024), null, null, null, 0, ct).ConfigureAwait(false);
                    long used = store.Accountant.UsedBytes;

                    await Check.ThrowsAsync<InsufficientStorageException>(() => MemoryTestHelper.PutAsync(store, c, "more", new MemoryStringValue(2L * 1024 * 1024), null, null, null, 0, ct), "insert refused").ConfigureAwait(false);
                    Check.Equal(used, store.Accountant.UsedBytes, "unchanged after the refused insert");
                    Check.False(MemoryTestHelper.Has(store, c, "more"), "no entry");

                    await Check.ThrowsAsync<InsufficientStorageException>(() => MemoryTestHelper.MutateAsync(store, entry, 2L * 1024 * 1024, () => hash.Set(Key("f"), new byte[10]), ct), "mutation refused").ConfigureAwait(false);
                    Check.Equal(used, store.Accountant.UsedBytes, "unchanged after the refused mutation");
                    Check.Equal(0L, hash.MemberCount, "value untouched");
                    Check.Equal(2L, store.Statistics.OomRejections, "refusals counted");
                }
            }));

            cases.Add(Case("T-ACC-27", "MEMORY USAGE equals the entry's accounted bytes", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "s", "a string value");
                    await h.OkAsync("SET", "i", "12345");
                    await h.OkAsync("HSET", "h", "f1", "v1", "f2", "v2");
                    await h.OkAsync("HEXPIRE", "h", "100", "FIELDS", "1", "f1");
                    await h.OkAsync("RPUSH", "l", "a", "bb", "ccc");
                    await h.OkAsync("SADD", "t", "x", "y", "z");
                    await h.OkAsync("ZADD", "z", "1", "one", "2", "two");
                    await h.OkAsync("XADD", "x", "*", "field", "value");
                    await h.OkAsync("XGROUP", "CREATE", "x", "g", "0");
                    await h.OkAsync("PFADD", "p", "a", "b", "c");
                    foreach (string key in new string[] { "s", "i", "h", "l", "t", "z", "x", "p" })
                    {
                        MemoryEntry entry = h.Entry(key)!;
                        CommandReply usage = await h.OkAsync("MEMORY", "USAGE", key);
                        Check.Equal(entry.AccountedBytes, usage.Integer, "MEMORY USAGE " + key);
                    }

                    Check.True((await h.RunAsync("MEMORY", "USAGE", "missing")).IsNull, "nil for a missing key");
                    Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "accounting exact after engine writes");
                }
            }));
            cases.Add(Case("T-ACC-28", "INFO memory reports the accountant", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    MemoryStore store = MemoryRespServer.Store(server);
                    for (int i = 0; i < 100; i++) await px.CommandAsync("SET", "acc28:" + i, new string('x', 1000)).ConfigureAwait(false);
                    string info = MemoryRespServer.Payload(await px.CommandAsync("INFO", "memory").ConfigureAwait(false));
                    long used = Int64.Parse(MemoryRespServer.Field(info, "used_memory") ?? "-1", CultureInfo.InvariantCulture);
                    Check.Equal(store.Accountant.UsedBytes, used, "used_memory is the accountant's figure");
                    Check.True(used >= 100 * 1000, "the values are counted");
                    Check.Equal(store.Accountant.EntryBytes.ToString(CultureInfo.InvariantCulture), MemoryRespServer.Field(info, "used_memory_dataset"), "dataset");
                    Check.Equal(store.MaxMemoryBytes.ToString(CultureInfo.InvariantCulture), MemoryRespServer.Field(info, "maxmemory"), "maxmemory");
                    Check.Equal("noeviction", MemoryRespServer.Field(info, "maxmemory_policy"), "policy");
                    Check.Equal("100", MemoryRespServer.Field(info, "pepperx_memory_keys"), "keys");
                }
            }));

            cases.Add(Case("T-ACC-29", "Request history is not counted against the limit", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    for (int i = 0; i < 2000; i++)
                    {
                        await meta.RequestHistory.CreateAsync(new RequestHistoryEntry
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Method = "GET",
                            Path = "/x",
                            RequestBody = new string('b', 1000),
                            StatusCode = 200
                        }, ct).ConfigureAwait(false);
                    }
                    Check.Equal(0L, store.Accountant.UsedBytes, "nothing charged");
                }
            }));

            cases.Add(SoakCase());

            return new TestSuiteDescriptor(Suite, "Memory accounting (T-ACC)", cases);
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

        private static TestCaseDescriptor StoreCase(string id, string name, Func<MemoryStore, MemoryContainer, CancellationToken, Task> body)
        {
            return Case(id, name, async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await body(store, c, ct).ConfigureAwait(false);
                    Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.EntryBytes, "recount");
                }
            });
        }

        private static TestCaseDescriptor SizedCase(string id, ValueTypeEnum type, Func<int, SizedValue> build)
        {
            return StoreCase(id, type + " at 1, 100, and 10,000 members is charged exactly", async (store, c, ct) =>
            {
                int[] counts = new int[] { 1, 100, 10000 };
                foreach (int n in counts)
                {
                    SizedValue sized = build(n);
                    string key = "k" + n;
                    MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, key, sized.Value, null, null, null, 0, ct).ConfigureAwait(false);
                    Check.Equal(type, entry.ValueType, "type");
                    Check.Equal((long)n, sized.Value.MemberCount, "members at " + n);
                    Check.Equal(96 + (2L * key.Length) + sized.ExpectedValueBytes, entry.AccountedBytes, "entry at " + n);
                }
                Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "used");
            });
        }

        private static TestCaseDescriptor SoakCase()
        {
            const string name = "Soak keeps the heap within 1.6 times accounted bytes plus baseline";
            string? seconds = Environment.GetEnvironmentVariable("PEPPERX_SOAK_SECONDS");
            int duration;
            if (String.IsNullOrEmpty(seconds) || !Int32.TryParse(seconds, out duration) || duration < 1)
            {
                return new TestCaseDescriptor(Suite, "T-ACC-30", "T-ACC-30: " + name, _ => Task.CompletedTask,
                    skipReason: "Soak case: set PEPPERX_SOAK_SECONDS (300 for the catalog's 5 minutes) to run it");
            }

            return Case("T-ACC-30", name, async ct =>
            {
                long baseline = HeapAfterFullCollection();
                using (MemoryStore store = MemoryTestHelper.NewStore(64L * 1024 * 1024, "allkeys-lru"))
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                    Container c = await DbTest.NewContainerAsync(meta, ct).ConfigureAwait(false);
                    MemoryContainer mc = store.GetContainer(c.Id)!;
                    Stopwatch watch = Stopwatch.StartNew();
                    Random random = new Random(7);
                    long worstRatioCheck = 0;
                    int round = 0;
                    while (watch.Elapsed.TotalSeconds < duration)
                    {
                        string key = "k" + random.Next(2000);
                        ExtentWriteResult w = await WriteAsync(storage, StorageTestHelper.NewHeader(c.Id, c.Name, key), random.Next(1, 200000), ct).ConfigureAwait(false);
                        await meta.Extents.ReplaceAsync(StringExtent(c.Id, key, w), ct).ConfigureAwait(false);
                        foreach (Extent tomb in await meta.Extents.ListDeletingAsync(100, ct).ConfigureAwait(false))
                        {
                            await storage.DeleteAsync(tomb.StorageLocation, ct).ConfigureAwait(false);
                            await meta.Extents.PurgeAsync(tomb.Id, ct).ConfigureAwait(false);
                        }
                        MemoryHashValue hash = new MemoryHashValue();
                        for (int f = 0; f < random.Next(1, 200); f++) hash.Set(Key("f" + f), Bytes("value" + f));
                        await MemoryTestHelper.PutAsync(store, mc, "h" + random.Next(2000), hash, null, null, null, 0, ct).ConfigureAwait(false);

                        if (++round % 2000 == 0)
                        {
                            long heap = HeapAfterFullCollection();
                            long allowed = (long)(store.Accountant.UsedBytes * 1.6) + baseline;
                            Check.True(heap <= allowed, "heap " + heap + " within " + allowed + " (accounted " + store.Accountant.UsedBytes + ")");
                            worstRatioCheck++;
                        }
                    }
                    Check.True(worstRatioCheck > 0, "checked at least once");
                }
            });
        }

        private static long HeapAfterFullCollection()
        {
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            return GC.GetGCMemoryInfo(GCKind.FullBlocking).HeapSizeBytes;
        }

        private static async Task MutateAnyAsync(MemoryStore store, MemoryContainer c, string key, Random random, CancellationToken ct)
        {
            int stripe = store.Locks.GetStripe(c.Id, key);
            await store.Locks.WaitAsync(stripe, ct).ConfigureAwait(false);
            try
            {
                MemoryEntry? entry = store.GetEntryForWrite(c, key);
                if (entry == null || !(entry.Value is MemorySetValue)) return;
                MemorySetValue set = (MemorySetValue)entry.Value;
                long reserved = store.ReserveBytes(200);
                if (random.Next(2) == 0) set.Add(Key("x" + random.Next(100)));
                else set.Remove(Key("m" + random.Next(20)));
                store.ApplyEntryDelta(entry, reserved);
            }
            finally
            {
                store.Locks.Release(stripe);
            }
        }

        private static async Task RemoveAsync(MemoryStore store, MemoryContainer c, string key, CancellationToken ct)
        {
            int stripe = store.Locks.GetStripe(c.Id, key);
            await store.Locks.WaitAsync(stripe, ct).ConfigureAwait(false);
            try
            {
                MemoryEntry? entry = store.GetEntryForWrite(c, key);
                if (entry != null) store.RemoveEntry(c, entry, MemoryRemovalReasonEnum.Deleted, true, true);
            }
            finally
            {
                store.Locks.Release(stripe);
            }
        }

        private static void Expect(MemoryStore store, MemoryEntry entry, long expected, string step)
        {
            Check.Equal(expected, entry.AccountedBytes, step + ": entry");
            Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, step + ": store");
        }

        private static async Task<ExtentWriteResult> WriteAsync(IExtentStorageDriver driver, ExtentHeader header, int size, CancellationToken ct)
        {
            using (MemoryStream ms = new MemoryStream(MemoryTestHelper.Pattern(size)))
            {
                return await driver.WriteAsync(header, ms, ct).ConfigureAwait(false);
            }
        }

        private static Extent StringExtent(string containerId, string key, ExtentWriteResult written)
        {
            Extent extent = DbTest.MakeExtent(containerId, key, written.SizeBytes);
            extent.StorageDriver = StorageDriverTypeEnum.Memory;
            extent.StorageLocation = written.Location;
            extent.Sha256 = written.Sha256;
            return extent;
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

        #region Private-Classes

        private sealed class SizedValue
        {
            public MemoryValue Value { get; }

            public long ExpectedValueBytes { get; }

            public SizedValue(MemoryValue value, long expectedValueBytes)
            {
                Value = value;
                ExpectedValueBytes = expectedValueBytes;
            }
        }

        #endregion
    }
}
