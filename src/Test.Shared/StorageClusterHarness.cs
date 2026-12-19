namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// Several storage nodes, a database of their own, and a controller's driver over them. Background loops are off: a test says when
    /// something happens.
    /// </summary>
    public sealed class StorageClusterHarness : IAsyncDisposable
    {
        /// <summary>
        /// Container that the helpers write to.
        /// </summary>
        public const string ContainerId = "con_test";

        /// <summary>
        /// Storage nodes.
        /// </summary>
        public List<StorageNodeHarness> Nodes { get; } = new List<StorageNodeHarness>();

        /// <summary>
        /// Database.
        /// </summary>
        public IMetadataDatabaseDriver Db { get; private set; } = null!;

        /// <summary>
        /// Driver under test.
        /// </summary>
        public DistributedExtentStorageDriver Driver { get; private set; } = null!;

        /// <summary>
        /// The storage nodes as the controller sees them.
        /// </summary>
        public StorageCluster Cluster => Driver.Cluster;

        /// <summary>
        /// Settings of the controller.
        /// </summary>
        public DistributedStorageSettings Settings { get; } = new DistributedStorageSettings();

        /// <summary>
        /// Background work of the first controller. It does nothing until it is asked.
        /// </summary>
        public StorageMaintenance Maintenance { get; private set; } = null!;

        /// <summary>
        /// Settings for what the cluster as a whole does.
        /// </summary>
        public ClusterSettings ClusterSettings { get; } = new ClusterSettings();

        /// <summary>
        /// Storage settings.
        /// </summary>
        public StorageSettings StorageSettings { get; } = new StorageSettings();

        private string _DatabaseName = String.Empty;

        private StorageClusterHarness()
        {
            Settings.ClusterKey = StorageNodeHarness.ClusterKey;
            Settings.RunBackgroundJobs = false;
            Settings.StorageNodeHealthIntervalSeconds = 60;
        }

        /// <summary>
        /// Start storage nodes and a controller's driver.
        /// </summary>
        /// <param name="kind">Disk, Memory, or Http.</param>
        /// <param name="count">Number of storage nodes, each on a host of its own.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="policy">Default policy. Null: the one that the controller creates.</param>
        /// <param name="configure">Changes the settings.</param>
        /// <param name="volumes">Volumes of each storage node.</param>
        /// <returns>Harness.</returns>
        public static async Task<StorageClusterHarness> StartAsync(string kind, int count, CancellationToken token, ProtectionPolicy? policy = null, Action<DistributedStorageSettings>? configure = null, int volumes = 1)
        {
            StorageClusterHarness harness = new StorageClusterHarness();
            try
            {
                configure?.Invoke(harness.Settings);
                for (int i = 0; i < count; i++) harness.Nodes.Add(await StorageNodeHarness.StartAsync(kind, token, volumes, "host" + i, "zone" + i % 3).ConfigureAwait(false));
                harness._DatabaseName = await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
                harness.Db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(harness._DatabaseName), null, token).ConfigureAwait(false);
                if (policy != null)
                {
                    policy.Id = Constants.DefaultProtectionPolicyId;
                    policy.Name = "default";
                    policy.IsDefault = true;
                    await harness.Db.StorageCluster!.CreatePolicyAsync(policy, token).ConfigureAwait(false);
                }
                if (kind == "Memory") await DurableTestHelper.ExecAsync(harness.Db, "INSERT INTO containers (id, name, volatile_storage) VALUES (@p0, 'test', true);", token, ContainerId).ConfigureAwait(false);
                harness.Driver = harness.NewDriver("node1");
                await harness.Driver.InitializeAsync(token).ConfigureAwait(false);
                harness.Maintenance = new StorageMaintenance(harness.Driver, harness.Db, harness.StorageSettings, harness.ClusterSettings);
                return harness;
            }
            catch (Exception)
            {
                await harness.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Build the driver of another controller on the same storage nodes. The caller starts and disposes it.
        /// </summary>
        /// <param name="controllerId">Controller.</param>
        /// <returns>Driver.</returns>
        public DistributedExtentStorageDriver NewDriver(string controllerId)
        {
            return new DistributedExtentStorageDriver(new StorageCluster(Db, Settings, controllerId, null, Nodes.Select(node => node.Client)), Db.Shards!);
        }

        /// <summary>
        /// Build an erasure-coding policy.
        /// </summary>
        /// <param name="data">Data shards.</param>
        /// <param name="parity">Parity shards.</param>
        /// <param name="chunkBytes">Chunk size.</param>
        /// <param name="copyBelow">Copy extents below this size. 0: none.</param>
        /// <returns>Policy.</returns>
        public static ProtectionPolicy ErasureCoding(int data, int parity, int chunkBytes = 65536, long copyBelow = 0)
        {
            return new ProtectionPolicy { Scheme = ProtectionSchemeEnum.ErasureCoding, DataShards = data, ParityShards = parity, MinWriteShards = data + 1, ChunkBytes = chunkBytes, SmallObjectReplicationBelowBytes = copyBelow };
        }

        /// <summary>
        /// Write an extent, and insert no row for it.
        /// </summary>
        /// <param name="body">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="deferFlush">Leave the flush to the caller.</param>
        /// <returns>Location.</returns>
        public async Task<string> WriteAsync(byte[] body, CancellationToken token, bool deferFlush = false)
        {
            string id = IdGenerator.GenerateExtentId();
            ExtentHeader header = new ExtentHeader { ExtentId = id, ContainerId = ContainerId, ContainerName = "test", Key = "key of " + id, ContentType = "text/plain" };
            using (MemoryStream payload = new MemoryStream(body, false))
            {
                ExtentWriteResult result = await Driver.WriteAsync(header, payload, deferFlush, token).ConfigureAwait(false);
                Check.Equal((long)body.Length, result.SizeBytes, "size");
                Check.Equal(Convert.ToHexStringLower(SHA256.HashData(body)), result.Sha256, "SHA-256");
                Check.Equal(Convert.ToHexStringLower(MD5.HashData(body)), result.Md5, "MD5");
                return result.Location;
            }
        }

        /// <summary>
        /// Read an extent whole.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes.</returns>
        public Task<byte[]> ReadAsync(string location, CancellationToken token)
        {
            return StorageTestHelper.ReadAllAsync(Driver, location, false, token);
        }

        /// <summary>
        /// Read the shard rows of an extent, those that wait for deletion excepted.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        public Task<List<ExtentShard>> ShardsAsync(string location, CancellationToken token)
        {
            return Db.Shards!.ReadAsync(new string[] { Driver.ExtentIdOf(location) }, token);
        }

        /// <summary>
        /// Find the storage node that holds a shard.
        /// </summary>
        /// <param name="shard">Shard.</param>
        /// <returns>Storage node.</returns>
        public StorageNodeHarness NodeOf(ExtentShard shard)
        {
            return Nodes.Find(node => node.Settings.StorageNodeId == shard.StorageNodeId || node.Service.StorageNodeId == shard.StorageNodeId)!;
        }

        /// <summary>
        /// Stop a storage node and let the controllers agree that it is down, without waiting.
        /// </summary>
        /// <param name="node">Storage node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task LoseAsync(StorageNodeHarness node, CancellationToken token)
        {
            string id = node.Service.StorageNodeId;
            node.Stop();
            await DurableTestHelper.ExecAsync(Db, "UPDATE storage_node_observations SET last_success_utc = now() - interval '1 hour', first_observed_utc = now() - interval '1 hour' WHERE storage_node_id = @p0;", token, id).ConfigureAwait(false);
            await Cluster.ProbeAsync(token).ConfigureAwait(false);
            Check.Equal("Down", Cluster.Topology.StorageNodes[id].Row.Health, "health of a stopped storage node");
        }

        /// <summary>
        /// Let the repair of a storage node that is down be due, and tell the controller.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ExpireRepairDelayAsync(CancellationToken token)
        {
            await DurableTestHelper.ExecAsync(Db, "UPDATE storage_nodes SET down_since_utc = now() - interval '2 days' WHERE health = 'Down';", token).ConfigureAwait(false);
            await Cluster.RefreshAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Let old shards go, as if every reader were done with them, and delete what is due.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteOldShardsAsync(CancellationToken token)
        {
            await Db.Shards!.ReleaseSupersededAsync(TimeSpan.Zero, token).ConfigureAwait(false);
            while (await Driver.DeleteDueShardsAsync(token).ConfigureAwait(false) > 0)
            {
                // Another batch may be due.
            }
        }

        /// <summary>
        /// Plan and work until nothing is left to do.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task SettleAsync(CancellationToken token)
        {
            for (int i = 0; i < 10; i++)
            {
                await Maintenance.PlanOnceAsync(token).ConfigureAwait(false);
                if (await Maintenance.WorkOnceAsync(token).ConfigureAwait(false) == 0 && i > 0) return;
                await DeleteOldShardsAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Start one more storage node, and let the controller find it.
        /// </summary>
        /// <param name="kind">Http, InProcess, or Memory.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The storage node.</returns>
        public async Task<StorageNodeHarness> AddNodeAsync(string kind, CancellationToken token)
        {
            StorageNodeHarness node = await StorageNodeHarness.StartAsync(kind, token, 1, "host" + Nodes.Count, "zone" + Nodes.Count % 3).ConfigureAwait(false);
            Nodes.Add(node);
            await Maintenance.DisposeAsync().ConfigureAwait(false);
            await Driver.DisposeAsync().ConfigureAwait(false);
            Driver = NewDriver("node1");
            await Driver.InitializeAsync(token).ConfigureAwait(false);
            Maintenance = new StorageMaintenance(Driver, Db, StorageSettings, ClusterSettings);
            return node;
        }

        /// <summary>
        /// Check that an extent has every shard it should have, each on a host of its own that is in use, and that its bytes are right.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="body">Bytes.</param>
        /// <param name="count">Shards.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CheckWholeAsync(string location, byte[] body, int count, CancellationToken token)
        {
            List<ExtentShard> shards = (await ShardsAsync(location, token).ConfigureAwait(false)).FindAll(shard => shard.State == ShardStateEnum.Durable || shard.State == ShardStateEnum.Missing || shard.State == ShardStateEnum.Corrupt);
            Check.Equal(count, shards.Count(shard => shard.State == ShardStateEnum.Durable), "durable shards of " + location);
            Check.Equal(count, shards.Count, "current shards of " + location);
            Check.Equal(count, shards.Select(shard => shard.StorageNodeId).Distinct().Count(), "hosts of " + location);
            foreach (ExtentShard shard in shards) Check.True(Cluster.Topology.Volumes[shard.VolumeId!].IsWritable, "shard " + shard.ShardIndex + " is on a volume in use");
            byte[] read = await ReadAsync(location, token).ConfigureAwait(false);
            Check.Equal(body.Length, read.Length, "length of " + location);
            Check.Equal(-1, body.AsSpan().SequenceEqual(read) ? -1 : body.AsSpan().CommonPrefixLength(read), "first wrong byte of " + location + " with " + body.Length + " bytes and " + count + " shards");
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Maintenance != null) await Maintenance.DisposeAsync().ConfigureAwait(false);
            if (Driver != null) await Driver.DisposeAsync().ConfigureAwait(false);
            if (Db != null) await Db.DisposeAsync().ConfigureAwait(false);
            if (_DatabaseName.Length > 0) await PostgresTestFixture.DropDatabaseAsync(_DatabaseName).ConfigureAwait(false);
            foreach (StorageNodeHarness node in Nodes) node.Dispose();
        }
    }
}
