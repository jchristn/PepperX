namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// One T-FTS engine environment: an engine (Memory, or Durable node 1), the other node's engine (the same engine
    /// in Memory), and the container both address.
    /// </summary>
    internal sealed class FtsEnv
    {
        #region Internal-Members

        /// <summary>The engine (node 1).</summary>
        internal IDataTypeEngine Engine { get; }

        /// <summary>The other node's engine (Durable), or <see cref="Engine"/> (Memory).</summary>
        internal IDataTypeEngine Other { get; }

        /// <summary>Durable engines.</summary>
        internal bool Durable { get; }

        /// <summary>The services of node 1 (Durable), or null (Memory).</summary>
        internal ServiceStack? Node { get; set; } = null;

        /// <summary>Container id.</summary>
        internal string ContainerId { get; set; } = "c-fts";

        /// <summary>Container name.</summary>
        internal string ContainerName { get; set; } = "fts";

        /// <summary>Commands per transaction in <see cref="BulkAsync"/>.</summary>
        internal int BulkBatch { get; set; } = 500;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="engine">Engine.</param>
        /// <param name="other">Other node's engine.</param>
        /// <param name="durable">Durable engines.</param>
        internal FtsEnv(IDataTypeEngine engine, IDataTypeEngine other, bool durable)
        {
            Engine = engine ?? throw new ArgumentNullException(nameof(engine));
            Other = other ?? throw new ArgumentNullException(nameof(other));
            Durable = durable;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A RESP2 context for the container.
        /// </summary>
        /// <returns>Context.</returns>
        internal DataTypeContext Context()
        {
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(ContainerId, ContainerName, 0));
            context.ReplyProtocol = ReplyProtocolEnum.Resp2;
            return context;
        }

        /// <summary>
        /// Run a command on node 1.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>Wire text.</returns>
        internal Task<string> RunAsync(CancellationToken token, params string[] args)
        {
            return FtsKit.RunAsync(Engine, Context(), token, args);
        }

        /// <summary>
        /// Run a command on node 1 that must not fail.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>Wire text.</returns>
        internal Task<string> OkAsync(CancellationToken token, params string[] args)
        {
            return FtsKit.OkAsync(Engine, Context(), token, args);
        }

        /// <summary>
        /// Sorted matching keys of a query on node 1, comma separated.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Keys.</returns>
        internal Task<string> FindAsync(string index, string query, CancellationToken token)
        {
            return FtsKit.FindAsync(Engine, Context(), token, index, query);
        }

        /// <summary>
        /// Write many keys quickly: commands run in transactions of <see cref="BulkBatch"/>.
        /// </summary>
        /// <param name="count">Commands.</param>
        /// <param name="command">Command for an ordinal.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task BulkAsync(int count, Func<int, string[]> command, CancellationToken token)
        {
            DataTypeContext context = Context();
            for (int start = 0; start < count; start += BulkBatch)
            {
                DataTypeTransactionRequest tx = new DataTypeTransactionRequest();
                int end = Math.Min(count, start + BulkBatch);
                for (int i = start; i < end; i++)
                {
                    DataTypeCommand parsed = DataTypeCommandParser.Parse(CommandArguments.FromStrings(command(i)));
                    tx.Entries.Add(new DataTypeTransactionEntry(context.Clone(), parsed));
                }
                DataTypeTransactionResult result = await Engine.TransactionExecuteAsync(context, tx, token).ConfigureAwait(false);
                Check.True(result.Executed, "bulk transaction executed");
            }
        }

        /// <summary>
        /// Drop every index of the container (Durable cleanup; the database is shared).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task DropAllAsync(CancellationToken token)
        {
            try
            {
                string list = await RunAsync(token, "FT._LIST").ConfigureAwait(false);
                foreach (string name in FtsKit.Items(list)) await RunAsync(token, "FT.DROPINDEX", name).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best effort.
            }
        }

        #endregion
    }
}
