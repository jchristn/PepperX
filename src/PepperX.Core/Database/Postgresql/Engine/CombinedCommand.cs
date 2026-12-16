namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A single-key command waiting for its turn on a key this node is already working on.
    /// </summary>
    internal abstract class CombinedCommand
    {
        #region Internal-Members

        /// <summary>The command's context.</summary>
        internal DataTypeContext Context { get; }

        /// <summary>The caller's cancellation token.</summary>
        internal CancellationToken Token { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        protected CombinedCommand(DataTypeContext context, CancellationToken token)
        {
            Context = context;
            Token = token;
        }

        #endregion

        #region Internal-Methods

        /// <summary>Run the body on a shared session and hold its result.</summary>
        /// <param name="session">Session.</param>
        /// <returns>Task.</returns>
        internal abstract Task ExecuteAsync(PostgresqlEngineSession session);

        /// <summary>Hold an error as the command's outcome.</summary>
        /// <param name="error">Error.</param>
        internal abstract void Hold(Exception error);

        /// <summary>Forget the held outcome (the shared transaction rolled back).</summary>
        internal abstract void Reset();

        /// <summary>Run the command in a transaction of its own and complete the caller with the outcome.</summary>
        /// <param name="engine">Engine.</param>
        /// <param name="lockIds">The key's lock.</param>
        /// <returns>Task.</returns>
        internal abstract Task RunAloneAsync(PostgresqlDataTypeEngine engine, long[] lockIds);

        /// <summary>Complete the caller with the held outcome.</summary>
        internal abstract void Complete();

        #endregion
    }

    /// <summary>
    /// A waiting command with a typed result.
    /// </summary>
    /// <typeparam name="T">Result type.</typeparam>
    internal sealed class CombinedCommand<T> : CombinedCommand
    {
        #region Internal-Members

        /// <summary>Completes when the command has committed or failed.</summary>
        internal Task<T> Done => _Done.Task;

        #endregion

        #region Private-Members

        private readonly Func<PostgresqlEngineSession, Task<T>> _Body;
        private readonly TaskCompletionSource<T> _Done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        private T _Result = default!;
        private Exception? _Error = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="body">Command body.</param>
        /// <param name="token">Cancellation token.</param>
        internal CombinedCommand(DataTypeContext context, Func<PostgresqlEngineSession, Task<T>> body, CancellationToken token) : base(context, token)
        {
            _Body = body;
        }

        #endregion

        #region Internal-Methods

        /// <inheritdoc />
        internal override async Task ExecuteAsync(PostgresqlEngineSession session)
        {
            _Result = await _Body(session).ConfigureAwait(false);
        }

        /// <inheritdoc />
        internal override void Hold(Exception error)
        {
            _Error = error;
        }

        /// <inheritdoc />
        internal override void Reset()
        {
            _Result = default!;
            _Error = null;
        }

        /// <inheritdoc />
        internal override async Task RunAloneAsync(PostgresqlDataTypeEngine engine, long[] lockIds)
        {
            try
            {
                _Done.TrySetResult(await engine.RunLockedAttemptsAsync(Context, lockIds, _Body, Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested)
            {
                _Done.TrySetCanceled(Token);
            }
            catch (Exception ex)
            {
                _Done.TrySetException(ex);
            }
        }

        /// <inheritdoc />
        internal override void Complete()
        {
            if (_Error is OperationCanceledException) _Done.TrySetCanceled(Token);
            else if (_Error != null) _Done.TrySetException(_Error);
            else _Done.TrySetResult(_Result);
        }

        #endregion
    }
}
