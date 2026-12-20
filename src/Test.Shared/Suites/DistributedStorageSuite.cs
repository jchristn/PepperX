namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Format;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// ST6 to ST8, ST12: extents as shards on several storage nodes, with copies and with erasure coding.
    /// </summary>
    public static class DistributedStorageSuite
    {
        private const string _Suite = "DistributedStorage";
        private const int _Chunk = 65536;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("CopiesRoundTrip", "Copied extents of every size come back whole and by range, with the header in every shard", ct => RoundTripAsync(3, Copies(3), ct)),
                Case("CodedRoundTrip", "Erasure-coded extents of every size come back whole and by range", ct => RoundTripAsync(6, StorageClusterHarness.ErasureCoding(4, 2), ct)),
                Case("CopiesFailover", "A copied extent is read with one copy left, also when its storage node stops in the middle", CopiesFailoverAsync),
                Case("CodedFailover", "An erasure-coded extent is read with as many shards lost as there are parity shards, and not with one more", CodedFailoverAsync),
                Case("Damage", "Damaged and lost shards are never served, and are marked", DamageAsync),
                Case("WriteAround", "A write goes around a storage node that fails, and is refused when too few are left", WriteAroundAsync),
                Case("Deferred", "A deferred flush makes extents readable, and an unflushed one is not confirmed", DeferredAsync),
                Case("Deletion", "Deleted extents leave no shard, also on a storage node that was down meanwhile", DeletionAsync),
                Case("SmallCopies", "Small extents of an erasure-coding policy are copied", SmallCopiesAsync),
                Case("System", "Manifests, expiry records, exports, and parts are kept, replaced, and deleted", SystemAsync),
                Case("Vector", "The layout of a stripe that ends in the middle of a chunk stays as it is", VectorAsync),
                Case("Concurrent", "Many writers and readers at once", ConcurrentAsync),
                Case("Settles", "A write ends as soon as its shards have landed, however close together they land", SettlesAsync),
                Case("Vanished", "One write waits for a storage node that stopped answering, the next ones do not, and it gets shards again when it returns", VanishedAsync)
            };
            return new TestSuiteDescriptor(_Suite, "Distributed storage (ST6, ST7, ST8, ST12)", cases);
        }

        private static ProtectionPolicy Copies(int copies)
        {
            return new ProtectionPolicy { Copies = copies, MinWriteShards = copies / 2 + 1, ChunkBytes = _Chunk };
        }

        private static async Task RoundTripAsync(int nodes, ProtectionPolicy policy, CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", nodes, ct, policy).ConfigureAwait(false))
            {
                int stripe = (policy.DataShards ?? 1) * _Chunk;
                foreach (int size in new int[] { 0, 1, _Chunk - 1, _Chunk, _Chunk + 1, stripe - 1, stripe, stripe + 1, 5 * stripe + _Chunk + 17 })
                {
                    byte[] body = RandomNumberGenerator.GetBytes(size);
                    string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                    List<ExtentShard> shards = await cluster.ShardsAsync(location, ct).ConfigureAwait(false);
                    Check.Equal(nodes, shards.Count(shard => shard.State == ShardStateEnum.Durable), "durable shards of " + size);
                    Check.Equal(nodes, shards.Select(shard => shard.StorageNodeId).Distinct().Count(), "hosts of " + size);

                    // The second read finds no cached rows.
                    Same(body, await cluster.ReadAsync(location, ct).ConfigureAwait(false), "bytes of " + size);
                    DistributedExtentStorageDriver other = cluster.NewDriver("node2");
                    await using (other.ConfigureAwait(false))
                    {
                        await other.InitializeAsync(ct).ConfigureAwait(false);
                        Same(body, await StorageTestHelper.ReadAllAsync(other, location, true, ct).ConfigureAwait(false), "bytes of " + size + " on another controller");
                    }

                    foreach (int offset in new int[] { 0, 1, size / 3, size / 2, size - 1, size })
                    {
                        foreach (int count in new int[] { 0, 1, _Chunk, size })
                        {
                            if (offset < 0 || offset > size) continue;
                            byte[] expected = body.AsSpan(offset, Math.Min(count, size - offset)).ToArray();
                            using (MemoryStream actual = new MemoryStream())
                            using (Stream range = await cluster.Driver.OpenReadRangeAsync(location, offset, count, ct).ConfigureAwait(false))
                            {
                                await range.CopyToAsync(actual, ct).ConfigureAwait(false);
                                Same(expected, actual.ToArray(), "range " + offset + "+" + count + " of " + size);
                            }
                        }
                    }
                    ExtentHeader header = await cluster.Driver.ReadHeaderAsync(location, ct).ConfigureAwait(false);
                    Check.Equal("key of " + header.ExtentId, header.Key, "key in the header");
                    Check.Equal("text/plain", header.ContentType, "content type in the header");
                    Check.Equal((long)size, header.SizeBytes, "size in the header");
                    await using (ExtentPayloadStream whole = await cluster.Driver.OpenReadAsync(location, false, ct).ConfigureAwait(false))
                    await using (ExtentPayloadStream range = await cluster.Driver.OpenReadRangeAsync(location, size / 2, 1, ct).ConfigureAwait(false))
                    {
                        Check.Equal("key of " + whole.Header.ExtentId, whole.Header.Key, "key of an opened extent");
                        Check.Equal("text/plain", range.Header.ContentType, "content type of an opened range");
                    }
                }
                Check.Throws<ArgumentOutOfRangeException>(() => cluster.Driver.OpenReadRangeAsync("con_test/none", -1, 1, ct), "negative offset");
                await Check.ThrowsAsync<FileNotFoundException>(() => cluster.Driver.OpenReadAsync("con_test/none", false, ct), "unknown extent").ConfigureAwait(false);
            }
        }

        // The shards of each write are let go together and land within microseconds of each other, at different moments of
        // the writer's look at them. One that lands unnoticed leaves the write waiting for its time limit.
        private static async Task SettlesAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Memory", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                int arrived = 0;
                List<SlowStorageNodeClient> clients = cluster.Nodes.ConvertAll(node => new SlowStorageNodeClient(node.Client));
                foreach (SlowStorageNodeClient client in clients)
                {
                    client.BeforeWrite = async token =>
                    {
                        await Task.Yield();
                        int release = (Interlocked.Increment(ref arrived) + 2) / 3 * 3;
                        SpinWait.SpinUntil(() => Volatile.Read(ref arrived) >= release, 1000);
                        Thread.SpinWait(Random.Shared.Next(400));
                    };
                }
                DistributedStorageSettings settings = new DistributedStorageSettings { ClusterKey = cluster.Settings.ClusterKey, RunBackgroundJobs = false, WriteTimeoutMs = 10000 };
                DistributedExtentStorageDriver driver = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, settings, "node2", null, clients), cluster.Db.Shards!);
                await using (driver.ConfigureAwait(false))
                {
                    await driver.InitializeAsync(ct).ConfigureAwait(false);
                    byte[] body = RandomNumberGenerator.GetBytes(100);
                    for (int i = 0; i < 5000; i++)
                    {
                        ExtentHeader header = new ExtentHeader { ExtentId = IdGenerator.GenerateExtentId(), ContainerId = StorageClusterHarness.ContainerId, ContainerName = "test", Key = "k" + i };
                        long started = Stopwatch.GetTimestamp();
                        using (MemoryStream payload = new MemoryStream(body, false))
                        {
                            await driver.WriteAsync(header, payload, false, ct).ConfigureAwait(false);
                        }
                        double took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        Check.True(took < 5000, "write " + i + " took " + took + " ms: it waited for its time limit");
                    }
                }
            }
        }

        private static async Task VanishedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Memory", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                List<SlowStorageNodeClient> clients = cluster.Nodes.ConvertAll(node => new SlowStorageNodeClient(node.Client));
                DistributedStorageSettings settings = new DistributedStorageSettings { ClusterKey = cluster.Settings.ClusterKey, RunBackgroundJobs = false, WriteTimeoutMs = 20000 };
                DistributedExtentStorageDriver driver = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, settings, "node2", null, clients), cluster.Db.Shards!);
                await using (driver.ConfigureAwait(false))
                {
                    await driver.InitializeAsync(ct).ConfigureAwait(false);
                    // As after a power failure: nothing answers, and nothing refuses the connection either.
                    clients[1].BeforeWrite = token => Task.Delay(Timeout.Infinite, token);
                    KeyValuePair<double, int> first = await TimedWriteAsync(cluster, driver, ct).ConfigureAwait(false);
                    Check.Equal(2, first.Value, "copies of the first write");
                    Check.True(first.Key > 1500, "the first write gives the storage node time: " + first.Key + " ms");
                    for (int i = 0; i < 20; i++)
                    {
                        KeyValuePair<double, int> next = await TimedWriteAsync(cluster, driver, ct).ConfigureAwait(false);
                        Check.Equal(2, next.Value, "copies of write " + i);
                        Check.True(next.Key < 1000, "write " + i + " waited " + next.Key + " ms");
                    }

                    // The short waits must not count against the storage node, or it would be avoided for as long as there are writes.
                    clients[1].BeforeWrite = token => Task.Delay(300, token);
                    long returned = Stopwatch.GetTimestamp();
                    int copies = 2;
                    while (copies < 3 && Stopwatch.GetElapsedTime(returned).TotalSeconds < 15) copies = (await TimedWriteAsync(cluster, driver, ct).ConfigureAwait(false)).Value;
                    Check.Equal(3, copies, "copies after the storage node returned, slower than before");
                }
            }
        }

        private static async Task<KeyValuePair<double, int>> TimedWriteAsync(StorageClusterHarness cluster, DistributedExtentStorageDriver driver, CancellationToken ct)
        {
            ExtentHeader header = new ExtentHeader { ExtentId = IdGenerator.GenerateExtentId(), ContainerId = StorageClusterHarness.ContainerId, ContainerName = "test", Key = "k" };
            long started = Stopwatch.GetTimestamp();
            using (MemoryStream payload = new MemoryStream(RandomNumberGenerator.GetBytes(100), false))
            {
                await driver.WriteAsync(header, payload, false, ct).ConfigureAwait(false);
                double took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                List<ExtentShard> shards = await cluster.Db.Shards!.ReadAsync(new string[] { header.ExtentId }, ct).ConfigureAwait(false);
                return new KeyValuePair<double, int>(took, shards.Count(shard => shard.State == ShardStateEnum.Durable));
            }
        }

        private static async Task CopiesFailoverAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(200 * _Chunk + 5);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                using (Stream stream = await cluster.Driver.OpenReadAsync(location, false, ct).ConfigureAwait(false))
                using (MemoryStream actual = new MemoryStream())
                {
                    byte[] buffer = new byte[_Chunk];
                    for (int i = 0; i < 10; i++)
                    {
                        int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                        actual.Write(buffer, 0, read);
                    }
                    // Whichever two are stopped, the read goes on with the third.
                    cluster.Nodes[0].Stop();
                    cluster.Nodes[1].Stop();
                    await stream.CopyToAsync(actual, ct).ConfigureAwait(false);
                    Same(body, actual.ToArray(), "bytes across the loss");
                }
                cluster.Nodes[2].Stop();
                StorageUnavailableException? ex = null;
                try
                {
                    await cluster.ReadAsync(location, ct).ConfigureAwait(false);
                }
                catch (StorageUnavailableException caught)
                {
                    ex = caught;
                }
                Check.NotNull(ex, "a read with no copy left fails");
                Check.Equal(503, ex!.StatusCode, "status");
                Check.Equal(3, (await cluster.ShardsAsync(location, ct).ConfigureAwait(false)).Count(shard => shard.State == ShardStateEnum.Durable), "shards of storage nodes that are down are not lost");
            }
        }

        private static async Task CodedFailoverAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 6, ct, StorageClusterHarness.ErasureCoding(4, 2)).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(40 * _Chunk + 5);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                using (Stream stream = await cluster.Driver.OpenReadAsync(location, false, ct).ConfigureAwait(false))
                using (MemoryStream actual = new MemoryStream())
                {
                    byte[] buffer = new byte[4 * _Chunk];
                    for (int i = 0; i < 4; i++)
                    {
                        int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                        actual.Write(buffer, 0, read);
                    }
                    cluster.Nodes[0].Stop();
                    cluster.Nodes[3].Stop();
                    await stream.CopyToAsync(actual, ct).ConfigureAwait(false);
                    Same(body, actual.ToArray(), "bytes across the loss");
                }
                Same(body, await cluster.ReadAsync(location, ct).ConfigureAwait(false), "bytes with two shards lost");
                cluster.Nodes[5].Stop();
                await Check.ThrowsAsync<StorageUnavailableException>(() => cluster.ReadAsync(location, ct), "a read with three of six lost").ConfigureAwait(false);
            }
        }

        private static async Task DamageAsync(CancellationToken ct)
        {
            foreach (bool isCoded in new bool[] { false, true })
            {
                await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", isCoded ? 5 : 3, ct, isCoded ? StorageClusterHarness.ErasureCoding(3, 2) : Copies(3)).ConfigureAwait(false))
                {
                    byte[] body = RandomNumberGenerator.GetBytes(9 * _Chunk + 100);
                    string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                    List<ExtentShard> shards = await cluster.ShardsAsync(location, ct).ConfigureAwait(false);
                    string damaged = FileOf(cluster, shards[0]);
                    using (FileStream file = new FileStream(damaged, FileMode.Open, FileAccess.ReadWrite))
                    {
                        file.Position = file.Length / 2;
                        int value = file.ReadByte();
                        file.Position--;
                        file.WriteByte((byte)(value ^ 1));
                    }
                    File.Delete(FileOf(cluster, shards[1]));

                    // Reads choose among the copies, so a few are needed to meet both.
                    bool isMarked = await TestWait.UntilAsync(async () =>
                    {
                        Same(body, await cluster.ReadAsync(location, ct).ConfigureAwait(false), "bytes with two shards damaged, coded " + isCoded);
                        List<ExtentShard> now = await cluster.ShardsAsync(location, ct).ConfigureAwait(false);
                        return now[0].State == ShardStateEnum.Corrupt && now[1].State == ShardStateEnum.Missing;
                    }, ct).ConfigureAwait(false);
                    Check.True(isMarked, "both shards are marked, coded " + isCoded);
                    Check.True(await cluster.Driver.ExistsAsync(location, ct).ConfigureAwait(false), "the extent can still be read");
                }
            }
        }

        private static async Task WriteAroundAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                // Nobody knows yet that it is gone.
                cluster.Nodes[0].Stop();
                for (int i = 0; i < 8; i++)
                {
                    byte[] body = RandomNumberGenerator.GetBytes(3 * _Chunk);
                    string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                    Check.Equal(3, (await cluster.ShardsAsync(location, ct).ConfigureAwait(false)).Count(shard => shard.State == ShardStateEnum.Durable), "copies of a write around a storage node");
                }
                cluster.Nodes[1].Stop();
                string degraded = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(100), ct).ConfigureAwait(false);
                List<ExtentShard> shards = await cluster.ShardsAsync(degraded, ct).ConfigureAwait(false);
                Check.Equal(2, shards.Count(shard => shard.State == ShardStateEnum.Durable), "copies of a degraded write");
                Check.Equal(1, shards.Count(shard => shard.State == ShardStateEnum.Missing), "the third copy is known to be missing");

                cluster.Nodes[2].Stop();
                StorageUnavailableException? refused = null;
                try
                {
                    await cluster.WriteAsync(RandomNumberGenerator.GetBytes(100), ct).ConfigureAwait(false);
                }
                catch (StorageUnavailableException ex)
                {
                    refused = ex;
                }
                Check.NotNull(refused, "a write with one storage node left is refused");
                Check.True(refused!.Message.Contains("needs 2 hosts", StringComparison.Ordinal), "the message says what is needed: " + refused.Message);
                Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT count(*) FROM extent_shards WHERE state = 'Pending';", ct).ConfigureAwait(false)), "pending rows after a refused write");
            }
        }

        private static async Task DeferredAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                List<string> locations = new List<string>();
                for (int i = 0; i < 20; i++) locations.Add(await cluster.WriteAsync(Encoding.UTF8.GetBytes("value " + i), ct, true).ConfigureAwait(false));
                Check.Equal("value 7", Encoding.UTF8.GetString(await cluster.ReadAsync(locations[7], ct).ConfigureAwait(false)), "the transaction that wrote it reads it before it is confirmed");
                Check.True((await cluster.ShardsAsync(locations[0], ct).ConfigureAwait(false)).TrueForAll(shard => shard.State == ShardStateEnum.Pending), "shards before the flush");
                await cluster.Driver.FlushAsync(locations, ct).ConfigureAwait(false);
                for (int i = 0; i < 20; i++)
                {
                    Check.True((await cluster.ShardsAsync(locations[i], ct).ConfigureAwait(false)).TrueForAll(shard => shard.State == ShardStateEnum.Durable), "shards after the flush");
                    Check.Equal("value " + i, Encoding.UTF8.GetString(await cluster.ReadAsync(locations[i], ct).ConfigureAwait(false)), "value " + i);
                }

                string lost = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(10), ct, true).ConfigureAwait(false);
                cluster.Nodes[0].Stop();
                cluster.Nodes[1].Stop();
                await Check.ThrowsAsync<StorageUnavailableException>(() => cluster.Driver.FlushAsync(new string[] { lost }, ct), "a flush that reaches one copy of three").ConfigureAwait(false);
                Check.Equal(0, (await cluster.ShardsAsync(lost, ct).ConfigureAwait(false)).Count, "shards of an extent that was not flushed");
            }
        }

        private static async Task DeletionAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                string kept = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(10), ct).ConfigureAwait(false);
                string gone = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(10), ct).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                Check.True(await cluster.Driver.DeleteAsync(gone, ct).ConfigureAwait(false), "deleted");
                Check.False(await cluster.Driver.DeleteAsync(gone, ct).ConfigureAwait(false), "deleted twice");
                await Check.ThrowsAsync<FileNotFoundException>(() => cluster.ReadAsync(gone, ct), "a deleted extent").ConfigureAwait(false);
                await cluster.Driver.DeleteDueShardsAsync(ct).ConfigureAwait(false);
                Check.Equal(1L, await DeletingAsync(cluster, ct).ConfigureAwait(false), "deletes that wait for the storage node that is down");

                await cluster.Nodes[0].StartAsync(ct).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                Check.Equal("Healthy", cluster.Cluster.Topology.StorageNodes[cluster.Nodes[0].Service.StorageNodeId].Row.Health, "health after the return");
                await cluster.Driver.DeleteDueShardsAsync(ct).ConfigureAwait(false);
                Check.Equal(0L, await DeletingAsync(cluster, ct).ConfigureAwait(false), "deletes after its return");
                foreach (StorageNodeHarness node in cluster.Nodes)
                {
                    Check.Equal(1, (await node.Client.ListInventoryAsync(new ShardInventoryQuery(), ct).ConfigureAwait(false)).Objects.Count, "shards on a storage node");
                }
                Check.Equal(10, (await cluster.ReadAsync(kept, ct).ConfigureAwait(false)).Length, "the other extent");
            }
        }

        private static async Task SmallCopiesAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 6, ct, StorageClusterHarness.ErasureCoding(4, 2, _Chunk, 2 * _Chunk)).ConfigureAwait(false))
            {
                foreach (int size in new int[] { 0, 10, 2 * _Chunk - 1, 2 * _Chunk, 9 * _Chunk })
                {
                    byte[] body = RandomNumberGenerator.GetBytes(size);
                    string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                    List<ExtentShard> shards = await cluster.ShardsAsync(location, ct).ConfigureAwait(false);
                    bool isSmall = size < 2 * _Chunk;
                    Check.Equal(isSmall ? 3 : 6, shards.Count, "shards of " + size);
                    Check.Equal(isSmall ? ShardSchemeEnum.Replication : ShardSchemeEnum.ErasureCoding, shards[0].Layout.Scheme, "scheme of " + size);
                    Same(body, await cluster.ReadAsync(location, ct).ConfigureAwait(false), "bytes of " + size);
                }
            }
        }

        private static async Task SystemAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                DistributedExtentStorageDriver driver = cluster.Driver;
                Check.True(await driver.ReadContainerManifestAsync("con_a", ct).ConfigureAwait(false) == null, "a manifest that was never written");
                await driver.WriteContainerManifestAsync(new ContainerManifest { Id = "con_a", Name = "first" }, ct).ConfigureAwait(false);
                await driver.WriteContainerManifestAsync(new ContainerManifest { Id = "con_a", Name = "second" }, ct).ConfigureAwait(false);
                await driver.WriteContainerManifestAsync(new ContainerManifest { Id = "con_b", Name = "other" }, ct).ConfigureAwait(false);
                Check.Equal("second", (await driver.ReadContainerManifestAsync("con_a", ct).ConfigureAwait(false))!.Name, "the last manifest");
                Check.Equal(2, (await driver.ReadAllContainerManifestsAsync(ct).ConfigureAwait(false)).Count, "manifests");
                await driver.DeleteContainerAsync("con_b", ct).ConfigureAwait(false);
                Check.Equal(1, (await driver.ReadAllContainerManifestsAsync(ct).ConfigureAwait(false)).Count, "manifests after a delete");

                await driver.WriteFunctionManifestAsync(new FunctionLibraryManifest { Scope = "con_a", Epoch = 7 }, ct).ConfigureAwait(false);
                Check.Equal(7L, (await driver.ReadFunctionManifestAsync("con_a", ct).ConfigureAwait(false))!.Epoch, "functions");

                string location = await cluster.WriteAsync(new byte[] { 1 }, ct).ConfigureAwait(false);
                DateTime expires = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                await driver.WriteExpiryRecordAsync(location, new ExtentExpiryRecord { ExtentId = driver.ExtentIdOf(location), ExpiresUtc = expires }, ct).ConfigureAwait(false);
                Check.Equal(expires, (await driver.ReadExpiryRecordAsync(location, ct).ConfigureAwait(false))!.ExpiresUtc!.Value, "expiry");

                byte[] export = RandomNumberGenerator.GetBytes(5 * _Chunk);
                using (MemoryStream content = new MemoryStream(export)) await driver.WriteBackupExportAsync("bkp_1", content, ct).ConfigureAwait(false);
                Same(export, await DrainAsync((await driver.OpenBackupExportAsync("bkp_1", ct).ConfigureAwait(false))!, ct).ConfigureAwait(false), "export");
                Check.True(await driver.DeleteBackupExportAsync("bkp_1", ct).ConfigureAwait(false), "export deleted");
                Check.True(await driver.OpenBackupExportAsync("bkp_1", ct).ConfigureAwait(false) == null, "export after its delete");

                MultipartStageResult part = await StageAsync(driver, "upl_1", 1, "one", ct).ConfigureAwait(false);
                await StageAsync(driver, "upl_1", 2, "two", ct).ConfigureAwait(false);
                await StageAsync(driver, "upl_1", 1, "uno", ct).ConfigureAwait(false);
                Check.Equal("uno", Encoding.UTF8.GetString(await DrainAsync(await driver.OpenPartAsync(part.Location, ct).ConfigureAwait(false), ct).ConfigureAwait(false)), "a part that was staged again");
                Check.Equal(0, await driver.CleanupOrphanedPartsAsync(TimeSpan.Zero, new string[] { "upl_1" }, ct).ConfigureAwait(false), "parts of a known upload");
                Check.Equal(1, await driver.CleanupOrphanedPartsAsync(TimeSpan.Zero, Array.Empty<string>(), ct).ConfigureAwait(false), "parts of an unknown upload");
                await Check.ThrowsAsync<FileNotFoundException>(() => driver.OpenPartAsync(part.Location, ct), "a part after its upload").ConfigureAwait(false);

                List<string> listed = new List<string>();
                await foreach (string item in driver.EnumerateExtentLocationsAsync(ct).ConfigureAwait(false)) listed.Add(driver.ExtentIdOf(item));
                Check.Equal(driver.ExtentIdOf(location), String.Join(",", listed), "only what clients wrote is listed");

                // Nothing replaced or deleted stays behind: one extent, its expiry record, a manifest, and functions.
                await driver.DeleteDueShardsAsync(ct).ConfigureAwait(false);
                Check.Equal(4, (await cluster.Nodes[0].Client.ListInventoryAsync(new ShardInventoryQuery(), ct).ConfigureAwait(false)).Objects.Count, "shards on a storage node");
            }
        }

        private static async Task VectorAsync(CancellationToken ct)
        {
            // 4+2 with chunks of 64 KiB: one full stripe, then one that ends 100 bytes into its second data chunk.
            byte[] body = new byte[4 * _Chunk + _Chunk + 100];
            for (int i = 0; i < body.Length; i++) body[i] = (byte)(i * 31 + i / 251);
            long[] sizes = new long[] { 2 * _Chunk, _Chunk + 100, _Chunk, _Chunk, 2 * _Chunk, 2 * _Chunk };
            string[] digests = new string[] { "6894c5ec7735a3ba", "6c44c5b79772d534", "61417bbe2bfe0008", "10066d9bc829b4bd", "4a7b304c0bcff9e1", "0dc30560658a3a15" };
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Memory", 6, ct, StorageClusterHarness.ErasureCoding(4, 2)).ConfigureAwait(false))
            {
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                List<ExtentShard> shards = await cluster.ShardsAsync(location, ct).ConfigureAwait(false);
                Check.Equal(String.Join(",", sizes), String.Join(",", shards.Select(shard => shard.SizeBytes)), "sizes of the shards");
                Check.Equal(String.Join(",", digests), String.Join(",", shards.Select(shard => shard.BodySha256!.Substring(0, 16))), "digests of the shards");
                foreach (ExtentShard shard in shards)
                {
                    ShardContent content = await cluster.NodeOf(shard).Client.OpenReadAsync(new ShardId(shard.ExtentId, shard.ShardIndex, shard.Generation), 0, -1, true, ct).ConfigureAwait(false);
                    byte[] stored = await DrainAsync(content.Body, ct).ConfigureAwait(false);
                    Check.Equal(shard.BodySha256, Convert.ToHexStringLower(SHA256.HashData(stored)), "digest of shard " + shard.ShardIndex);
                }
            }
        }

        private static async Task ConcurrentAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct };
                await Parallel.ForEachAsync(Enumerable.Range(0, 600), options, async (i, token) =>
                {
                    byte[] body = RandomNumberGenerator.GetBytes(i % 10 == 0 ? 3 * _Chunk + i : 10 + i);
                    string location = await cluster.WriteAsync(body, token, i % 2 == 0).ConfigureAwait(false);
                    if (i % 2 == 0) await cluster.Driver.FlushAsync(new string[] { location }, token).ConfigureAwait(false);
                    Same(body, await cluster.ReadAsync(location, token).ConfigureAwait(false), "bytes of " + i);
                    if (i % 3 == 0) await cluster.Driver.DeleteAsync(location, token).ConfigureAwait(false);
                }).ConfigureAwait(false);
                Check.Equal(1200L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT count(*) FROM extent_shards WHERE state = 'Durable';", ct).ConfigureAwait(false)), "durable shards");
                Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT count(*) FROM extent_shards WHERE state = 'Pending';", ct).ConfigureAwait(false)), "pending shards");
            }
        }

        private static async Task<MultipartStageResult> StageAsync(DistributedExtentStorageDriver driver, string uploadId, int number, string text, CancellationToken ct)
        {
            using (MemoryStream payload = new MemoryStream(Encoding.UTF8.GetBytes(text))) return await driver.WritePartAsync(uploadId, number, payload, ct).ConfigureAwait(false);
        }

        private static async Task<byte[]> DrainAsync(Stream stream, CancellationToken ct)
        {
            using (stream)
            using (MemoryStream bytes = new MemoryStream())
            {
                await stream.CopyToAsync(bytes, ct).ConfigureAwait(false);
                return bytes.ToArray();
            }
        }

        private static void Same(byte[] expected, byte[] actual, string message)
        {
            Check.True(expected.AsSpan().SequenceEqual(actual), message);
        }

        private static string FileOf(StorageClusterHarness cluster, ExtentShard shard)
        {
            return cluster.NodeOf(shard).FileOf(new ShardId(shard.ExtentId, shard.ShardIndex, shard.Generation))!;
        }

        private static async Task<long> DeletingAsync(StorageClusterHarness cluster, CancellationToken ct)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT count(*) FROM extent_shards WHERE state = 'Deleting';", ct).ConfigureAwait(false));
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(_Suite, id, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(_Suite, id, name, body);
        }
    }
}
