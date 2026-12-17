namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Runtime.ExceptionServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// One run of a script body in a Durable transaction. Keeps the first failure the script may not survive, so that a body
    /// which swallows it can neither run another command nor commit.
    /// </summary>
    internal sealed class PostgresqlScriptSession : IScriptSession
    {
        #region Public-Members

        /// <inheritdoc />
        public bool IsOverMemoryLimit => false;

        /// <inheritdoc />
        public bool CanRestart => false;

        /// <inheritdoc/>
        public DataTypeContext Context { get; private set; }

        /// <inheritdoc/>
        public string ScriptId => _Request.ScriptId;

        /// <inheritdoc/>
        public bool ReachesOtherDatabases => _Request.ReachesOtherDatabases;

        /// <inheritdoc/>
        public DateTime? StartedUtc { get; }

        /// <inheritdoc/>
        public bool HasWritten { get; private set; } = false;

        /// <inheritdoc/>
        public int Attempt => _Session.Attempt;

        /// <inheritdoc/>
        ScriptTransactionMemory? IScriptSession.Memory => _Session.Memory;

        #endregion

        #region Internal-Members

        /// <summary>Commands run so far.</summary>
        internal long Commands { get; private set; }

        #endregion

        #region Private-Members

        private readonly PostgresqlEngineSession _Session;
        private readonly ScriptExecutionRequest _Request;
        private readonly CancellationToken _Token;
        private readonly DateTime _NowUtc;
        private Exception? _Fault;
        private int _Busy = 0;
        private volatile bool _Closed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="session">The transaction.</param>
        /// <param name="context">The script's context.</param>
        /// <param name="request">The script.</param>
        /// <param name="now">The script's clock.</param>
        /// <param name="token">The script's cancellation token.</param>
        internal PostgresqlScriptSession(PostgresqlEngineSession session, DataTypeContext context, ScriptExecutionRequest request, DateTime now, CancellationToken token)
        {
            _Session = session;
            _Token = token;
            _Request = request;
            _NowUtc = now;
            StartedUtc = DateTime.UtcNow;
            Context = context.Clone();
            Context.NowUtc = now;
            Context.CanBlock = false;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public Task<CommandReply> ExecuteAsync(DataTypeCommand command, CancellationToken token = default)
        {
            return ExecuteAsync(command, Context, token);
        }

        /// <inheritdoc/>
        public Task<CommandReply> ExecuteAsync(DataTypeCommand command, DataTypeContext context, CancellationToken token = default)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            if (context == null) throw new ArgumentNullException(nameof(context));
            return GuardAsync(async ct =>
            {
                Commands++;
                if (command.Spec.IsWrite)
                {
                    if (_Request.ReadOnly) throw new CommandException(RedisErrors.WriteInReadOnlyScript);
                    HasWritten = true;
                }
                DataTypeContext own = context.Clone();
                own.NowUtc = _NowUtc;
                own.CanBlock = false;
                _Session.CommandIsReadOnly = command.Spec.IsReadOnly;
                return await command.ExecuteAsync(_Session.Engine, own, ct).ConfigureAwait(false);
            }, token);
        }

        /// <inheritdoc/>
        public Task SelectAsync(int databaseIndex, CancellationToken token = default)
        {
            return GuardAsync(async ct =>
            {
                DataTypeContainer? found = Context.ContainerResolver == null ? null : await Context.ContainerResolver.ResolveDatabaseAsync(databaseIndex, ct).ConfigureAwait(false);
                if (found == null) throw new CommandException(RedisErrors.DatabaseIndexOutOfRange);
                Context = Context.Clone(found);
                return true;
            }, token);
        }

        /// <inheritdoc/>
        public Task AfterCommitAsync(Func<Task> action, CancellationToken token = default)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (_Closed) throw new InvalidOperationException("The script has ended.");
            _Session.AfterTransaction(action);
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        public ScriptAbortedException Abort(Exception reason)
        {
            if (reason == null) throw new ArgumentNullException(nameof(reason));
            Exception cause = reason is ScriptAbortedException aborted && aborted.InnerException != null ? aborted.InnerException : reason;
            return new ScriptAbortedException(Interlocked.CompareExchange(ref _Fault, cause, null) ?? cause);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// End the run: no more commands are accepted, and the failure that doomed the script, if any, is thrown as it was.
        /// </summary>
        internal void Close()
        {
            _Closed = true;
            if (Volatile.Read(ref _Busy) != 0) Abort(new InvalidOperationException("The script ended while one of its commands was still running."));
            Exception? fault = Volatile.Read(ref _Fault);
            if (fault != null) ExceptionDispatchInfo.Throw(fault);
            _Token.ThrowIfCancellationRequested();
        }

        #endregion

        #region Private-Methods

        private async Task<T> GuardAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken token)
        {
            if (_Closed) throw new InvalidOperationException("The script has ended.");
            if (Interlocked.Exchange(ref _Busy, 1) != 0) throw Abort(new InvalidOperationException("A script runs one command at a time."));
            try
            {
                Exception? fault = Volatile.Read(ref _Fault);
                if (fault != null) throw new ScriptAbortedException(fault);
                using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_Token, token))
                {
                    linked.Token.ThrowIfCancellationRequested();
                    return await work(linked.Token).ConfigureAwait(false);
                }
            }
            catch (CommandException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // PostgreSQL has ended the transaction, or the script may not go on: either way nothing may follow.
                throw Abort(ex);
            }
            finally
            {
                Volatile.Write(ref _Busy, 0);
            }
        }

        #endregion
    }
}
