namespace PepperX.Core.Storage
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Disk;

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
        /// <exception cref="NotSupportedException">The driver is not available in this build.</exception>
        /// <exception cref="ArgumentException">The driver type is not supported.</exception>
        public static IExtentStorageDriver Create(StorageSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            switch (settings.Driver)
            {
                case StorageDriverTypeEnum.Disk:
                    return new DiskExtentStorageDriver(settings.Disk);
                case StorageDriverTypeEnum.Memory:
                    throw new NotSupportedException("The Memory storage driver is not available in this build yet.");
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
