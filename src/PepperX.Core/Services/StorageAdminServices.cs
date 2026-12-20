namespace PepperX.Core.Services
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using SyslogLogging;

    /// <summary>
    /// Everything that administrators can see and change of the storage, for REST, WebSocket, and MCP.
    /// </summary>
    public sealed class StorageAdminServices : IAsyncDisposable
    {
        /// <summary>
        /// Controllers, storage nodes, and volumes.
        /// </summary>
        public StorageTopologyService Topology { get; }

        /// <summary>
        /// Protection policies, and the protection of containers.
        /// </summary>
        public ProtectionPolicyService Policies { get; }

        /// <summary>
        /// Jobs, files without a database row, and rebalance plans.
        /// </summary>
        public StorageJobService Jobs { get; }

        /// <summary>
        /// Whether the data is safe.
        /// </summary>
        public StorageHealthService Health { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="storage">Storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="nodeId">Identifier of this controller.</param>
        /// <param name="containers">Containers.</param>
        /// <param name="maintenance">Background work, or null in Memory mode.</param>
        /// <param name="memoryStore">Memory store, or null in Durable mode.</param>
        /// <param name="logging">Logging.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StorageAdminServices(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, string nodeId, ContainerService containers, StorageMaintenance? maintenance, MemoryStore? memoryStore, LoggingModule? logging = null)
        {
            Topology = new StorageTopologyService(db, settings, nodeId, (storage as DistributedExtentStorageDriver)?.Cluster, memoryStore, logging);
            Policies = new ProtectionPolicyService(db, Topology, containers);
            Jobs = new StorageJobService(db, Topology, settings);
            Health = new StorageHealthService(db, Topology, settings, maintenance, logging);
            if (settings.Telemetry.Enabled) Health.StartRefreshing();
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Health.DisposeAsync();
        }
    }
}
