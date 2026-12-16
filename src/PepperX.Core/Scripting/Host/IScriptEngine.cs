namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Runs a script body atomically over a data-type engine. The engine knows nothing about Lua: the body is a delegate
    /// that is given a way to run commands.
    /// </summary>
    public interface IScriptEngine
    {
        /// <summary>
        /// Run a script body as one atomic unit.
        /// <para>A <see cref="CommandException"/> that leaves the body is the script's own error: what the script wrote
        /// before it is kept, and the result carries the error as its reply.</para>
        /// <para>When this method throws, nothing the script wrote was kept, except that a failure reported by the commit
        /// itself (a lost connection) leaves the outcome unknown, as it does for any other command.</para>
        /// <para>Cancelling <paramref name="token"/> aborts the script at any point before its commit starts, also after it
        /// has written; the caller keeps the reason (a kill, the time limit, a disconnect, a shutdown).</para>
        /// </summary>
        /// <param name="context">Context of the script: its database, protocol, and resolver. A clock set here is used as it
        /// is; otherwise the clock is read once, after the declared keys are locked.</param>
        /// <param name="request">Declared keys and the body.</param>
        /// <param name="token">Cancellation token that aborts the script.</param>
        /// <returns>Result.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="OperationCanceledException">The script was aborted through <paramref name="token"/>.</exception>
        /// <exception cref="CommandException">The script could not run because of conflicts, or used too many keys.</exception>
        Task<ScriptRunResult> ScriptExecuteAsync(DataTypeContext context, ScriptRunRequest request, CancellationToken token = default);
    }
}
