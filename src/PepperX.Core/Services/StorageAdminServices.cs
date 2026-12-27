namespace PepperX.Core.Services
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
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
        /// The in-process registry of this controller's liveness loops (archive/FILE_PROTOCOLS_PLAN.md F27): the sub-second and
        /// lease-keeping loops that stay hosted services report their ticks to it.
        /// </summary>
        public LivenessRegistry Liveness { get; }

        /// <summary>
        /// This controller's job host (archive/FILE_PROTOCOLS_PLAN.md F27): the workers of every registered job kind and the scheduler.
        /// The <c>Rename</c> kind (F25) is registered here in Durable mode; the server registers the kinds whose services it
        /// owns, then calls <see cref="JobHostService.Start"/>.
        /// </summary>
        public JobHostService JobHost { get; }

        /// <summary>
        /// Jobs of every kind, their schedules, and the liveness loops, for the admin API (archive/FILE_PROTOCOLS_PLAN.md F27).
        /// </summary>
        public JobService JobAdmin { get; }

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
        /// <param name="liveness">Registry of this controller's loops, or null for one of its own.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StorageAdminServices(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, string nodeId, ContainerService containers, StorageMaintenance? maintenance, MemoryStore? memoryStore, LoggingModule? logging = null, LivenessRegistry? liveness = null)
        {
            Topology = new StorageTopologyService(db, settings, nodeId, (storage as DistributedExtentStorageDriver)?.Cluster, memoryStore, logging);
            Policies = new ProtectionPolicyService(db, Topology, containers);
            Jobs = new StorageJobService(db, Topology, settings);
            Health = new StorageHealthService(db, Topology, settings, maintenance, logging);
            Liveness = liveness ?? new LivenessRegistry();
            JobHost = new JobHostService(db, settings, nodeId, Liveness, logging);
            Health.UseJobs(JobHost);
            if (db.RenameJobs != null) JobHost.Register(new RenameJobHandler(db, settings));
            JobAdmin = new JobService(db, settings, JobHost, Jobs, Liveness);
            if (settings.Telemetry.Enabled) Health.StartRefreshing(Liveness);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await JobHost.DisposeAsync().ConfigureAwait(false);
            await Health.DisposeAsync().ConfigureAwait(false);
        }
    }
}
