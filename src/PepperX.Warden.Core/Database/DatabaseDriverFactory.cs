namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Mysql;
    using PepperX.Warden.Core.Database.Postgresql;
    using PepperX.Warden.Core.Database.Sqlite;
    using PepperX.Warden.Core.Database.SqlServer;
    using PepperX.Warden.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// Creates the driver for the configured provider: the composition root of Warden's data layer. Thread-safe.
    /// </summary>
    public static class DatabaseDriverFactory
    {
        /// <summary>
        /// Create a driver without initializing it.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <returns>The driver. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="ArgumentException">The provider is unknown.</exception>
        public static DatabaseDriverBase Create(DatabaseSettings settings, LoggingModule? logging = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            switch (settings.Type)
            {
                case DatabaseTypeEnum.Sqlite:
                    return new SqliteDatabaseDriver(settings, logging);
                case DatabaseTypeEnum.Mysql:
                    return new MysqlDatabaseDriver(settings, logging);
                case DatabaseTypeEnum.Postgresql:
                    return new PostgresqlDatabaseDriver(settings, logging);
                case DatabaseTypeEnum.SqlServer:
                    return new SqlServerDatabaseDriver(settings, logging);
                default:
                    throw new ArgumentException("Unknown database type: " + settings.Type, nameof(settings));
            }
        }

        /// <summary>
        /// Create and initialize a driver (database creation, migrations, seeding).
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The initialized driver. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="DatabaseException">Initialization failed.</exception>
        public static async Task<DatabaseDriverBase> CreateAndInitializeAsync(DatabaseSettings settings, LoggingModule? logging = null, CancellationToken token = default)
        {
            DatabaseDriverBase driver = Create(settings, logging);
            try
            {
                await driver.InitializeAsync(token).ConfigureAwait(false);
                return driver;
            }
            catch
            {
                await driver.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }
}
