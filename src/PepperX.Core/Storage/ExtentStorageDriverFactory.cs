namespace PepperX.Core.Storage
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Disk;
    using PepperX.Core.Storage.Memory;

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
                case StorageDriverTypeEnum.Disk:
                    return new DiskExtentStorageDriver(settings.Disk);
                case StorageDriverTypeEnum.Memory:
                    return new MemoryExtentStorageDriver(store ?? new MemoryStore(settings.Memory));
                default:
                    throw new ArgumentException("Unsupported storage driver: " + settings.Driver);
            }
        }

        /// <summary>
        /// Create and initialize a driver.
        /// </summary>
        /// <param name="settings">Storage settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>An initialized storage driver.</returns>
        public static async Task<IExtentStorageDriver> CreateAndInitializeAsync(StorageSettings settings, CancellationToken token = default)
        {
            IExtentStorageDriver driver = Create(settings);
            await driver.InitializeAsync(token).ConfigureAwait(false);
            return driver;
        }

        #endregion
    }
}
