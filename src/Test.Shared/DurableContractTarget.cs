namespace Test.Shared
{
    using System;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// The Durable target of the engine contract suite (T-ENG): one fresh database and storage root for the run,
    /// containers <c>teng-db0</c> to <c>teng-db15</c> (the ids <c>ContractContainerResolver</c> maps), and a fresh
    /// <see cref="PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine"/> per case over containers emptied
    /// before the case. A versioned target (V23) enables versioning on every container and turns on the engine's
    /// strict version checks, so a command that changes a structured value without keeping its prior version fails.
    /// </summary>
    public sealed class DurableContractTarget
    {
        #region Public-Members

        /// <summary>
        /// Whether the target can run (PostgreSQL reachable).
        /// </summary>
        public static bool IsAvailable => PostgresTestFixture.IsAvailable();

        #endregion

        #region Private-Members

        private string? _Database;
        private string? _Root;
        private IMetadataDatabaseDriver? _Driver;
        private ServiceStack? _Stack;
        private readonly bool _Versioned;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="versioned">Enable versioning on the containers and strict version checks on each engine.</param>
        public DurableContractTarget(bool versioned = false)
        {
            _Versioned = versioned;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the database, storage, service stack, and the sixteen containers.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async ValueTask BeforeAsync(CancellationToken token)
        {
            _Database = await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
            _Root = StorageTestHelper.NewRoot();
            _Driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(_Database), null, token).ConfigureAwait(false);
            _Stack = await ServiceStack.CreateAsync(_Driver, _Root, DeleteCoordinationModeEnum.Cluster, null, token).ConfigureAwait(false);
            for (int i = 0; i < 16; i++)
            {
                string id = "teng-db" + i.ToString(CultureInfo.InvariantCulture);
                await _Driver.Containers.CreateAsync(new Container
                {
                    Id = id,
                    Name = id,
                    VersioningState = _Versioned ? ContainerVersioningStateEnum.Enabled : ContainerVersioningStateEnum.Unversioned
                }, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Drop everything.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async ValueTask AfterAsync(CancellationToken token)
        {
            _Stack?.Dispose();
            if (_Driver != null) await _Driver.DisposeAsync().ConfigureAwait(false);
            if (_Root != null) StorageTestHelper.Cleanup(_Root);
            if (_Database != null) await PostgresTestFixture.DropDatabaseAsync(_Database, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Empty the containers and return a fresh engine.
        /// </summary>
        /// <returns>Engine.</returns>
        public IDataTypeEngine CreateEngine()
        {
            if (_Stack == null || _Driver == null) throw new InvalidOperationException("The Durable contract target was not started.");
            DurableTestHelper.ExecAsync(_Driver, "DELETE FROM extents WHERE container_id LIKE 'teng-db%'; UPDATE containers SET object_count = 0, total_bytes = 0, noncurrent_version_count = 0, noncurrent_bytes = 0, delete_marker_count = 0 WHERE id LIKE 'teng-db%';", CancellationToken.None)
                .GetAwaiter().GetResult();
            IDataTypeEngine engine = _Stack.CreateEngine();
            if (_Versioned && engine is PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine durable) durable.StrictVersionChecks = true;
            return engine;
        }

        #endregion
    }
}
