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
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Transactions of the Durable engine (D10): the whole batch runs in one PostgreSQL transaction holding every
    /// key's advisory lock, taken in ascending order before the watches are checked. Each entry runs under a
    /// savepoint, so a <see cref="CommandException"/> undoes only that entry (its reply is the error, as in Redis),
    /// while any other exception rolls the whole batch back. Events are published once, after commit. A script is the
    /// same kind of transaction, whose commands are chosen as it runs.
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
                DataTypeTransactionResult result = await CommandCaching.TransactionAsync(CachingGrants, request, () => TransactionExecuteLockedAsync(context, request, ordered, token), token).ConfigureAwait(false);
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

        /// <inheritdoc/>
        public Task<ScriptExecutionResult> ScriptExecuteAsync(DataTypeContext context, ScriptExecutionRequest request, CancellationToken token = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (request == null) throw new ArgumentNullException(nameof(request));
            return CommandCaching.ScriptAsync(CachingGrants, context, request, () => ScriptExecuteCoreAsync(context, request, token), token);
        }

        private async Task<ScriptExecutionResult> ScriptExecuteCoreAsync(DataTypeContext context, ScriptExecutionRequest request, CancellationToken token)
        {
            long[] ids = new long[request.Keys.Count];
            for (int i = 0; i < request.Keys.Count; i++) ids[i] = KeyLockOrder.LockId(request.Keys[i].ContainerId, request.Keys[i].Key);
            long[] ordered = KeyLockOrder.Order(ids);

            PostgresqlEngineSession? ambient = _Ambient.Value;
            if (ambient != null && ReferenceEquals(ambient.Engine, this))
            {
                // A script queued in MULTI is part of the batch: the batch commits, retries, or undoes it. It takes no slot,
                // because the batch already holds its connection and locks, and waiting with those could deadlock.
                await ambient.LockMoreAsync(ordered, token).ConfigureAwait(false);
                try
                {
                    return await RunScriptBodyAsync(ambient, context, request, token).ConfigureAwait(false);
                }
                catch (CommandException ex)
                {
                    // The host's reason for stopping the script. As a command error the batch would record it and commit.
                    throw new ScriptAbortedException(ex);
                }
            }

            using (Activity? activity = DataTypeTelemetry.StartDurableTransaction(false, ordered.Length))
            {
                activity?.SetTag("pepperx.script", true);
                try
                {
                    return await ScriptSlots.RunAsync(
                        release =>
                        {
                            request.Starting?.Invoke();
                            return RunTransactionAttemptsAsync(context, ordered, true, true, session => RunScriptAttemptAsync(session, context, request, token), request.Committing, request.CommitFailed, () =>
                            {
                                release();
                                request.Slot?.Dispose();
                            }, token, token);
                        },
                        token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    PepperXTelemetry.RecordException(activity, ex);
                    throw;
                }
            }
        }

        private async Task<TransactionOutcome<ScriptExecutionResult>> RunScriptAttemptAsync(PostgresqlEngineSession session, DataTypeContext context, ScriptExecutionRequest request, CancellationToken token)
        {
            _Ambient.Value = session;
            try
            {
                ScriptExecutionResult result = await RunScriptBodyAsync(session, context, request, token).ConfigureAwait(false);
                return new TransactionOutcome<ScriptExecutionResult>(result, true);
            }
            finally
            {
                _Ambient.Value = null;
            }
        }

        /// <summary>
        /// Run a script body in an open transaction. Returning means its writes are to be kept; throwing means everything in
        /// the transaction must be undone.
        /// </summary>
        private static async Task<ScriptExecutionResult> RunScriptBodyAsync(PostgresqlEngineSession session, DataTypeContext context, ScriptExecutionRequest request, CancellationToken token)
        {
            PostgresqlScriptSession commands = new PostgresqlScriptSession(session, context, request, context.NowUtc ?? session.Now, token);
            CommandReply reply;
            bool raised = false;
            session.RunsScript = true;
            try
            {
                reply = await request.Body(commands, token).ConfigureAwait(false);
            }
            catch (CommandException ex)
            {
                // The script's own error, raised or not caught: what it wrote before stands, as in Redis.
                reply = CommandReply.Error(ex.Message);
                raised = true;
            }
            catch (Exception ex)
            {
                commands.Abort(ex);
                reply = CommandReply.Nil;
            }
            finally
            {
                session.RunsScript = false;
            }
            commands.Close();
            return new ScriptExecutionResult(reply, commands.HasWritten) { RaisedError = raised, Attempts = session.Attempt + 1, Commands = commands.Commands };
        }

        private Task<DataTypeTransactionResult> TransactionExecuteLockedAsync(DataTypeContext context, DataTypeTransactionRequest request, long[] ordered, CancellationToken token)
        {
            ScriptService? scripts = null;
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command is ScriptCommand) scripts ??= entry.Context.Scripts?.Service;
            }
            if (scripts == null) return RunTransactionAttemptsAsync(context, ordered, false, false, session => RunEntriesAsync(session, request, token, token), null, null, null, token, token);
            return scripts.RunBatchAsync(request, run => RunTransactionAttemptsAsync(context, ordered, false, true, session =>
            {
                run.Effects.Clear();
                return RunEntriesAsync(session, request, run.Caller, run.Token);
            }, run.TryCommit, run.CommitFailed, () => request.Slot?.Dispose(), run.WaitToken, run.Token), token);
        }

        /// <summary>
        /// Run the entries of a <c>MULTI</c> batch in an open transaction whose locks are held.
        /// </summary>
        private async Task<TransactionOutcome<DataTypeTransactionResult>> RunEntriesAsync(PostgresqlEngineSession session, DataTypeTransactionRequest request, CancellationToken scriptToken, CancellationToken token)
        {
            foreach (DataTypeWatch watch in request.Watches)
            {
                Extent? e = await session.GetAsync(watch.Container, watch.Key, token).ConfigureAwait(false);
                KeyVersionResult current = e == null
                    ? new KeyVersionResult()
                    : new KeyVersionResult { Exists = true, ExtentId = e.Id, Version = e.Version, ValueType = e.ValueType };
                if (!watch.IsUnchanged(current)) return new TransactionOutcome<DataTypeTransactionResult>(new DataTypeTransactionResult { Executed = false }, false);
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
                    session.CommandIsReadOnly = entry.Command.Spec.IsReadOnly;
                    try
                    {
                        result.Replies.Add(await entry.Command.ExecuteAsync(this, entryContext, entry.Command is ScriptCommand ? scriptToken : token).ConfigureAwait(false));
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
            return new TransactionOutcome<DataTypeTransactionResult>(result, true);
        }

        /// <summary>
        /// Run a multi-command transaction, again from the start when it loses a race. Each attempt takes every lock the
        /// one before it asked for up front, in ascending order, so locks found out of order once are not a second time.
        /// Scripts give way to others (<see cref="PostgresqlEngineSession.GivesWay"/>). After <see cref="ConflictRetries"/> they run one
        /// after another under a lock that they share, so they no longer get in each other's way, and each attempt knows more of the
        /// locks before it starts. Losing a lock then does not end them, up to a limit for all attempts together. Other conflicts are
        /// counted on their own and have the same limit as without scripts. The last attempt that the limit allows waits without
        /// giving way.
        /// </summary>
        /// <param name="context">Context (its clock, when set, is used for every attempt).</param>
        /// <param name="declared">Lock ids known before the start, ascending.</param>
        /// <param name="script">True for a script.</param>
        /// <param name="hasScripts">True for a script, and for a batch with scripts.</param>
        /// <param name="body">What to run once the locks are held and the clock is fixed.</param>
        /// <param name="committing">Asked just before the commit, or null. False means that the transaction has to be undone.</param>
        /// <param name="commitFailed">Called when a commit failed after <paramref name="committing"/> answered true, before the next attempt. Or null.</param>
        /// <param name="committed">Called after the commit, before the work that follows it. Gives back the places of its scripts. Or null.</param>
        /// <param name="waitToken">Cancellation token for what the transaction waits for between and before its attempts.</param>
        /// <param name="token">Cancellation token.</param>
        private async Task<T> RunTransactionAttemptsAsync<T>(DataTypeContext context, long[] declared, bool script, bool hasScripts, Func<PostgresqlEngineSession, Task<TransactionOutcome<T>>> body, Func<bool>? committing, Action? commitFailed, Action? committed, CancellationToken waitToken, CancellationToken token)
        {
            HashSet<long> known = new HashSet<long>(declared);
            // Conflicts other than a lost lock. The script lock does not prevent those.
            int others = 0;
            for (int attempt = 0; ; attempt++)
            {
                PostgresqlEngineSession? done = null;
                TransactionOutcome<T>? outcome = null;
                NpgsqlConnection connection = await Pg.DataSource.OpenConnectionAsync(waitToken).ConfigureAwait(false);
                await using (new PostgresqlConnectionScope(connection, LogDebug).ConfigureAwait(false))
                {
                    NpgsqlTransaction tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, waitToken).ConfigureAwait(false);
                    PostgresqlEngineSession session = new PostgresqlEngineSession(this, connection, tx, true)
                    {
                        Attempt = attempt,
                        GivesWay = hasScripts && attempt < ScriptLockRetries(),
                        Memory = hasScripts ? new ScriptTransactionMemory() : null,
                        SweepsDeleted = hasScripts
                    };
                    if (session.Memory != null) session.Memory.Spare = session.VectorGraphs.DropAll;
                    bool locked = false;
                    bool isCommitted = false;
                    try
                    {
                        if (hasScripts) await session.LimitLocksAsync(_ScriptLocks, waitToken).ConfigureAwait(false);
                        if (hasScripts && attempt >= _ConflictRetries) await session.LockScriptsAsync(waitToken).ConfigureAwait(false);
                        await session.LockAsync(KeyLockOrder.Order(known), context.NowUtc, new[] { context.Container.Id }, waitToken).ConfigureAwait(false);
                        locked = true;
                        outcome = await body(session).ConfigureAwait(false);
                        if (!outcome.Commit)
                        {
                            await RollbackAsync(tx, session).ConfigureAwait(false);
                            return outcome.Value;
                        }

                        await session.SettleAsync(token).ConfigureAwait(false);
                        if (BeforeCommitHook != null) await BeforeCommitHook(connection, token).ConfigureAwait(false);
                        // The last moment a script can be killed: a commit under way is not cancellable, because its outcome
                        // would be unknown.
                        if (hasScripts) token.ThrowIfCancellationRequested();
                        if (committing != null && !committing()) throw new OperationCanceledException("The script was killed before its commit.");
                        await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                        isCommitted = true;
                        done = session;
                        // Nothing that follows is the script's any more, and it can take long.
                        session.ReleaseValues();
                        session.ReturnLocks();
                        committed?.Invoke();
                        await session.ReadBackAfterCommitAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!isCommitted && attempt < (hasScripts ? ScriptLockRetries() : RetriesAfter(locked)) && IsTransient(ex) && (!hasScripts || IsLockConflict(ex) || others < _ConflictRetries))
                    {
                        if (!IsLockConflict(ex)) others++;
                        known.UnionWith(session.RequestedLocks);
                        await RollbackAsync(tx, session).ConfigureAwait(false);
                        // Once it is undone, because a kill is answered from here on.
                        commitFailed?.Invoke();
                        _Logging?.Debug(_Header + "retrying " + (script ? "script" : "transaction") + " after " + ex.Message);
                    }
                    catch (Exception ex)
                    {
                        if (!isCommitted) await RollbackAsync(tx, session).ConfigureAwait(false);
                        if (hasScripts && !isCommitted && IsTransient(ex)) throw new CommandException(_ScriptConflict);
                        if (script && ex is PostgresException { SqlState: _OutOfSharedMemory }) throw new CommandException(_ScriptTooManyKeys);
                        ScriptLocksException? locks = ex as ScriptLocksException ?? ex.InnerException as ScriptLocksException;
                        if (locks != null) throw new CommandException(locks.Message);
                        CommandException? named = AsCommandError(ex);
                        if (named != null) throw named;
                        throw;
                    }
                    finally
                    {
                        session.ReturnLocks();
                        session.Memory?.End();
                    }
                }
                if (done != null && outcome != null)
                {
                    // After the connection is back in the pool (see RunLockedAttemptsAsync).
                    await done.AfterCommitAsync().ConfigureAwait(false);
                    return outcome.Value;
                }
                await Task.Delay(5 * Math.Min(attempt + 1, 10), waitToken).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods-Transactions

        private static bool IsLockConflict(Exception error)
        {
            return error is PostgresException { SqlState: _DeadlockDetected or _LockNotAvailable };
        }

        private int ScriptLockRetries()
        {
            return _ConflictRetries == 0 ? 0 : _ConflictRetries + _SerialRetries;
        }

        #endregion
    }
}
