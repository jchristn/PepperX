namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Memory;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using Touchstone.Core;

    /// <summary>
    /// T-EVI: Memory-mode admission and eviction at the store level. Values are 1 MB strings in a 16 MiB store,
    /// so sixteen fit and the seventeenth must evict (or be refused). Crafted-order cases sample every key
    /// (sample size 64), which makes LRU, LFU, and TTL choices exact.
    /// </summary>
    public static class MemoryEvictionSuite
    {
        private const string Suite = "MemoryEviction";
        private const long Mb = 1000000;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-EVI-01", "noeviction refuses growth over RESP with the Redis OOM error", async ct =>
            {
                await using (FullServer full = await MemoryProtocolCases.FullServerAsync(ct))
                using (StackExchange.Redis.ConnectionMultiplexer redis = await MemoryProtocolCases.RedisAsync(full.Server))
                {
                    string? error = null;
                    try
                    {
                        await redis.GetDatabase(0).StringSetAsync("oom", new string('y', 1024 * 1024));
                    }
                    catch (StackExchange.Redis.RedisServerException ex)
                    {
                        error = ex.Message;
                    }

                    Check.Equal("OOM command not allowed when used memory > 'maxmemory'.", error, "the Redis OOM error");
                }
            }));
            cases.Add(Case("T-EVI-02", "noeviction refuses growth over REST with 507", async ct =>
            {
                await using (FullServer full = await MemoryProtocolCases.FullServerAsync(ct))
                {
                    System.Net.Http.HttpResponseMessage response = await full.Server.Client.PutAsync("/v1.0/containers/" + full.Container + "/object?key=more", new System.Net.Http.StringContent(new string('z', 1024 * 1024)), ct);
                    string body = await response.Content.ReadAsStringAsync(ct);
                    Check.Equal(507, (int)response.StatusCode, "507");
                    Check.True(body.Contains("InsufficientStorage", StringComparison.Ordinal), "error code: " + body);
                    System.Net.Http.HttpResponseMessage read = await full.Server.Client.GetAsync("/v1.0/containers/" + full.Container + "/object?key=fill0", ct);
                    Check.Equal(200, (int)read.StatusCode, "reads still work at the limit");
                }
            }));
            cases.Add(Case("T-EVI-03", "noeviction refuses growth over S3 with 503 SlowDown", async ct =>
            {
                await using (FullServer full = await MemoryProtocolCases.FullServerAsync(ct))
                using (Amazon.S3.AmazonS3Client s3 = MemoryProtocolCases.S3(full.Server))
                {
                    KeyValuePair<System.Net.HttpStatusCode, string> status = await MemoryProtocolCases.S3StatusAsync(() => s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = full.Container, Key = "more", ContentBody = new string('z', 1024 * 1024) }, ct));
                    Check.Equal(System.Net.HttpStatusCode.ServiceUnavailable, status.Key, "503");
                    Check.Equal("SlowDown", status.Value, "SlowDown");
                }
            }));
            cases.Add(Case("T-EVI-04", "noeviction refuses growth over WebSockets", async ct =>
            {
                await using (FullServer full = await MemoryProtocolCases.FullServerAsync(ct))
                {
                    string data = Convert.ToBase64String(new byte[1024 * 1024]);
                    string request = "{\"RequestId\":\"w\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + full.Container + "\",\"Key\":\"more\",\"Body\":{\"ContentType\":\"application/octet-stream\",\"DataBase64\":\"" + data + "\"}}";
                    using (System.Text.Json.JsonDocument doc = await MemoryProtocolCases.WebsocketAsync(full.Server, request, ct))
                    {
                        Check.False(doc.RootElement.GetProperty("Success").GetBoolean(), "refused");
                        Check.Equal(507, doc.RootElement.GetProperty("StatusCode").GetInt32(), "507");
                        Check.Equal("InsufficientStorage", doc.RootElement.GetProperty("Error").GetProperty("Error").GetString(), "error code");
                    }
                }
            }));
            cases.Add(Case("T-EVI-05", "noeviction refuses growth over MCP", async ct =>
            {
                await using (FullServer full = await MemoryProtocolCases.FullServerAsync(ct))
                {
                    string data = Convert.ToBase64String(new byte[1024 * 1024]);
                    string body = await MemoryProtocolCases.McpAsync(full.Server, "pepperx_object_write", "{\"container\":\"" + full.Container + "\",\"key\":\"more\",\"dataBase64\":\"" + data + "\"}", ct);
                    Check.True(body.Contains("InsufficientStorage: OOM command not allowed", StringComparison.Ordinal) && body.Contains("\"isError\":true", StringComparison.Ordinal), "InsufficientStorage: " + (body.Length > 400 ? body.Substring(0, 400) : body));
                }
            }));

            cases.Add(Case("T-EVI-06", "Reads are allowed at the limit", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    await Check.ThrowsAsync<InsufficientStorageException>(() => PutMbAsync(store, c, "over", null, ct), "full").ConfigureAwait(false);
                    MemoryEntry? entry = await store.GetLiveEntryAsync(c, "k0", ct).ConfigureAwait(false);
                    Check.NotNull(entry, "read");
                    store.TouchEntry(entry!);
                }
            }));

            cases.Add(Case("T-EVI-07", "Deletes are allowed at the limit and make room", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction"))
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    Check.NotNull(await meta.Extents.MarkDeletingAsync(c.Id, "k3", ct).ConfigureAwait(false), "delete");
                    await PutMbAsync(store, c, "after", null, ct).ConfigureAwait(false);
                    Check.True(MemoryTestHelper.Has(store, c, "after"), "room made by the delete");
                }
            }));

            cases.Add(Case("T-EVI-08", "Shrinking writes are allowed at the limit", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    MemoryHashValue hash = new MemoryHashValue();
                    for (int i = 0; i < 100; i++) hash.Set(Key("f" + i), new byte[100]);
                    MemoryEntry entry = await MemoryTestHelper.PutAsync(store, c, "h", hash, null, null, null, 0, ct).ConfigureAwait(false);
                    await FillAsync(store, c, "k", 15, null, ct).ConfigureAwait(false);
                    while (true)
                    {
                        try
                        {
                            await MemoryTestHelper.PutAsync(store, c, "pad" + Guid.NewGuid().ToString("N"), new MemoryStringValue(50000), null, null, null, 0, ct).ConfigureAwait(false);
                        }
                        catch (InsufficientStorageException)
                        {
                            break;
                        }
                    }
                    long before = store.Accountant.UsedBytes;
                    long delta = await MemoryTestHelper.MutateAsync(store, entry, 0, () => hash.Remove(Key("f1")), ct).ConfigureAwait(false);
                    Check.True(delta < 0, "shrank");
                    Check.Equal(before + delta, store.Accountant.UsedBytes, "released");
                    await MemoryTestHelper.MutateAsync(store, entry, 0, () => hash.Set(Key("f2"), new byte[10]), ct).ConfigureAwait(false);
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "still under the limit");
                }
            }));

            cases.Add(Case("T-EVI-09", "denyoom commands are refused at the limit, others run", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(32L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    MemoryStore store = MemoryRespServer.Store(server);
                    string value = new string('v', 100000);
                    for (int i = 0; i < 200; i++) await px.CommandAsync("SET", "evi09:" + i, value).ConfigureAwait(false);
                    Check.True(store.Accountant.UsedBytes > 17L * 1024 * 1024, "filled past 16 MiB");
                    Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "maxmemory", "16mb").ConfigureAwait(false), "lower the limit below use");
                    const string Oom = "-OOM command not allowed when used memory > 'maxmemory'.\r\n";
                    Check.Equal(Oom, await px.CommandAsync("SET", "evi09:new", "x").ConfigureAwait(false), "SET is denyoom");
                    Check.Equal(Oom, await px.CommandAsync("APPEND", "evi09:0", "x").ConfigureAwait(false), "APPEND is denyoom");
                    Check.Equal(Oom, await px.CommandAsync("HSET", "evi09:h", "f", "v").ConfigureAwait(false), "HSET is denyoom");
                    Check.Equal(Oom, await px.CommandAsync("RPUSH", "evi09:l", "a").ConfigureAwait(false), "RPUSH is denyoom");
                    Check.Equal("+PONG\r\n", await px.CommandAsync("PING").ConfigureAwait(false), "PING runs");
                    Check.Equal("$100000\r\n" + value + "\r\n", await px.CommandAsync("GET", "evi09:1").ConfigureAwait(false), "GET runs");
                    Check.Equal(":1\r\n", await px.CommandAsync("EXISTS", "evi09:1").ConfigureAwait(false), "EXISTS runs");
                    Check.Equal(":1\r\n", await px.CommandAsync("EXPIRE", "evi09:2", "100").ConfigureAwait(false), "EXPIRE is not denyoom");
                    Check.True(store.Statistics.OomRejections >= 4, "rejections counted");
                    for (int i = 0; i < 200; i++) await px.CommandAsync("DEL", "evi09:" + i).ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await px.CommandAsync("SET", "evi09:new", "x").ConfigureAwait(false), "DEL freed room; SET runs again");
                }
            }));

            cases.Add(Case("T-EVI-10", "allkeys-lru evicts the least recently used keys", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru", 64, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    List<MemoryEntry> entries = new List<MemoryEntry>();
                    for (int i = 0; i < 16; i++)
                    {
                        entries.Add(await PutMbAsync(store, c, "k" + i, null, ct).ConfigureAwait(false));
                        clock.Advance(TimeSpan.FromSeconds(10));
                    }
                    for (int i = 8; i < 16; i++) store.TouchEntry(entries[i]);
                    clock.Advance(TimeSpan.FromSeconds(10));
                    for (int i = 0; i < 4; i++) await PutMbAsync(store, c, "new" + i, null, ct).ConfigureAwait(false);
                    for (int i = 0; i < 4; i++) Check.False(MemoryTestHelper.Has(store, c, "k" + i), "oldest k" + i + " evicted");
                    for (int i = 8; i < 16; i++) Check.True(MemoryTestHelper.Has(store, c, "k" + i), "recently used k" + i + " kept");
                    Check.Equal(4L, store.Statistics.EvictedKeys, "four evictions");
                }
            }));

            cases.Add(Case("T-EVI-11", "allkeys-lfu evicts the least frequently used keys", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lfu", 64, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    List<MemoryEntry> entries = await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    for (int i = 0; i < 16; i++)
                    {
                        if (i % 4 == 0) continue;
                        for (int t = 0; t < 30; t++) store.TouchEntry(entries[i]);
                    }
                    for (int i = 0; i < 4; i++)
                    {
                        // A new key starts at the initial counter like the cold ones; one access keeps it out of the way.
                        MemoryEntry added = await PutMbAsync(store, c, "new" + i, null, ct).ConfigureAwait(false);
                        store.TouchEntry(added);
                    }
                    for (int i = 0; i < 16; i += 4) Check.False(MemoryTestHelper.Has(store, c, "k" + i), "cold k" + i + " evicted");
                    for (int i = 0; i < 16; i++) if (i % 4 != 0) Check.True(MemoryTestHelper.Has(store, c, "k" + i), "hot k" + i + " kept");
                }
            }));

            cases.Add(Case("T-EVI-12", "allkeys-random evicts from every key until the write fits", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-random", 5, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "v", 8, clock.UtcNow.AddHours(1), ct).ConfigureAwait(false);
                    await FillAsync(store, c, "p", 8, null, ct).ConfigureAwait(false);
                    for (int i = 0; i < 40; i++) await PutMbAsync(store, c, "new" + i, null, ct).ConfigureAwait(false);
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "under the limit");
                    Check.Equal(40L, store.Statistics.EvictedKeys, "one eviction per write");
                    int survivors = 0;
                    for (int i = 0; i < 8; i++) if (MemoryTestHelper.Has(store, c, "p" + i) || MemoryTestHelper.Has(store, c, "v" + i)) survivors++;
                    Check.True(survivors < 16, "keys with and without a TTL are candidates");
                }
            }));

            cases.Add(Case("T-EVI-13", "LFU counters decay with idle minutes", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lfu", 64, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    MemoryEntry old = await MemoryTestHelper.PutAsync(store, c, "old", new MemoryStringValue(8 * Mb), null, null, null, 0, ct).ConfigureAwait(false);
                    for (int t = 0; t < 200; t++) store.TouchEntry(old);
                    uint hot = MemoryAccessClock.LfuCounter(old.LfuState);
                    Check.True(hot > 6, "counter grew to " + hot);
                    clock.Advance(TimeSpan.FromMinutes(hot + 5));
                    Check.Equal(0u, MemoryAccessClock.LfuDecrAndReturn(old.LfuState, clock.UnixTimeMilliseconds, store.LfuDecayMinutes), "decayed one per minute to zero");

                    MemoryEntry fresh = await MemoryTestHelper.PutAsync(store, c, "fresh", new MemoryStringValue(7 * Mb), null, null, null, 0, ct).ConfigureAwait(false);
                    store.TouchEntry(fresh);
                    await MemoryTestHelper.PutAsync(store, c, "third", new MemoryStringValue(2 * Mb), null, null, null, 0, ct).ConfigureAwait(false);
                    Check.False(MemoryTestHelper.Has(store, c, "old"), "the decayed key was evicted");
                    Check.True(MemoryTestHelper.Has(store, c, "fresh"), "the recently used key stayed");
                }
            }));

            string[] volatilePolicies = new string[] { "volatile-lru", "volatile-lfu", "volatile-random", "volatile-ttl" };
            for (int p = 0; p < volatilePolicies.Length; p++)
            {
                string policy = volatilePolicies[p];
                cases.Add(Case("T-EVI-" + (14 + p), policy + " evicts only keys with a TTL", async ct =>
                {
                    ManualMemoryClock clock = new ManualMemoryClock();
                    using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, policy, 5, clock))
                    {
                        MemoryContainer c = MemoryTestHelper.NewContainer(store);
                        await FillAsync(store, c, "p", 8, null, ct).ConfigureAwait(false);
                        await FillAsync(store, c, "v", 8, clock.UtcNow.AddHours(1), ct).ConfigureAwait(false);
                        for (int i = 0; i < 6; i++) await PutMbAsync(store, c, "new" + i, null, ct).ConfigureAwait(false);
                        for (int i = 0; i < 8; i++) Check.True(MemoryTestHelper.Has(store, c, "p" + i), "persistent p" + i + " kept");
                        Check.Equal(6L, store.Statistics.EvictedKeys, "six volatile keys evicted");
                    }
                }));
            }

            for (int p = 0; p < volatilePolicies.Length; p++)
            {
                string policy = volatilePolicies[p];
                cases.Add(Case("T-EVI-" + (18 + p), policy + " with no TTL keys behaves as noeviction", async ct =>
                {
                    using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, policy))
                    {
                        MemoryContainer c = MemoryTestHelper.NewContainer(store);
                        await FillAsync(store, c, "p", 16, null, ct).ConfigureAwait(false);
                        long used = store.Accountant.UsedBytes;
                        await Check.ThrowsAsync<InsufficientStorageException>(() => PutMbAsync(store, c, "over", null, ct), "refused").ConfigureAwait(false);
                        Check.Equal(used, store.Accountant.UsedBytes, "unchanged");
                        Check.Equal(0L, store.Statistics.EvictedKeys, "nothing evicted");
                        Check.Equal(1L, store.Statistics.OomRejections, "refusal counted");
                    }
                }));
            }

            cases.Add(Case("T-EVI-22", "volatile-ttl evicts the nearest expiry first", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "volatile-ttl", 64, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    int[] order = new int[] { 9, 3, 14, 0, 7, 12, 1, 5, 15, 2, 11, 6, 10, 4, 13, 8 };
                    foreach (int i in order) await PutMbAsync(store, c, "k" + i, clock.UtcNow.AddSeconds(100 + (i * 10)), ct).ConfigureAwait(false);
                    for (int n = 0; n < 3; n++) await PutMbAsync(store, c, "new" + n, null, ct).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) Check.False(MemoryTestHelper.Has(store, c, "k" + i), "k" + i + " (nearest expiry) evicted");
                    for (int i = 3; i < 16; i++) Check.True(MemoryTestHelper.Has(store, c, "k" + i), "k" + i + " kept");
                }
            }));

            cases.Add(Case("T-EVI-23", "The limit is global across containers", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru", 64, clock))
                {
                    MemoryContainer a = MemoryTestHelper.NewContainer(store);
                    MemoryContainer b = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, a, "a", 8, null, ct).ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(30));
                    await FillAsync(store, b, "b", 8, null, ct).ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(30));
                    for (int i = 0; i < 3; i++) await PutMbAsync(store, b, "more" + i, null, ct).ConfigureAwait(false);
                    Check.Equal(5L, a.EntryCount, "container a lost its three oldest keys to writes in b");
                    Check.Equal(11L, b.EntryCount, "container b grew");
                }
            }));

            cases.Add(Case("T-EVI-24", "Eviction raises EntryRemoved with reason Evicted and updates the container", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-random"))
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = new ConcurrentQueue<MemoryEntryRemovedEventArgs>();
                    store.EntryRemoved += (sender, args) => removed.Enqueue(args);
                    await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    await PutMbAsync(store, c, "new", null, ct).ConfigureAwait(false);
                    MemoryEntryRemovedEventArgs args;
                    Check.True(removed.TryDequeue(out args!), "event raised");
                    Check.Equal(MemoryRemovalReasonEnum.Evicted, args.Reason, "reason");
                    Check.Equal(c.Id, args.ContainerId, "container");
                    Check.True(args.ReleasedBytes > Mb, "released bytes");
                    Check.True(await meta.Extents.ReadActiveAsync(c.Id, args.Key, ct).ConfigureAwait(false) == null, "evicted key is gone");
                    Check.True(await meta.Extents.ReadByIdAsync(args.ExtentId, ct).ConfigureAwait(false) == null, "no tombstone left behind");
                    Container? model = await meta.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                    Check.Equal(16L, model!.ObjectCount, "counters follow eviction");
                    Check.True(removed.IsEmpty, "one event per eviction");
                }
            }));

            cases.Add(Case("T-EVI-25", "Eviction publishes Deleted with reason Evicted and the evicted keyspace notification", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(16L * 1024 * 1024, "allkeys-lru", ct).ConfigureAwait(false))
                await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(server.RespPort, 4, "KEe", ct).ConfigureAwait(false))
                {
                    ConcurrentQueue<ObjectEvent> deleted = new ConcurrentQueue<ObjectEvent>();
                    Action<ObjectEvent> observer = e =>
                    {
                        if (e.EventType == ObjectEventTypeEnum.Deleted) deleted.Enqueue(e);
                    };
                    server.Server.Events!.AddObserver(observer);
                    try
                    {
                        string mb = new string('x', 1024 * 1024);
                        for (int i = 0; i < 40; i++) await probe.Commands.CommandAsync("SET", "k" + i, mb).ConfigureAwait(false);
                        List<string> seen = await probe.WaitForAsync("KE evicted k0", TimeSpan.FromSeconds(30)).ConfigureAwait(false);
                        Check.True(seen.Contains("KS k0 evicted") && seen.Contains("KE evicted k0"), "evicted notification: " + String.Join(", ", seen));
                        Check.True(await TestWait.UntilAsync(() => !deleted.IsEmpty, ct).ConfigureAwait(false), "Deleted published");
                        foreach (ObjectEvent e in deleted)
                        {
                            Check.Equal("Evicted", e.Reason, "reason");
                            Check.Equal("evicted", e.Command, "command");
                        }
                    }
                    finally
                    {
                        server.Server.Events!.RemoveObserver(observer);
                    }
                }
            }));

            cases.Add(Case("T-EVI-26", "Statistics count evictions, passes, and refusals, and reset", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) await PutMbAsync(store, c, "n" + i, null, ct).ConfigureAwait(false);
                    await Check.ThrowsAsync<InsufficientStorageException>(() => MemoryTestHelper.PutAsync(store, c, "huge", new MemoryStringValue(20 * Mb), null, null, null, 0, ct), "larger than the limit").ConfigureAwait(false);
                    Check.Equal(3L, store.Statistics.EvictedKeys, "evicted keys");
                    Check.True(store.Statistics.EvictedBytes > 3 * Mb, "evicted bytes");
                    Check.Equal(3L, store.Statistics.EvictionPasses, "passes");
                    Check.Equal(1L, store.Statistics.OomRejections, "refusals");
                    store.Statistics.Reset();
                    Check.Equal(0L, store.Statistics.EvictedKeys + store.Statistics.EvictionPasses + store.Statistics.OomRejections, "reset");
                }
            }));

            cases.Add(Case("T-EVI-27", "Eviction telemetry (pepperx.memory.evictions by policy)", async ct =>
            {
                using (TelemetryCapture capture = new TelemetryCapture())
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lfu"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    for (int i = 0; i < 2; i++) await PutMbAsync(store, c, "n" + i, null, ct).ConfigureAwait(false);
                    await Check.ThrowsAsync<InsufficientStorageException>(() => MemoryTestHelper.PutAsync(store, c, "huge", new MemoryStringValue(20 * Mb), null, null, null, 0, ct), "larger than the limit").ConfigureAwait(false);

                    Check.True(capture.Sum("pepperx.memory.evictions", "pepperx.eviction_policy", "allkeys-lfu") >= 2, "evictions by policy");
                    Check.True(capture.Sum("pepperx.memory.evicted_bytes", "pepperx.eviction_policy", "allkeys-lfu") > 2 * Mb, "evicted bytes by policy");
                    Check.True(capture.Sum("pepperx.memory.oom_rejections") >= 1, "OOM refusal counted");
                    Check.Equal("{key}", capture.Instrument("pepperx.memory.evictions")!.Unit, "unit");
                    Check.True(capture.Spans.Any(span => span.OperationName == "memory.eviction" && (span.GetTagItem("pepperx.eviction_policy") as string) == "allkeys-lfu"), "an eviction pass span");
                }
            }));

            cases.Add(Case("T-EVI-28", "Lowering the limit evicts in the background (allkeys family)", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(32L * 1024 * 1024, "allkeys-lru"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 30, null, ct).ConfigureAwait(false);
                    store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = MemoryTestHelper.SixteenMiB, EvictionPolicy = "allkeys-lru" });
                    await WaitAsync(store.Evictor.BackgroundTask, ct).ConfigureAwait(false);
                    Check.True(store.Accountant.UsedBytes <= MemoryTestHelper.SixteenMiB, "back under the new limit");
                    Check.Equal(14L, store.Statistics.EvictedKeys, "evicted down to sixteen keys");
                }
            }));

            cases.Add(Case("T-EVI-29", "Lowering the limit under volatile and noeviction policies", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(32L * 1024 * 1024, "volatile-lru", 5, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "p", 20, null, ct).ConfigureAwait(false);
                    await FillAsync(store, c, "v", 10, clock.UtcNow.AddHours(1), ct).ConfigureAwait(false);
                    store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = MemoryTestHelper.SixteenMiB, EvictionPolicy = "volatile-lru" });
                    await WaitAsync(store.Evictor.BackgroundTask, ct).ConfigureAwait(false);
                    Check.Equal(10L, store.Statistics.EvictedKeys, "every volatile key evicted");
                    Check.Equal(20L, c.EntryCount, "persistent keys kept");
                    Check.True(store.Accountant.UsedBytes > store.MaxMemoryBytes, "still over: nothing else may be evicted");
                    await Check.ThrowsAsync<InsufficientStorageException>(() => PutMbAsync(store, c, "grow", null, ct), "growth refused while over").ConfigureAwait(false);

                    store.ApplySettings(new MemoryStorageSettings { MaxMemoryBytes = MemoryTestHelper.SixteenMiB, EvictionPolicy = "noeviction" });
                    await WaitAsync(store.Evictor.BackgroundTask, ct).ConfigureAwait(false);
                    Check.Equal(20L, c.EntryCount, "noeviction evicts nothing");
                }
            }));

            cases.Add(Case("T-EVI-30", "CONFIG SET maxmemory-policy changes the policy live", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    MemoryStore store = MemoryRespServer.Store(server);
                    string value = new string('v', 100000);
                    for (int i = 0; i < 200; i++) await px.CommandAsync("SET", "evi30:" + i, value).ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "maxmemory", "16mb").ConfigureAwait(false), "lower the limit");
                    Check.True((await px.CommandAsync("SET", "evi30:x", "1").ConfigureAwait(false)).StartsWith("-OOM", StringComparison.Ordinal), "noeviction refuses");
                    Check.Equal(0L, store.Statistics.EvictedKeys, "nothing evicted yet");
                    Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "maxmemory-policy", "ALLKEYS-LRU").ConfigureAwait(false), "policy set (case-insensitive)");
                    Check.Equal("*2\r\n$16\r\nmaxmemory-policy\r\n$11\r\nallkeys-lru\r\n", await px.CommandAsync("CONFIG", "GET", "maxmemory-policy").ConfigureAwait(false), "reported by its Redis name");
                    Check.Equal("+OK\r\n", await px.CommandAsync("SET", "evi30:x", "1").ConfigureAwait(false), "allkeys-lru makes room");
                    Check.True(store.Statistics.EvictedKeys > 0, "keys were evicted");
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "under the limit");
                    string bad = await px.CommandAsync("CONFIG", "SET", "maxmemory-policy", "sometimes").ConfigureAwait(false);
                    Check.True(bad.StartsWith("-ERR CONFIG SET failed (possibly related to argument 'maxmemory-policy') - ", StringComparison.Ordinal), "unknown policy: " + bad);
                    Check.Equal("*2\r\n$16\r\nmaxmemory-policy\r\n$11\r\nallkeys-lru\r\n", await px.CommandAsync("CONFIG", "GET", "maxmemory-policy").ConfigureAwait(false), "unchanged");
                }
            }));

            cases.Add(Case("T-EVI-31", "CONFIG SET maxmemory accepts units (kb, mb, gb)", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(64L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    MemoryStore store = MemoryRespServer.Store(server);
                    string[] inputs = new string[] { "20mb", "20MB", "30000kb", "1gb", "100m", "50000000", "2g", "40000k" };
                    long[] expected = new long[] { 20L * 1024 * 1024, 20L * 1024 * 1024, 30000L * 1024, 1024L * 1024 * 1024, 100000000L, 50000000L, 2000000000L, 40000000L };
                    for (int i = 0; i < inputs.Length; i++)
                    {
                        Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "maxmemory", inputs[i]).ConfigureAwait(false), "set " + inputs[i]);
                        Check.Equal(expected[i], store.MaxMemoryBytes, "applied " + inputs[i]);
                        string reply = await px.CommandAsync("CONFIG", "GET", "maxmemory").ConfigureAwait(false);
                        Check.True(reply.EndsWith("\r\n" + expected[i].ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n", StringComparison.Ordinal), "reported " + inputs[i] + ": " + reply);
                    }
                    Check.Equal("-ERR CONFIG SET failed (possibly related to argument 'maxmemory') - argument must be a memory value\r\n", await px.CommandAsync("CONFIG", "SET", "maxmemory", "12xb").ConfigureAwait(false), "bad unit");
                    Check.Equal(40000000L, store.MaxMemoryBytes, "unchanged by a bad value");
                }
            }));

            cases.Add(Case("T-EVI-32", "A value larger than the limit is refused without evicting anything", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru"))
                {
                    MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 10, null, ct).ConfigureAwait(false);
                    long used = store.Accountant.UsedBytes;
                    using (MemoryStream body = new MemoryStream(new byte[17 * 1024 * 1024]))
                    {
                        await Check.ThrowsAsync<InsufficientStorageException>(() => storage.WriteAsync(StorageTestHelper.NewHeader(c.Id, "n", "big"), body, ct), "payload refused").ConfigureAwait(false);
                    }
                    await Check.ThrowsAsync<InsufficientStorageException>(() => MemoryTestHelper.PutAsync(store, c, "huge", new MemoryStringValue(17L * 1024 * 1024), null, null, null, 0, ct), "entry refused").ConfigureAwait(false);
                    Check.Equal(0L, store.Statistics.EvictedKeys, "nothing evicted");
                    Check.Equal(used, store.Accountant.UsedBytes, "unchanged");
                }
            }));

            cases.Add(Case("T-EVI-33", "A slow reader of an evicted key reads the whole value", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru", 64))
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                    Container model = await DbTest.NewContainerAsync(meta, ct).ConfigureAwait(false);
                    MemoryContainer c = store.GetContainer(model.Id)!;
                    byte[] data = MemoryTestHelper.Pattern(3 * 1024 * 1024);
                    ExtentWriteResult written;
                    using (MemoryStream body = new MemoryStream(data))
                    {
                        written = await storage.WriteAsync(StorageTestHelper.NewHeader(c.Id, model.Name, "slow"), body, ct).ConfigureAwait(false);
                    }
                    Extent extent = DbTest.MakeExtent(c.Id, "slow", written.SizeBytes);
                    extent.StorageDriver = StorageDriverTypeEnum.Memory;
                    extent.StorageLocation = written.Location;
                    await meta.Extents.CreateAsync(extent, ct).ConfigureAwait(false);

                    using (ExtentPayloadStream reader = await storage.OpenReadAsync(written.Location, false, ct).ConfigureAwait(false))
                    {
                        byte[] read = new byte[data.Length];
                        int first = await reader.ReadAsync(read, 0, 1024 * 1024, ct).ConfigureAwait(false);
                        for (int i = 0; i < 14; i++) await PutMbAsync(store, c, "fill" + i, null, ct).ConfigureAwait(false);
                        Check.False(MemoryTestHelper.Has(store, c, "slow"), "evicted mid-read");
                        int total = first;
                        while (total < read.Length)
                        {
                            int n = await reader.ReadAsync(read, total, read.Length - total, ct).ConfigureAwait(false);
                            if (n == 0) break;
                            total += n;
                        }
                        Check.Equal(data.Length, total, "every byte");
                        Check.True(data.AsSpan().SequenceEqual(read), "same bytes");
                    }
                }
            }));

            cases.Add(Case("T-EVI-34", "Keys whose stripes are held (as by a running EXEC) are never evicted", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru", 64, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    for (int i = 0; i < 16; i++)
                    {
                        await PutMbAsync(store, c, "k" + i, null, ct).ConfigureAwait(false);
                        clock.Advance(TimeSpan.FromSeconds(5));
                    }
                    List<string> held = new List<string> { "k0", "k1", "k2" };
                    int[] stripes = store.Locks.GetOrderedStripes(c.Id, held);
                    await store.Locks.WaitAllAsync(stripes, ct).ConfigureAwait(false);
                    try
                    {
                        await Task.Run(async () =>
                        {
                            for (int i = 0; i < 3; i++) await PutMbAsync(store, c, "new" + i, null, ct).ConfigureAwait(false);
                        }, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        store.Locks.ReleaseAll(stripes);
                    }
                    foreach (string key in held) Check.True(MemoryTestHelper.Has(store, c, key), key + " kept while held");
                    Check.Equal(3L, store.Statistics.EvictedKeys, "others evicted instead");
                }
            }));

            cases.Add(Case("T-EVI-35", "200 concurrent writers never take usage over the limit", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-random"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    int stop = 0;
                    long worst = 0;
                    Task sampler = Task.Run(() =>
                    {
                        while (Volatile.Read(ref stop) == 0)
                        {
                            long used = store.Accountant.UsedBytes;
                            if (used > Interlocked.Read(ref worst)) Interlocked.Exchange(ref worst, used);
                        }
                    }, ct);
                    List<Task> writers = new List<Task>();
                    for (int w = 0; w < 200; w++)
                    {
                        int writer = w;
                        writers.Add(Task.Run(async () =>
                        {
                            Random random = new Random(writer);
                            for (int i = 0; i < 25; i++)
                            {
                                try
                                {
                                    await MemoryTestHelper.PutAsync(store, c, "w" + writer + "-" + random.Next(10), new MemoryStringValue(random.Next(10000, 400000)), null, null, null, 0, ct).ConfigureAwait(false);
                                }
                                catch (InsufficientStorageException)
                                {
                                    // Under contention a pass can find only busy stripes; a refusal is allowed, overshoot is not.
                                }
                            }
                        }, ct));
                    }
                    await Task.WhenAll(writers).ConfigureAwait(false);
                    Volatile.Write(ref stop, 1);
                    await sampler.ConfigureAwait(false);
                    Check.True(Interlocked.Read(ref worst) <= store.MaxMemoryBytes, "peak " + worst + " within the limit");
                    Check.True(store.Statistics.EvictedKeys > 0, "evicted along the way");
                    Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "recount");
                }
            }));

            cases.Add(Case("T-EVI-36", "No deadlock between multi-key lock holders and eviction", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru"))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    List<Task> workers = new List<Task>();
                    for (int w = 0; w < 32; w++)
                    {
                        int worker = w;
                        workers.Add(Task.Run(async () =>
                        {
                            Random random = new Random(worker);
                            for (int i = 0; i < 40; i++)
                            {
                                List<string> keys = new List<string> { "m" + random.Next(30), "m" + random.Next(30), "m" + random.Next(30) };
                                int[] stripes = store.Locks.GetOrderedStripes(c.Id, keys);
                                await store.Locks.WaitAllAsync(stripes, ct).ConfigureAwait(false);
                                try
                                {
                                    foreach (string key in keys)
                                    {
                                        MemoryEntry? existing = store.GetEntryForWrite(c, key);
                                        if (existing != null) store.RemoveEntry(c, existing, MemoryRemovalReasonEnum.Deleted, true, true);
                                        Extent md = DbTest.MakeExtent(c.Id, key, 300000);
                                        try
                                        {
                                            store.InsertEntry(c, md, new MemoryStringValue(300000), 0, 0);
                                        }
                                        catch (InsufficientStorageException)
                                        {
                                            // Every candidate may be held by another worker; refusal is fine, hanging is not.
                                        }
                                    }
                                }
                                finally
                                {
                                    store.Locks.ReleaseAll(stripes);
                                }
                            }
                        }, ct));
                    }
                    Task all = Task.WhenAll(workers);
                    Task finished = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(30), ct)).ConfigureAwait(false);
                    Check.True(finished == all, "finished without deadlock");
                    await all.ConfigureAwait(false);
                    Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes, "within the limit");
                }
            }));

            cases.Add(Case("T-EVI-37", "OBJECT FREQ per policy", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore(policy: "allkeys-lfu"))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "k", "v");
                    long before = (await h.OkAsync("OBJECT", "FREQ", "k")).Integer;
                    for (int i = 0; i < 200; i++) await h.OkAsync("GET", "k");
                    long after = (await h.OkAsync("OBJECT", "FREQ", "k")).Integer;
                    Check.True(after > before, "the LFU counter grows with access: " + before + " to " + after);
                }

                foreach (string policy in new string[] { "noeviction", "allkeys-lru", "volatile-ttl" })
                {
                    using (MemoryStore store = TestTarget.NewStore(policy: policy))
                    using (EngineHarness h = new EngineHarness(store))
                    {
                        await h.OkAsync("SET", "k", "v");
                        CommandReply reply = await h.RunAsync("OBJECT", "FREQ", "k");
                        Check.True(reply.IsError && EngineHarness.Text(reply).Contains("An LFU maxmemory policy is not selected", StringComparison.Ordinal), policy + ": " + EngineHarness.Text(reply));
                    }
                }
            }));
            cases.Add(Case("T-EVI-38", "OBJECT IDLETIME per policy", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(policy: "allkeys-lru", clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "k", "v");
                    clock.Advance(TimeSpan.FromSeconds(10));
                    long idle = (await h.OkAsync("OBJECT", "IDLETIME", "k")).Integer;
                    Check.True(idle >= 9 && idle <= 11, "about 10 seconds idle: " + idle);
                    Check.Equal(idle, (await h.OkAsync("OBJECT", "IDLETIME", "k")).Integer, "OBJECT itself does not touch");
                }

                using (MemoryStore store = TestTarget.NewStore(policy: "volatile-lfu"))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "k", "v");
                    CommandReply reply = await h.RunAsync("OBJECT", "IDLETIME", "k");
                    Check.True(reply.IsError && EngineHarness.Text(reply).Contains("An LFU maxmemory policy is selected", StringComparison.Ordinal), "LFU: " + EngineHarness.Text(reply));
                }
            }));
            cases.Add(Case("T-EVI-39", "TOUCH updates the access clock", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(policy: "allkeys-lru", clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "k", "v");
                    clock.Advance(TimeSpan.FromSeconds(20));
                    Check.True((await h.OkAsync("OBJECT", "IDLETIME", "k")).Integer >= 19, "idle before TOUCH");
                    Check.Equal(1L, (await h.OkAsync("TOUCH", "k", "missing")).Integer, "TOUCH counts existing keys");
                    Check.True((await h.OkAsync("OBJECT", "IDLETIME", "k")).Integer <= 1, "TOUCH resets the idle time");
                }
            }));
            cases.Add(Case("T-EVI-40", "CLIENT NO-TOUCH leaves the access clock alone", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = TestTarget.NewStore(policy: "allkeys-lru", clock: clock))
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync("SET", "k", "v");
                    clock.Advance(TimeSpan.FromSeconds(20));
                    DataTypeContext noTouch = h.Context.Clone();
                    noTouch.NoTouch = true;
                    CommandReply get = await h.RunAsync(noTouch, ct, "GET", "k");
                    Check.Equal("v", EngineHarness.Text(get), "GET under NO-TOUCH");
                    Check.True((await h.OkAsync("OBJECT", "IDLETIME", "k")).Integer >= 19, "NO-TOUCH GET left the clock");
                    await h.RunAsync(noTouch, ct, "TOUCH", "k");
                    Check.True((await h.OkAsync("OBJECT", "IDLETIME", "k")).Integer <= 1, "TOUCH still touches under NO-TOUCH, as in Redis");
                    await h.OkAsync("GET", "k");
                }
            }));

            cases.Add(Case("T-EVI-41", "Multipart parts are refused at the limit under noeviction", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "noeviction"))
                {
                    MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct).ConfigureAwait(false);
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    await FillAsync(store, c, "k", 16, null, ct).ConfigureAwait(false);
                    long used = store.Accountant.UsedBytes;
                    using (MemoryStream part = new MemoryStream(new byte[2 * 1024 * 1024]))
                    {
                        await Check.ThrowsAsync<InsufficientStorageException>(() => storage.WritePartAsync("upl_test", 1, part, ct), "part refused").ConfigureAwait(false);
                    }
                    Check.Equal(used, store.Accountant.UsedBytes, "unchanged");
                }
            }));

            cases.Add(Case("T-EVI-42", "Eviction leaves request history untouched", async ct =>
            {
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru"))
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    for (int i = 0; i < 100; i++)
                        await meta.RequestHistory.CreateAsync(new RequestHistoryEntry { Id = "req" + i, Method = "GET", Path = "/", StatusCode = 200 }, ct).ConfigureAwait(false);
                    await FillAsync(store, c, "k", 40, null, ct).ConfigureAwait(false);
                    Check.True(store.Statistics.EvictedKeys >= 24, "evicted");
                    Check.Equal(100, ((PepperX.Core.Database.Memory.Implementations.MemoryRequestHistoryMethods)meta.RequestHistory).Count, "history intact");
                }
            }));

            cases.Add(Case("T-EVI-43", "A client blocked on an evicted key keeps waiting", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(16L * 1024 * 1024, "allkeys-lru", ct).ConfigureAwait(false))
                using (RespPushClient waiter = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    await waiter.SendAsync("BLPOP", "k", "0").ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(async () => (await px.CommandAsync("INFO", "clients").ConfigureAwait(false)).Contains("blocked_clients:1\r\n"), ct).ConfigureAwait(false), "blocked");
                    // A string written over the awaited key does not wake the waiter; eviction then removes it.
                    await px.CommandAsync("SET", "k", "string").ConfigureAwait(false);
                    string mb = new string('x', 1024 * 1024);
                    int i = 0;
                    while (await px.CommandAsync("EXISTS", "k").ConfigureAwait(false) == ":1\r\n" && i < 100) await px.CommandAsync("SET", "fill" + i++, mb).ConfigureAwait(false);
                    Check.True(i < 100, "k was evicted");
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "still blocked");
                    await px.CommandAsync("RPUSH", "k", "v").ConfigureAwait(false);
                    Check.Equal("*2\r\n$1\r\nk\r\n$1\r\nv\r\n", await waiter.ReadAsync().ConfigureAwait(false), "served by a later push");
                }
            }));
            cases.Add(Case("T-EVI-44", "An eviction storm does not stall PING beyond 50 ms", async ct =>
            {
                await using (RestTestServer server = await MemoryRespServer.StartAsync(32L * 1024 * 1024, "allkeys-lru", ct).ConfigureAwait(false))
                using (RawResp pinger = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                {
                    MemoryStore store = MemoryRespServer.Store(server);
                    using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        List<Task> writers = new List<Task>();
                        for (int w = 0; w < 4; w++)
                        {
                            int writer = w;
                            writers.Add(Task.Run(async () =>
                            {
                                using (RawResp px = await MemoryRespServer.ConnectAsync(server, ct).ConfigureAwait(false))
                                {
                                    string value = new string('s', 64000);
                                    int i = 0;
                                    while (!stop.IsCancellationRequested) await px.CommandAsync("SET", "evi44:" + writer + ":" + (i++), value).ConfigureAwait(false);
                                }
                            }));
                        }
                        // Let the store reach the limit so every write evicts.
                        while (store.Statistics.EvictedKeys < 200) await Task.Delay(20, ct).ConfigureAwait(false);
                        List<double> samples = new List<double>();
                        for (int i = 0; i < 200; i++)
                        {
                            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                            string pong = await pinger.CommandAsync("PING").ConfigureAwait(false);
                            samples.Add(sw.Elapsed.TotalMilliseconds);
                            Check.Equal("+PONG\r\n", pong, "pong");
                        }
                        stop.Cancel();
                        await Task.WhenAll(writers).ConfigureAwait(false);
                        samples.Sort();
                        double p99 = samples[(int)(samples.Count * 0.99) - 1];
                        Check.True(p99 < 50.0, "PING p99 under 50 ms during the storm: " + p99.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                        Check.True(store.Accountant.UsedBytes <= store.MaxMemoryBytes + 1024 * 1024, "eviction kept up");
                    }
                }
            }));

            cases.Add(Case("T-EVI-45", "The hot set stays resident under allkeys-lru with default sampling", async ct =>
            {
                ManualMemoryClock clock = new ManualMemoryClock();
                using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru", 5, clock))
                {
                    MemoryContainer c = MemoryTestHelper.NewContainer(store);
                    List<MemoryEntry> hot = new List<MemoryEntry>();
                    for (int i = 0; i < 8; i++) hot.Add(await MemoryTestHelper.PutAsync(store, c, "hot" + i, new MemoryStringValue(500000), null, null, null, 0, ct).ConfigureAwait(false));
                    for (int i = 0; i < 400; i++)
                    {
                        clock.Advance(TimeSpan.FromSeconds(1));
                        foreach (MemoryEntry entry in hot) store.TouchEntry(entry);
                        await MemoryTestHelper.PutAsync(store, c, "cold" + i, new MemoryStringValue(500000), null, null, null, 0, ct).ConfigureAwait(false);
                    }
                    for (int i = 0; i < 8; i++) Check.True(MemoryTestHelper.Has(store, c, "hot" + i), "hot" + i + " resident");
                    Check.True(store.Statistics.EvictedKeys >= 370, "the cold keys churned");
                }
            }));

            return new TestSuiteDescriptor(Suite, "Memory eviction (T-EVI)", cases);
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

        private static Task<MemoryEntry> PutMbAsync(MemoryStore store, MemoryContainer c, string key, DateTime? expiresUtc, CancellationToken ct)
        {
            return MemoryTestHelper.PutAsync(store, c, key, new MemoryStringValue(Mb), expiresUtc, null, null, 0, ct);
        }

        private static async Task<List<MemoryEntry>> FillAsync(MemoryStore store, MemoryContainer c, string prefix, int count, DateTime? expiresUtc, CancellationToken ct)
        {
            List<MemoryEntry> entries = new List<MemoryEntry>();
            for (int i = 0; i < count; i++) entries.Add(await PutMbAsync(store, c, prefix + i, expiresUtc, ct).ConfigureAwait(false));
            return entries;
        }

        private static async Task WaitAsync(Task task, CancellationToken ct)
        {
            Task finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10), ct)).ConfigureAwait(false);
            Check.True(finished == task, "background eviction finished");
            await task.ConfigureAwait(false);
        }

        private static ByteKey Key(string text)
        {
            return ByteKey.Copy(Encoding.UTF8.GetBytes(text));
        }

        #endregion
    }
}
