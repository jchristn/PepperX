namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Transactions of the Durable engine (D10): the whole batch runs in one PostgreSQL transaction holding every
    /// key's advisory lock, taken in ascending order before the watches are checked. Each entry runs under a
    /// savepoint, so a <see cref="CommandException"/> undoes only that entry (its reply is the error, as in Redis),
    /// while any other exception rolls the whole batch back. Events are published once, after commit.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Transactions

        /// <inheritdoc/>
        public async Task<DataTypeTransactionResult> TransactionExecuteAsync(DataTypeContext context, DataTypeTransactionRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (request == null) throw new ArgumentNullException(nameof(request));

            List<DataTypeLockKey> lockKeys = request.GetLockKeys();
            long[] ids = new long[lockKeys.Count];
            for (int i = 0; i < lockKeys.Count; i++) ids[i] = KeyLockOrder.LockId(lockKeys[i].ContainerId, lockKeys[i].Key);
            long[] ordered = KeyLockOrder.Order(ids);

            // M15-03: one span per Durable MULTI/EXEC; M15-01: transactions by outcome.
            Activity? activity = DataTypeTelemetry.StartDurableTransaction(true, ordered.Length);
            activity?.SetTag("pepperx.commands", request.Entries.Count);
            string outcome = DataTypeTelemetry.OutcomeError;
            try
            {
                DataTypeTransactionResult result = await TransactionExecuteLockedAsync(context, request, ordered, token).ConfigureAwait(false);
                outcome = result.Executed ? DataTypeTelemetry.OutcomeExecuted : DataTypeTelemetry.OutcomeWatchAborted;
                return result;
            }
            catch (Exception ex)
            {
                PepperXTelemetry.RecordException(activity, ex);
                throw;
            }
            finally
            {
                DataTypeTelemetry.RecordTransaction(outcome);
                if (activity != null)
                {
                    activity.SetTag("pepperx.outcome", outcome);
                    activity.Dispose();
                }
            }
        }

        private async Task<DataTypeTransactionResult> TransactionExecuteLockedAsync(DataTypeContext context, DataTypeTransactionRequest request, long[] ordered, CancellationToken token)
        {

            for (int attempt = 0; ; attempt++)
            {
                PostgresqlEngineSession? done = null;
                DataTypeTransactionResult? executed = null;
                NpgsqlConnection connection = await Pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false);
                await using (new PostgresqlConnectionScope(connection, LogDebug).ConfigureAwait(false))
                {
                    NpgsqlTransaction tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, token).ConfigureAwait(false);
                    PostgresqlEngineSession session = new PostgresqlEngineSession(this, connection, tx, true);
                    bool committed = false;
                    try
                    {
                        await session.LockAsync(ordered, context.NowUtc, token).ConfigureAwait(false);

                        foreach (DataTypeWatch watch in request.Watches)
                        {
                            Extent? e = await session.GetAsync(watch.Container, watch.Key, token).ConfigureAwait(false);
                            KeyVersionResult current = e == null
                                ? new KeyVersionResult()
                                : new KeyVersionResult { Exists = true, ExtentId = e.Id, Version = e.Version, ValueType = e.ValueType };
                            if (!watch.IsUnchanged(current))
                            {
                                await RollbackAsync(tx, session).ConfigureAwait(false);
                                return new DataTypeTransactionResult { Executed = false };
                            }
                        }

                        DateTime now = session.Now;
                        DataTypeTransactionResult result = new DataTypeTransactionResult { Executed = true };
                        _Ambient.Value = session;
                        try
                        {
                            foreach (DataTypeTransactionEntry entry in request.Entries)
                            {
                                DataTypeContext entryContext = entry.Context.Clone();
                                if (!entryContext.NowUtc.HasValue) entryContext.NowUtc = now;
                                try
                                {
                                    result.Replies.Add(await entry.Command.ExecuteAsync(this, entryContext, token).ConfigureAwait(false));
                                }
                                catch (CommandException ex)
                                {
                                    result.Replies.Add(CommandReply.Error(ex.Message));
                                }
                            }
                        }
                        finally
                        {
                            _Ambient.Value = null;
                        }

                        await session.SettleAsync(token).ConfigureAwait(false);
                        if (BeforeCommitHook != null) await BeforeCommitHook(connection, token).ConfigureAwait(false);
                        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                        committed = true;
                        done = session;
                        executed = result;
                        await session.ReadBackAfterCommitAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!committed && attempt < _ConflictRetries && IsTransient(ex))
                    {
                        await RollbackAsync(tx, session).ConfigureAwait(false);
                        _Logging?.Debug(_Header + "retrying transaction after " + ex.Message);
                    }
                    catch (Exception)
                    {
                        if (!committed) await RollbackAsync(tx, session).ConfigureAwait(false);
                        throw;
                    }
                }
                if (done != null && executed != null)
                {
                    // After the connection is back in the pool (see RunLockedAsync).
                    await done.AfterCommitAsync().ConfigureAwait(false);
                    return executed;
                }
                await Task.Delay(5 * (attempt + 1), token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
