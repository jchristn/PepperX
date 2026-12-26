namespace PepperX.Core.Storage
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Memory;
    using SyslogLogging;

    /// <summary>
    /// Composition root for the extent storage layer: builds the driver <c>Storage.Driver</c> names.
    /// </summary>
    public static class ExtentStorageDriverFactory
    {
        #region Public-Methods

        /// <summary>
        /// Create a driver for the configured storage type.
        /// </summary>
        /// <param name="settings">Storage settings.</param>
        /// <returns>A storage driver (not yet initialized).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="ArgumentException">The driver type is not supported.</exception>
        public static IExtentStorageDriver Create(StorageSettings settings)
        {
            return Create(settings, null);
        }

        /// <summary>
        /// Create a driver for the configured storage type. A Memory driver adapts <paramref name="store"/>, which
        /// the server shares with the Memory metadata driver; when it is null a new store is built from
        /// <c>Storage.Memory</c>.
        /// </summary>
        /// <param name="settings">Storage settings.</param>
        /// <param name="store">The node's Memory store, or null.</param>
        /// <returns>A storage driver (not yet initialized).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="ArgumentException">The driver type is not supported.</exception>
        public static IExtentStorageDriver Create(StorageSettings settings, MemoryStore? store)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            switch (settings.Driver)
            {
                case StorageDriverTypeEnum.Memory:
                    return new MemoryExtentStorageDriver(store ?? new MemoryStore(settings.Memory));
                default:
                    throw new ArgumentException("The storage driver " + settings.Driver + " needs a database.");
            }
        }

        /// <summary>
        /// Build and start the storage of a Durable node: shards on storage nodes, which its database keeps track of. When no separate
        /// storage node is configured, this process hosts one.
        /// </summary>
        /// <param name="settings">Storage settings.</param>
        /// <param name="db">Database.</param>
        /// <param name="nodeId">Identifier of this node.</param>
        /// <param name="logging">Logging. May be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="isConversion">True for the conversion tool only: the database may hold extents in the old format.</param>
        /// <param name="liveness">Registry that shows the driver's loops, or null.</param>
        /// <returns>Initialized driver. The caller disposes it.</returns>
        /// <exception cref="InvalidOperationException">The database and the settings do not fit together. The message says what to do.</exception>
        public static async Task<DistributedExtentStorageDriver> CreateDistributedAsync(StorageSettings settings, IMetadataDatabaseDriver db, string nodeId, LoggingModule? logging, CancellationToken token = default, bool isConversion = false, LivenessRegistry? liveness = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(db);
            if (db.Shards == null || db.StorageCluster == null) throw new InvalidOperationException("The database does not keep storage nodes. Durable mode needs PostgreSQL.");
            long legacy = isConversion ? 0 : await db.StorageCluster.CountExtentsAsync(StorageDriverTypeEnum.Disk, token).ConfigureAwait(false);
            if (legacy > 0) throw new InvalidOperationException("The database holds " + legacy + " extents in the old .pxe format. Stop every controller and run \"dotnet PepperX.Server.dll convert-storage\". Nothing was changed.");

            DistributedExtentStorageDriver driver = new DistributedExtentStorageDriver(new StorageCluster(db, settings.Distributed, nodeId, logging) { Liveness = liveness }, db.Shards, logging);
            try
            {
                await driver.InitializeAsync(token).ConfigureAwait(false);
                return driver;
            }
            catch (Exception)
            {
                await driver.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        #endregion
    }
}
