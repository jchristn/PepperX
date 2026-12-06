namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// <c>MULTI</c>/<c>EXEC</c>/<c>WATCH</c> over the mode's <see cref="IDataTypeTransactionEngine"/> (D10), shared by
    /// RESP and any other protocol that keeps a per-connection <see cref="TransactionState"/>. <c>WATCH</c> records
    /// each key's version (bumped by every write on every protocol, by expiry, and by eviction); <c>EXEC</c> hands
    /// the queue and the watches to the engine, which takes every key lock (or a container gate for a
    /// container-wide command), compares the versions inside the locks, and runs the queue atomically with one
    /// clock for every command. Queuing errors (<c>EXECABORT</c>) and the queue limit are checked here.
    /// </summary>
    public sealed class TransactionCoordinator
    {
        #region Public-Members

        /// <summary>
        /// The <c>EXECABORT</c> error.
        /// </summary>
        public static string ExecAbortError
        {
            get
            {
                return "EXECABORT Transaction discarded because of previous errors.";
            }
        }

        /// <summary>
        /// The most commands one transaction may queue (<c>Resp.MaxTransactionCommands</c>).
        /// </summary>
        public int MaxCommands
        {
            get
            {
                return _Settings.MaxTransactionCommands;
            }
        }

        #endregion

        #region Private-Members

        private readonly IDataTypeEngine _Engine;
        private readonly RespSettings _Settings;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="engine">The mode's engine.</param>
        /// <param name="settings">RESP settings (live).</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public TransactionCoordinator(IDataTypeEngine engine, RespSettings settings)
        {
            _Engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The error for a command queued beyond <see cref="MaxCommands"/>, or null when there is room.
        /// </summary>
        /// <param name="queued">Commands already queued.</param>
        /// <returns>Error text, or null.</returns>
        public string? QueueLimitError(int queued)
        {
            if (queued < _Settings.MaxTransactionCommands) return null;
            return "ERR the transaction already has " + queued + " queued commands; the limit is " + _Settings.MaxTransactionCommands + " (Resp.MaxTransactionCommands)";
        }

        /// <summary>
        /// <c>WATCH</c>: record the current version of each key (a key watched twice keeps its first version, as
        /// Redis keeps the first watch).
        /// </summary>
        /// <param name="state">Connection state.</param>
        /// <param name="context">Context of the connection's current database.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WatchAsync(TransactionState state, DataTypeContext context, IReadOnlyList<string> keys, CancellationToken token = default)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            foreach (string key in keys)
            {
                bool already = false;
                foreach (DataTypeWatch w in state.Watches)
                {
                    if (String.Equals(w.Key, key, StringComparison.Ordinal) && String.Equals(w.Container.Id, context.Container.Id, StringComparison.Ordinal))
                    {
                        already = true;
                        break;
                    }
                }
                if (already) continue;
                KeyVersionResult version = await _Engine.ValueVersionAsync(context, new KeyRequest { Key = key }, token).ConfigureAwait(false);
                state.Watches.Add(new DataTypeWatch(context.Container, key, version, true));
            }
        }

        /// <summary>
        /// <c>EXEC</c>: run the queued entries atomically under the watches. Every entry without a fixed clock shares
        /// one time (Memory: now; Durable: the database clock the engine reads once). Ends the transaction and
        /// clears the watches whatever the outcome.
        /// </summary>
        /// <param name="state">Connection state.</param>
        /// <param name="context">Context of the connection (source and reply protocol).</param>
        /// <param name="entries">Queued entries with their own contexts (a queued <c>SELECT</c> changes later ones).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result: not executed when a watched key changed.</returns>
        public async Task<DataTypeTransactionResult> ExecuteAsync(TransactionState state, DataTypeContext context, List<DataTypeTransactionEntry> entries, CancellationToken token = default)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (entries == null) throw new ArgumentNullException(nameof(entries));

            DataTypeTransactionRequest request = new DataTypeTransactionRequest();
            request.Watches.AddRange(state.Watches);
            request.Entries.AddRange(entries);
            state.EndMulti();
            state.Unwatch();

            DataTypeTransactionResult result = await _Engine.TransactionExecuteAsync(context, request, token).ConfigureAwait(false);
            PepperXTelemetry.TransactionCompleted(result.Executed ? "executed" : "aborted");
            return result;
        }

        /// <summary>
        /// Check the watches without running anything (a transaction whose queue is empty, or holds only connection
        /// commands, still fails when a watched key changed).
        /// </summary>
        /// <param name="state">Connection state.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when every watched key is unchanged.</returns>
        public async Task<bool> WatchesHoldAsync(TransactionState state, DataTypeContext context, CancellationToken token = default)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (state.Watches.Count == 0) return true;
            DataTypeTransactionRequest request = new DataTypeTransactionRequest();
            request.Watches.AddRange(state.Watches);
            DataTypeTransactionResult result = await _Engine.TransactionExecuteAsync(context, request, token).ConfigureAwait(false);
            return result.Executed;
        }

        #endregion
    }
}
