namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting;

    /// <summary>
    /// One script running in Memory mode. Its commands run through a transaction view of the engine while the script holds
    /// the gates of the containers it may touch.
    /// </summary>
    internal sealed class MemoryScriptSession : IScriptSession
    {
        #region Public-Members

        /// <inheritdoc />
        public string ScriptId
        {
            get
            {
                return _Request.ScriptId;
            }
        }

        /// <inheritdoc />
        public bool ReachesOtherDatabases
        {
            get
            {
                return _Request.ReachesOtherDatabases;
            }
        }

        /// <inheritdoc />
        public DateTime? StartedUtc
        {
            get
            {
                lock (_Sync) return _StartedUtc;
            }
        }

        /// <inheritdoc />
        public bool HasWritten
        {
            get
            {
                return _HasWritten;
            }
        }

        /// <inheritdoc />
        public DataTypeContext Context { get; }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private readonly MemoryStore _Store;
        private readonly ScriptExecutionRequest _Request;
        private MemoryDataTypeEngine? _View = null;
        private MemoryWriteScope? _Scope = null;
        private DateTime? _StartedUtc = null;
        private TaskCompletionSource<bool>? _Running = null;
        private ScriptIsolationException? _Fault = null;
        private bool _Ended = false;
        private volatile bool _HasWritten = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a script that has not started.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="context">The caller's context; it is copied.</param>
        /// <param name="request">The script.</param>
        internal MemoryScriptSession(MemoryStore store, DataTypeContext context, ScriptExecutionRequest request)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Request = request ?? throw new ArgumentNullException(nameof(request));
            Context = (context ?? throw new ArgumentNullException(nameof(context))).Clone();
            Context.CanBlock = false;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<CommandReply> ExecuteAsync(DataTypeCommand command, CancellationToken token = default)
        {
            return ExecuteAsync(command, Context, token);
        }

        /// <inheritdoc />
        public async Task<CommandReply> ExecuteAsync(DataTypeCommand command, DataTypeContext context, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(context);
            TaskCompletionSource<bool> running = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_Sync)
            {
                if (_View == null || _Ended) throw new InvalidOperationException("The script is not running.");
                if (_Running != null) throw new InvalidOperationException("A command of the script is still running.");
                if (_Fault != null) throw _Fault;
                _Running = running;
            }

            try
            {
                return await RunAsync(command, context, token).ConfigureAwait(false);
            }
            catch (ScriptIsolationException e)
            {
                lock (_Sync) _Fault = e;
                throw;
            }
            finally
            {
                lock (_Sync) _Running = null;
                running.SetResult(true);
            }
        }

        /// <summary>
        /// Start the script: it holds everything it needs, so its clock is fixed now.
        /// </summary>
        /// <param name="view">Engine view that takes no locks and runs in <paramref name="scope"/>.</param>
        /// <param name="scope">What the script holds.</param>
        internal void Start(MemoryDataTypeEngine view, MemoryWriteScope scope)
        {
            DateTime now = _Store.Clock.UtcNow;
            if (!Context.NowUtc.HasValue) Context.NowUtc = now;
            scope.FrozenUtc = Context.NowUtc;
            lock (_Sync)
            {
                _View = view;
                _Scope = scope;
                _StartedUtc = now;
            }
        }

        /// <summary>
        /// End the script: refuse further commands and wait for one that is still running, so that none runs after the
        /// gates are released.
        /// </summary>
        /// <returns>Task.</returns>
        internal async Task EndAsync()
        {
            Task? running;
            lock (_Sync)
            {
                _Ended = true;
                running = _Running?.Task;
            }

            if (running != null) await running.ConfigureAwait(false);
        }

        /// <summary>
        /// Throw when a command reached a container the script does not hold, even if the body caught that.
        /// </summary>
        /// <exception cref="ScriptIsolationException">A command did.</exception>
        internal void ThrowIfFaulted()
        {
            lock (_Sync)
            {
                if (_Fault != null) throw _Fault;
            }
        }

        #endregion

        #region Private-Methods

        private async Task<CommandReply> RunAsync(DataTypeCommand command, DataTypeContext context, CancellationToken token)
        {
            if (command.Spec.IsWrite)
            {
                if (_Request.ReadOnly) return CommandReply.Error(RedisErrors.WriteInReadOnlyScript);
                if (!_HasWritten && !_Request.AllowOom && IsDenyOom(command) && _Store.Accountant.UsedBytes > _Store.MaxMemoryBytes)
                    return CommandReply.Error(RedisErrors.OutOfMemory);

                // From here on the script may go over the limit: it cannot be undone, so it must be able to finish.
                _HasWritten = true;
                _Scope!.ReservationMode = MemoryReservationModeEnum.Overcommit;
            }

            if (!ReferenceEquals(context, Context))
            {
                context = context.Clone();
                context.NowUtc = Context.NowUtc;
                context.CanBlock = false;
            }

            try
            {
                return await command.ExecuteAsync(_View!, context, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
            catch (InsufficientStorageException)
            {
                return CommandReply.Error(RedisErrors.OutOfMemory);
            }
        }

        private static bool IsDenyOom(DataTypeCommand command)
        {
            return (command.Spec.Flags & DataTypeCommandFlagsEnum.DenyOom) != 0;
        }

        #endregion
    }
}
