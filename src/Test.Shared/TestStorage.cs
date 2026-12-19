namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Services;
    using PepperX.StorageNode.Core.Settings;

    /// <summary>
    /// The storage nodes behind the tests that are not about storage nodes: one for each root directory. Controllers in this process
    /// share it, as they would share a separate one.
    /// </summary>
    public static class TestStorage
    {
        private static readonly object _Lock = new object();
        private static readonly Dictionary<string, StorageNodeService> _Services = new Dictionary<string, StorageNodeService>(StringComparer.Ordinal);
        private static readonly Dictionary<string, StorageNodeHarness> _Shared = new Dictionary<string, StorageNodeHarness>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _Connections = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, List<IMetadataDatabaseDriver>> _Databases = new Dictionary<string, List<IMetadataDatabaseDriver>>(StringComparer.Ordinal);

        /// <summary>
        /// Let a server host its storage node in-process, on a volume below the root.
        /// </summary>
        /// <param name="settings">Settings to change.</param>
        /// <param name="root">Root directory.</param>
        public static void HostInProcess(PepperXSettings settings, string root)
        {
            // Disk.RootDirectory is only how tests find the root again.
            settings.Storage.Disk.RootDirectory = root;
            settings.Storage.Distributed.InProcessStorageNode.Volumes = new List<StorageVolumeSettings> { new StorageVolumeSettings { Path = VolumeOf(root), ReservedBytes = 0 } };
            if (settings.GetMode() == ServerModeEnum.Memory) return;
            lock (_Lock) _Connections[root] = settings.Database.BuildConnectionString();
        }

        /// <summary>
        /// Let several servers use one separate storage node below the root. It is started with the first, and stopped when the root is
        /// cleaned up.
        /// </summary>
        /// <param name="settings">Settings to change. Its database must exist.</param>
        /// <param name="root">Root directory.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task ShareAsync(PepperXSettings settings, string root, CancellationToken token)
        {
            settings.Storage.Disk.RootDirectory = root;
            StorageNodeHarness? node;
            lock (_Lock)
            {
                _Shared.TryGetValue(root, out node);
                _Connections[root] = settings.Database.BuildConnectionString();
            }
            if (node == null)
            {
                node = await StorageNodeHarness.StartAsync("Http", token).ConfigureAwait(false);
                lock (_Lock) _Shared[root] = node;
                // One storage node holds one copy, and controllers with seeds expect three storage nodes.
                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(settings.Database, null, token).ConfigureAwait(false))
                {
                    await db.StorageCluster!.CreatePolicyAsync(new ProtectionPolicy { Id = Constants.DefaultProtectionPolicyId, Name = "default", Copies = 1, IsDefault = true }, token).ConfigureAwait(false);
                }
            }
            settings.Storage.Distributed.ClusterKey = StorageNodeHarness.ClusterKey;
            settings.Storage.Distributed.Seeds = new List<string> { "http://127.0.0.1:" + node.Settings.Rest.Port };
        }

        /// <summary>
        /// Start a driver over the storage node of a root, for a controller that a test composes itself.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="root">Root directory.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="settings">Settings. Null: defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Driver. The caller disposes it.</returns>
        public static async Task<DistributedExtentStorageDriver> StartDriverAsync(IMetadataDatabaseDriver db, string root, string nodeId, DistributedStorageSettings? settings = null, CancellationToken token = default)
        {
            StorageNodeHarness? shared;
            lock (_Lock) _Shared.TryGetValue(root, out shared);
            IStorageNodeClient client = shared != null ? shared.NewHttpClient(shared.Service.StorageNodeId, StorageNodeHarness.ClusterKey) : new InProcessStorageNodeClient(await ServiceOfAsync(root, token).ConfigureAwait(false));
            lock (_Lock)
            {
                if (!_Databases.TryGetValue(root, out List<IMetadataDatabaseDriver>? databases)) _Databases[root] = databases = new List<IMetadataDatabaseDriver>();
                if (!databases.Contains(db)) databases.Add(db);
            }
            DistributedStorageSettings resolved = settings ?? new DistributedStorageSettings();
            // The health of a storage node in this process does not change, and thousands of stacks share one database.
            resolved.StorageNodeHealthIntervalSeconds = 60;
            StorageCluster cluster = new StorageCluster(db, resolved, nodeId, null, new IStorageNodeClient[] { client });
            DistributedExtentStorageDriver driver = new DistributedExtentStorageDriver(cluster, db.Shards!);
            await driver.InitializeAsync(token).ConfigureAwait(false);
            return driver;
        }

        /// <summary>
        /// The shard files of extents that clients wrote, once the deletes that are due are through.
        /// </summary>
        /// <param name="root">Root directory.</param>
        /// <param name="extentId">Extent. Null: all.</param>
        /// <returns>Paths.</returns>
        public static string[] FilesOf(string root, string? extentId = null)
        {
            for (int i = 0; i < 400 && CountDeletes(root) > 0; i++) Thread.Sleep(25);
            string directory = VolumeOf(root);
            lock (_Lock)
            {
                if (_Shared.TryGetValue(root, out StorageNodeHarness? node)) directory = node.Root;
            }
            if (!Directory.Exists(directory)) return Array.Empty<string>();
            return Array.FindAll(Directory.GetFiles(directory, (extentId ?? "*") + ".*" + PepperX.StorageNode.Core.StorageNodeConstants.ShardExtension, SearchOption.AllDirectories), path => !IsSystem(path));
        }

        /// <summary>
        /// The one shard file of an extent. A path that does not exist when there is none.
        /// </summary>
        /// <param name="root">Root directory.</param>
        /// <param name="location">Location of the extent.</param>
        /// <returns>Path.</returns>
        public static string PathOf(string root, string location)
        {
            string[] files = FilesOf(root, location.Substring(location.LastIndexOf('/') + 1));
            return files.Length == 0 ? Path.Combine(root, "none") : files[0];
        }

        /// <summary>
        /// Stop the storage node of a root, and take it out of the databases that know it.
        /// </summary>
        /// <param name="root">Root directory.</param>
        public static void Release(string root)
        {
            StorageNodeService? service;
            StorageNodeHarness? shared;
            List<IMetadataDatabaseDriver>? databases;
            lock (_Lock)
            {
                _Services.Remove(root, out service);
                _Shared.Remove(root, out shared);
                _Databases.Remove(root, out databases);
                _Connections.Remove(root);
            }
            shared?.Dispose();
            if (service == null) return;
            foreach (IMetadataDatabaseDriver db in databases ?? new List<IMetadataDatabaseDriver>())
            {
                try
                {
                    DurableTestHelper.ExecAsync(db, "DELETE FROM storage_volumes WHERE storage_node_id = @p0; ", CancellationToken.None, service.StorageNodeId).GetAwaiter().GetResult();
                    DurableTestHelper.ExecAsync(db, "DELETE FROM storage_nodes WHERE id = @p0;", CancellationToken.None, service.StorageNodeId).GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                    // The database of the test may be gone already.
                }
            }
            service.Dispose();
        }

        /// <summary>
        /// Stop the storage node of a root, so another process can open its volume. The next driver starts it again.
        /// </summary>
        /// <param name="root">Root directory.</param>
        public static void Close(string root)
        {
            StorageNodeService? service;
            lock (_Lock) _Services.Remove(root, out service);
            service?.Dispose();
        }

        private static bool IsSystem(string path)
        {
            // The head is at the start of the file, as JSON.
            byte[] start = new byte[1024];
            try
            {
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int count = file.ReadAtLeast(start, start.Length, false);
                    return System.Text.Encoding.UTF8.GetString(start, 0, count).Contains("\"SystemKind\":\"", StringComparison.Ordinal);
                }
            }
            catch (FileNotFoundException)
            {
                return true;
            }
        }

        private static long CountDeletes(string root)
        {
            const string sql = "SELECT count(*) FROM extent_shards WHERE state = 'Deleting';";
            string? connectionString;
            List<IMetadataDatabaseDriver> databases = new List<IMetadataDatabaseDriver>();
            string? storageNodeId = null;
            lock (_Lock)
            {
                _Connections.TryGetValue(root, out connectionString);
                if (_Databases.TryGetValue(root, out List<IMetadataDatabaseDriver>? known)) databases.AddRange(known);
                if (_Services.TryGetValue(root, out StorageNodeService? service)) storageNodeId = service.StorageNodeId;
            }
            long count = 0;
            foreach (IMetadataDatabaseDriver db in databases)
            {
                try
                {
                    count += Convert.ToInt64(DurableTestHelper.ScalarAsync(db, "SELECT count(*) FROM extent_shards WHERE state = 'Deleting' AND storage_node_id = @p0;", CancellationToken.None, storageNodeId ?? String.Empty).GetAwaiter().GetResult());
                }
                catch (Exception ex) when (ex is ObjectDisposedException || ex is InvalidOperationException || ex is NpgsqlException)
                {
                    // A test that is done with a database.
                }
            }
            if (connectionString == null) return count;
            try
            {
                using (NpgsqlConnection connection = new NpgsqlConnection(connectionString))
                {
                    connection.Open();
                    using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection)) return count + Convert.ToInt64(cmd.ExecuteScalar());
                }
            }
            catch (NpgsqlException)
            {
                return count;
            }
        }

        private static string VolumeOf(string root)
        {
            return Path.Combine(root, "volume");
        }

        private static async Task<StorageNodeService> ServiceOfAsync(string root, CancellationToken token)
        {
            StorageNodeService? service;
            lock (_Lock)
            {
                if (!_Services.TryGetValue(root, out service))
                {
                    StorageNodeSettings settings = new StorageNodeSettings { Backend = StorageBackendEnum.Disk };
                    settings.Volumes = new List<StorageVolumeSettings> { new StorageVolumeSettings { Path = VolumeOf(root), ReservedBytes = 0 } };
                    service = new StorageNodeService(settings);
                    _Services[root] = service;
                }
            }
            await service.WaitForInventoryAsync(token).ConfigureAwait(false);
            return service;
        }
    }
}
