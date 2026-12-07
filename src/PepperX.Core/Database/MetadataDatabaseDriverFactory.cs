namespace PepperX.Core.Database
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Composition root for the metadata database layer.
    /// </summary>
    public static class MetadataDatabaseDriverFactory
    {
        #region Public-Methods

        /// <summary>
        /// Create a driver for the configured provider.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="store">For the Memory provider: the node's store, shared with the Memory storage driver.
        /// When null, a new store with default settings is created and owned by the driver.</param>
        /// <returns>A database driver.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="ArgumentException">The provider type is not supported.</exception>
        public static IMetadataDatabaseDriver Create(DatabaseSettings settings, LoggingModule? logging = null, MemoryStore? store = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            switch (settings.Type)
            {
                case DatabaseTypeEnum.Postgresql:
                    return new PostgresqlMetadataDatabaseDriver(settings, logging);
                case DatabaseTypeEnum.Memory:
                    return store != null ? new MemoryMetadataDatabaseDriver(store, false) : new MemoryMetadataDatabaseDriver(new MemoryStore(), true);
                default:
                    throw new ArgumentException("Unsupported database type: " + settings.Type);
            }
        }

        /// <summary>
        /// Create and initialize a driver.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>An initialized database driver.</returns>
        public static async Task<IMetadataDatabaseDriver> CreateAndInitializeAsync(DatabaseSettings settings, LoggingModule? logging = null, CancellationToken token = default)
        {
            IMetadataDatabaseDriver driver = Create(settings, logging);
            await driver.InitializeAsync(token).ConfigureAwait(false);
            return driver;
        }

        /// <summary>
        /// Create and initialize a driver, passing the node's Memory store for the Memory provider.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="store">The node's Memory store, or null.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>An initialized database driver.</returns>
        public static async Task<IMetadataDatabaseDriver> CreateAndInitializeAsync(DatabaseSettings settings, MemoryStore? store, LoggingModule? logging, CancellationToken token)
        {
            IMetadataDatabaseDriver driver = Create(settings, logging, store);
            await driver.InitializeAsync(token).ConfigureAwait(false);
            return driver;
        }

        #endregion
    }
}
