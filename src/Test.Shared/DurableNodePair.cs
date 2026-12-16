namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Two Durable nodes over one database and storage root, each with its own services, cache, and engine, and two
    /// containers mapped to databases 0 and 1. Used by the suites that race a node against another.
    /// </summary>
    public sealed class DurableNodePair : IDataTypeContainerResolver
    {
        #region Public-Members

        /// <summary>
        /// The first node's services.
        /// </summary>
        public ServiceStack Stack1 { get; }

        /// <summary>
        /// The second node's services.
        /// </summary>
        public ServiceStack Stack2 { get; }

        /// <summary>
        /// The first node's engine.
        /// </summary>
        public PostgresqlDataTypeEngine Engine1 { get; }

        /// <summary>
        /// The second node's engine.
        /// </summary>
        public PostgresqlDataTypeEngine Engine2 { get; }

        /// <summary>
        /// The container of database 0.
        /// </summary>
        public DataTypeContainer Container { get; }

        /// <summary>
        /// The container of database 1.
        /// </summary>
        public DataTypeContainer Other { get; }

        /// <summary>
        /// The storage root both nodes share.
        /// </summary>
        public string Root { get; }

        #endregion

        #region Constructors-and-Factories

        private DurableNodePair(ServiceStack stack1, ServiceStack stack2, ContainerResponse container, ContainerResponse other, string root)
        {
            Stack1 = stack1;
            Stack2 = stack2;
            Engine1 = stack1.CreateEngine();
            Engine2 = stack2.CreateEngine();
            Container = new DataTypeContainer(container.Id, container.Name, 0);
            Other = new DataTypeContainer(other.Id, other.Name, 1);
            Root = root;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A test case over a fresh pair, skipped when PostgreSQL is not available.
        /// </summary>
        /// <param name="suiteId">Suite ID.</param>
        /// <param name="caseId">Case ID.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Body.</param>
        /// <param name="cache">Enable the containers' read caches.</param>
        /// <returns>Case.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Func<DurableNodePair, CancellationToken, Task> body, bool cache = false)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(suiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(suiteId, caseId, displayName, async ct =>
            {
                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct).ConfigureAwait(false))
                    using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct).ConfigureAwait(false))
                    {
                        ContainerResponse container = await DurableTestHelper.NewContainerAsync(node1, ct, cache).ConfigureAwait(false);
                        ContainerResponse other = await DurableTestHelper.NewContainerAsync(node1, ct, cache).ConfigureAwait(false);
                        await body(new DurableNodePair(node1, node2, container, other, root), ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        /// <summary>
        /// The engine of node <c>i % 2</c>.
        /// </summary>
        /// <param name="i">Node number.</param>
        /// <returns>Engine.</returns>
        public PostgresqlDataTypeEngine Engine(int i)
        {
            return i % 2 == 0 ? Engine1 : Engine2;
        }

        /// <summary>
        /// A new context on a database, with both databases mapped.
        /// </summary>
        /// <param name="database">0 or 1.</param>
        /// <returns>Context.</returns>
        public DataTypeContext Context(int database = 0)
        {
            return new DataTypeContext(database == 0 ? Container : Other) { ContainerResolver = this, ReplyProtocol = ReplyProtocolEnum.Resp3 };
        }

        /// <summary>
        /// Run a command on database 0 of node <c>i % 2</c> and return its RESP3 reply, an error as <c>-text</c>.
        /// </summary>
        /// <param name="i">Node number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Wire text.</returns>
        public Task<string> RunAsync(int i, CancellationToken token, params string[] args)
        {
            return EngineScript.ExecuteAsync(Engine(i), Context(), args, token);
        }

        /// <summary>
        /// The string at a key of a database, or null when the key is missing.
        /// </summary>
        /// <param name="i">Node number.</param>
        /// <param name="database">0 or 1.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Value or null.</returns>
        public async Task<string?> GetAsync(int i, int database, string key, CancellationToken token)
        {
            string wire = await EngineScript.ExecuteAsync(Engine(i), Context(database), new string[] { "GET", key }, token).ConfigureAwait(false);
            if (wire == "_\r\n") return null;
            Check.True(wire.StartsWith("$", StringComparison.Ordinal), "a string expected at " + key + ": " + wire.TrimEnd());
            int start = wire.IndexOf('\n') + 1;
            return wire.Substring(start, wire.Length - start - 2);
        }

        /// <summary>
        /// The number of transactions waiting for a key's lock.
        /// </summary>
        /// <param name="lockId">Lock ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Waiters.</returns>
        public async Task<long> WaitersAsync(long lockId, CancellationToken token)
        {
            object? count = await DurableTestHelper.ScalarAsync(Stack1.Db,
                "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND ((classid::bigint << 32) | objid::bigint) = @p0;", token, lockId).ConfigureAwait(false);
            return Convert.ToInt64(count, CultureInfo.InvariantCulture);
        }

        /// <inheritdoc/>
        public Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
        {
            DataTypeContainer? found = databaseIndex == 0 ? Container : databaseIndex == 1 ? Other : null;
            return Task.FromResult(found);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<DataTypeContainer>> ListDatabasesAsync(CancellationToken token = default)
        {
            return Task.FromResult<IReadOnlyList<DataTypeContainer>>(new List<DataTypeContainer> { Container, Other });
        }

        #endregion
    }
}
