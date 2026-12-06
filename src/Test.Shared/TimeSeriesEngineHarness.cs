namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Runs commands through <see cref="DataTypeCommandParser"/> and an <see cref="IDataTypeEngine"/> (Memory or
    /// Durable) and renders RESP wire text, for the time series engine cases (T-TSR-40 onward). Durable cases get a
    /// fresh database with two nodes over it.
    /// </summary>
    public static class TimeSeriesEngineHarness
    {
        #region Public-Members

        /// <summary>
        /// The frozen command clock of replayed vectors (a wall-clock <c>*</c> timestamp is this instant).
        /// </summary>
        public static readonly DateTime FrozenNow = new DateTime(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc);

        /// <summary>
        /// <see cref="FrozenNow"/> in Unix milliseconds.
        /// </summary>
        public static long FrozenNowMs => new DateTimeOffset(FrozenNow).ToUnixTimeMilliseconds();

        #endregion

        #region Public-Methods

        /// <summary>
        /// A context over a container.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="protocol">Reply protocol.</param>
        /// <param name="frozen">Freeze the clock at <see cref="FrozenNow"/>.</param>
        /// <returns>Context.</returns>
        public static DataTypeContext Context(string containerId, ReplyProtocolEnum protocol, bool frozen)
        {
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(containerId, containerId, 0));
            context.ReplyProtocol = protocol;
            if (frozen) context.NowUtc = FrozenNow;
            return context;
        }

        /// <summary>
        /// Run one command and render its reply; a <see cref="CommandException"/> becomes an error reply.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context (its protocol renders the reply).</param>
        /// <param name="args">Command and arguments.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Wire text.</returns>
        public static async Task<string> RunAsync(IDataTypeEngine engine, DataTypeContext context, string[] args, CancellationToken token = default)
        {
            CommandReply reply;
            try
            {
                DataTypeCommand command = DataTypeCommandParser.Parse(args);
                reply = await command.ExecuteAsync(engine, context, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                reply = CommandReply.Error(e.Message);
            }
            return CommandReplyWire.Render(reply, context.ReplyProtocol);
        }

        /// <summary>
        /// Run one command line (split on spaces).
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="context">Context.</param>
        /// <param name="line">Command line.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Wire text.</returns>
        public static Task<string> RunAsync(IDataTypeEngine engine, DataTypeContext context, string line, CancellationToken token = default)
        {
            return RunAsync(engine, context, line.Split(' ', StringSplitOptions.RemoveEmptyEntries), token);
        }

        /// <summary>
        /// Run a body over a fresh Durable database with two nodes (two drivers, two service stacks) and one
        /// container created in it.
        /// </summary>
        /// <param name="body">Body receiving both stacks and the container id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task WithDurableAsync(Func<ServiceStack, ServiceStack, string, Task> body, CancellationToken token)
        {
            string dbName = await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            try
            {
                await using (IMetadataDatabaseDriver driver1 = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, token).ConfigureAwait(false))
                await using (IMetadataDatabaseDriver driver2 = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, token).ConfigureAwait(false))
                using (ServiceStack node1 = await ServiceStack.CreateAsync(driver1, root, DeleteCoordinationModeEnum.Cluster, "node1", token).ConfigureAwait(false))
                using (ServiceStack node2 = await ServiceStack.CreateAsync(driver2, root, DeleteCoordinationModeEnum.Cluster, "node2", token).ConfigureAwait(false))
                {
                    string id = await NewContainerAsync(driver1, token).ConfigureAwait(false);
                    await body(node1, node2, id).ConfigureAwait(false);
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
                await PostgresTestFixture.DropDatabaseAsync(dbName, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Create a container row directly.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Container id.</returns>
        public static async Task<string> NewContainerAsync(IMetadataDatabaseDriver driver, CancellationToken token)
        {
            string id = "tse-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            await driver.Containers.CreateAsync(new Container { Id = id, Name = id }, token).ConfigureAwait(false);
            return id;
        }

        /// <summary>
        /// The keys of a flat RESP array of bulk strings (RESP2 or RESP3), in order.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Keys.</returns>
        public static List<string> Bulks(string wire)
        {
            List<string> result = new List<string>();
            string[] lines = wire.Split("\r\n");
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("$", StringComparison.Ordinal) && i + 1 < lines.Length && lines[i] != "$-1") result.Add(lines[++i]);
            }
            return result;
        }

        /// <summary>
        /// The integer of an integer reply.
        /// </summary>
        /// <param name="wire">Wire text.</param>
        /// <returns>Value.</returns>
        public static long Integer(string wire)
        {
            if (!wire.StartsWith(":", StringComparison.Ordinal)) throw new InvalidOperationException("Not an integer reply: " + CommandReplyWire.Escape(wire));
            return Int64.Parse(wire.AsSpan(1, wire.Length - 3), NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
