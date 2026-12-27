namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Services;

    /// <summary>
    /// Command combining (PF11, PF12). Commands on one key run one at a time, and each used to pay for a transaction, a
    /// commit, and (for a string) a file flush while the others waited. Now the commands that reach this node while it is
    /// working on their key wait together, and the next transaction runs all of them, in arrival order, each in a savepoint
    /// of its own. No caller is answered before that transaction has committed, so a reply means what it always did.
    /// A key with no contention is not affected: its command runs at once, in its own transaction.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Internal-Members

        /// <summary>
        /// Whether waiting commands on one key share a transaction. True except in tests and measurements.
        /// </summary>
        internal bool CombineCommands { get; set; } = true;

        #endregion

        #region Private-Members

        // PostgreSQL tracks up to 64 subtransactions (savepoints that wrote) of a transaction in shared memory; past that
        // every other session's visibility checks slow down. It also bounds how long a batch keeps other nodes waiting.
        private const int _MaxCombined = 64;

        // Keys this node is working on, with the commands waiting for each. A key is present exactly while one runner owns
        // it, and only that runner removes it.
        private readonly Dictionary<long, Queue<CombinedCommand>> _Combining = new Dictionary<long, Queue<CombinedCommand>>();
        private readonly object _CombiningLock = new object();

        #endregion

        #region Private-Methods

        private async Task<T> RunCombinedAsync<T>(DataTypeContext context, long[] ordered, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token)
        {
            long key = ordered[0];
            CombinedCommand<T>? waiting = null;
            lock (_CombiningLock)
            {
                if (_Combining.TryGetValue(key, out Queue<CombinedCommand>? queue))
                {
                    waiting = new CombinedCommand<T>(context, body, token);
                    queue.Enqueue(waiting);
                }
                else
                {
                    _Combining[key] = new Queue<CombinedCommand>();
                }
            }
            if (waiting != null) return await waiting.Done.ConfigureAwait(false);

            try
            {
                return await RunLockedAttemptsAsync(context, ordered, body, token).ConfigureAwait(false);
            }
            finally
            {
                List<CombinedCommand>? next = TakeWaiting(key);
                if (next != null)
                {
                    // The batch belongs to its callers, not to this one: none of this call's ambient state goes with it.
                    using (ExecutionContext.SuppressFlow())
                    {
                        _ = Task.Run(() => DrainAsync(key, ordered, next));
                    }
                }
            }
        }

        /// <summary>
        /// The next commands waiting for a key, or null when there are none and the key is released.
        /// </summary>
        private List<CombinedCommand>? TakeWaiting(long key)
        {
            lock (_CombiningLock)
            {
                Queue<CombinedCommand> queue = _Combining[key];
                if (queue.Count == 0)
                {
                    _Combining.Remove(key);
                    return null;
                }
                List<CombinedCommand> batch = new List<CombinedCommand>(Math.Min(queue.Count, _MaxCombined));
                while (batch.Count < _MaxCombined && queue.Count > 0) batch.Add(queue.Dequeue());
                return batch;
            }
        }

        private async Task DrainAsync(long key, long[] ordered, List<CombinedCommand> first)
        {
            List<CombinedCommand>? batch = first;
            while (batch != null)
            {
                bool done = false;
                if (batch.Count > 1)
                {
                    try
                    {
                        done = await RunBatchAsync(ordered, batch).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _Logging?.Debug(_Header + "running " + batch.Count + " combined commands one at a time after " + ex.Message);
                    }
                }
                if (!done)
                {
                    foreach (CombinedCommand command in batch)
                    {
                        command.Reset();
                        await command.RunAloneAsync(this, ordered).ConfigureAwait(false);
                    }
                }
                batch = TakeWaiting(key);
            }
        }

        private static List<string> FenceContainers(List<CombinedCommand> batch)
        {
            List<string> ids = new List<string>();
            foreach (CombinedCommand command in batch)
            {
                string id = command.Context.Container.Id;
                if (!ids.Contains(id)) ids.Add(id);
            }
            return ids;
        }

        /// <summary>
        /// Run several commands on one key in one transaction. An error reply undoes only its own command. Any other
        /// failure before the commit undoes them all and throws, and the caller runs them one at a time.
        /// </summary>
        /// <returns>True when the callers were answered.</returns>
        private async Task<bool> RunBatchAsync(long[] ordered, List<CombinedCommand> batch)
        {
            CancellationToken none = CancellationToken.None;
            PostgresqlEngineSession session;
            NpgsqlConnection connection = await Pg.DataSource.OpenConnectionAsync(none).ConfigureAwait(false);
            await using (new PostgresqlConnectionScope(connection, LogDebug).ConfigureAwait(false))
            {
                NpgsqlTransaction tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, none).ConfigureAwait(false);
                session = new PostgresqlEngineSession(this, connection, tx, true);
                bool committing = false;
                try
                {
                    await session.LockAsync(ordered, null, FenceContainers(batch), none).ConfigureAwait(false);
                    bool open = false;
                    foreach (CombinedCommand command in batch)
                    {
                        if (command.Token.IsCancellationRequested)
                        {
                            command.Hold(new OperationCanceledException(command.Token));
                            continue;
                        }
                        // One savepoint is open at a time; each is released in the round trip that opens the next.
                        await session.ExecuteAsync(open ? Queries.EngineQueries.NextSavepoint : Queries.EngineQueries.Savepoint, none).ConfigureAwait(false);
                        open = true;
                        try
                        {
                            await command.ExecuteAsync(session).ConfigureAwait(false);
                            await session.EndCommandAsync(none).ConfigureAwait(false);
                            session.KeepCommand();
                        }
                        catch (Exception ex) when (ex is CommandException || ex is ShareModeConflictException || PostgresqlNamespaceErrors.IsNamespaceError(ex))
                        {
                            await session.ExecuteAsync(Queries.EngineQueries.RollbackSavepoint, none).ConfigureAwait(false);
                            List<StagedObjectWrite> abandoned = session.DiscardCommand();
                            await session.WaitForFilesAsync(abandoned).ConfigureAwait(false);
                            await AbandonAsync(abandoned).ConfigureAwait(false);
                            command.Hold(ex is ShareModeConflictException ? ex : AsCommandError(ex) ?? ex);
                        }
                    }
                    await session.SettleAsync(none).ConfigureAwait(false);
                    if (BeforeCommitHook != null) await BeforeCommitHook(connection, none).ConfigureAwait(false);
                    committing = true;
                    await tx.CommitAsync(none).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await RollbackAsync(tx, session).ConfigureAwait(false);
                    if (!committing || ex is PostgresException { SqlState: _SerializationFailure or _DeadlockDetected }) throw;

                    // The outcome of the commit is unknown, so running the commands again could apply them twice. Each
                    // caller gets the error, as it does for a command that runs alone.
                    foreach (CombinedCommand command in batch)
                    {
                        command.Hold(ex);
                        command.Complete();
                    }
                    return true;
                }
            }

            try
            {
                await session.AfterCommitAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The commands have committed: nothing that fails from here on may run them again.
                _Logging?.Debug(_Header + "deferred work of combined commands failed: " + ex.Message);
            }
            foreach (CombinedCommand command in batch) command.Complete();
            return true;
        }

        #endregion
    }
}
