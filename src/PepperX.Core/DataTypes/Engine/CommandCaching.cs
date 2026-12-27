namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Memory;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting;

    /// <summary>
    /// The keys that data type commands, transactions, and scripts change, so that what file protocol clients cache of them is taken
    /// back first (archive/FILE_PROTOCOLS_PLAN.md FP13). Of a transaction or a script it is taken back again once all of it has committed.
    /// </summary>
    internal sealed class CommandCaching : IAsyncDisposable
    {
        #region Private-Members

        private readonly CachingGrantService _Caching;
        private readonly List<CachingChange> _Changes = new List<CachingChange>();
        // What has been asked for, so that a script that writes one key many times asks once.
        private readonly HashSet<DataTypeLockKey> _Keys = new HashSet<DataTypeLockKey>();
        private readonly object _Lock = new object();

        #endregion

        #region Constructors-and-Factories

        private CommandCaching(CachingGrantService caching)
        {
            _Caching = caching;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// After the commit: take back what was granted meanwhile.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            foreach (CachingChange change in _Changes) await change.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a command that writes.
        /// </summary>
        /// <typeparam name="TResult">Result.</typeparam>
        /// <param name="caching">Caching grants.</param>
        /// <param name="command">Command.</param>
        /// <param name="context">Context.</param>
        /// <param name="isInMemory">The engine holds its container's gate for the whole transaction or script, so nothing can be looked up
        /// or waited for within one: what a script writes that it did not declare is taken back after it only.</param>
        /// <param name="run">Runs it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What it returned.</returns>
        internal static async Task<TResult> ExecuteAsync<TResult>(CachingGrantService caching, DataTypeCommand command, DataTypeContext context, bool isInMemory, Func<Task<TResult>> run, CancellationToken token)
        {
            CommandCaching? batch = context.Caching;
            if (batch != null)
            {
                await batch.IncludeAsync(command, context, token, isInMemory).ConfigureAwait(false);
                return await run().ConfigureAwait(false);
            }
            await using (CommandCaching own = new CommandCaching(caching))
            {
                await own.IncludeAsync(command, context, token).ConfigureAwait(false);
                return await run().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Run a transaction.
        /// </summary>
        /// <param name="caching">Caching grants; null for none.</param>
        /// <param name="request">Transaction.</param>
        /// <param name="run">Runs it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What it returned.</returns>
        internal static async Task<DataTypeTransactionResult> TransactionAsync(CachingGrantService? caching, DataTypeTransactionRequest request, Func<Task<DataTypeTransactionResult>> run, CancellationToken token)
        {
            if (caching == null) return await run().ConfigureAwait(false);
            await using (CommandCaching batch = new CommandCaching(caching))
            {
                try
                {
                    foreach (DataTypeTransactionEntry entry in request.Entries)
                    {
                        if (entry.Command.Spec.IsWrite) await batch.IncludeAsync(entry.Command, entry.Context, token).ConfigureAwait(false);
                        entry.Context.Caching = batch;
                    }
                    return await run().ConfigureAwait(false);
                }
                finally
                {
                    foreach (DataTypeTransactionEntry entry in request.Entries) entry.Context.Caching = null;
                }
            }
        }

        /// <summary>
        /// Run a script. What it writes is known only as it runs; writes that only a client has of the keys it declares are fetched
        /// before it takes its locks, which they would wait for.
        /// </summary>
        /// <param name="caching">Caching grants; null for none.</param>
        /// <param name="context">Context.</param>
        /// <param name="request">Script.</param>
        /// <param name="run">Runs it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What it returned.</returns>
        internal static async Task<ScriptExecutionResult> ScriptAsync(CachingGrantService? caching, DataTypeContext context, ScriptExecutionRequest request, Func<Task<ScriptExecutionResult>> run, CancellationToken token)
        {
            // One queued in MULTI belongs to the transaction.
            if (caching == null || request.ReadOnly || context.Caching != null) return await run().ConfigureAwait(false);
            foreach (DataTypeLockKey key in request.Keys) await caching.RecallWritesAsync(key.ContainerId, key.Key, token).ConfigureAwait(false);
            await using (CommandCaching batch = new CommandCaching(caching))
            {
                context.Caching = batch;
                try
                {
                    return await run().ConfigureAwait(false);
                }
                finally
                {
                    context.Caching = null;
                }
            }
        }

        #endregion

        #region Private-Methods

        private async ValueTask IncludeAsync(DataTypeCommand command, DataTypeContext context, CancellationToken token, bool later = false)
        {
            string container = context.Container.Id;
            if (command.IsContainerWide)
            {
                await AddAsync(container, Array.Empty<string>(), true, later, token).ConfigureAwait(false);
                if (!String.Equals(command.Name, "FLUSHALL", StringComparison.Ordinal) || context.ContainerResolver == null) return;
                foreach (DataTypeContainer database in await context.ContainerResolver.ListDatabasesAsync(token).ConfigureAwait(false))
                    await AddAsync(database.Id, Array.Empty<string>(), true, later, token).ConfigureAwait(false);
                return;
            }

            List<string>? changed = null;
            IReadOnlyList<string> keys = command.Keys;
            if (keys.Count > 0 && !MemoryShareModes.IsAbout(command.Spec))
            {
                IReadOnlyList<RespKeySpec>? specs = DataTypeCommandCatalog.Table.Find(command.Spec.Name)?.KeySpecs;
                for (int i = 0; i < keys.Count; i++)
                {
                    FileShareAccessEnum? access = MemoryShareModes.AccessOf(command.Spec, command.Request, specs, i);
                    if (access != FileShareAccessEnum.Write && access != FileShareAccessEnum.Delete) continue;
                    lock (_Lock)
                    {
                        if (!_Keys.Add(new DataTypeLockKey(container, keys[i]))) continue;
                    }
                    (changed ??= new List<string>()).Add(keys[i]);
                }
            }
            if (changed != null) await AddAsync(container, changed, false, later, token).ConfigureAwait(false);

            // COPY and MOVE can write to another database's container.
            int? target = (command.Request as KeyCopyRequest)?.DestinationDatabase ?? (command.Request as KeyMoveRequest)?.DestinationDatabase;
            if (!target.HasValue || context.ContainerResolver == null) return;
            DataTypeContainer? other;
            try
            {
                other = await context.ContainerResolver.ResolveDatabaseAsync(target.Value, token).ConfigureAwait(false);
            }
            catch (CommandException)
            {
                // The command says so itself.
                return;
            }
            string? moved = (command.Request as KeyCopyRequest)?.Destination ?? (command.Request as KeyMoveRequest)?.Key;
            if (other != null && moved != null) await AddAsync(other.Id, new string[] { moved }, false, later, token).ConfigureAwait(false);
        }

        private async ValueTask AddAsync(string containerId, IReadOnlyCollection<string> keys, bool whole, bool later, CancellationToken token)
        {
            CachingChange? change = await _Caching.BeginAsync(containerId, keys, null, whole, token, later).ConfigureAwait(false);
            if (change == null) return;
            lock (_Lock) _Changes.Add(change);
        }

        #endregion
    }
}
