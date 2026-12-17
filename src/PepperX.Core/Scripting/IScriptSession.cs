namespace PepperX.Core.Scripting
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// One running script: what it may touch, and what it has done so far. <see cref="HasWritten"/> and
    /// <see cref="StartedUtc"/> may be read from any thread; commands run one at a time.
    /// </summary>
    public interface IScriptSession
    {
        /// <summary>
        /// The script's identifier from <see cref="ScriptExecutionRequest.ScriptId"/> (its SHA1), or empty.
        /// </summary>
        string ScriptId { get; }

        /// <summary>
        /// Whether the script holds every database (<see cref="ScriptExecutionRequest.ReachesOtherDatabases"/>).
        /// </summary>
        bool ReachesOtherDatabases { get; }

        /// <summary>
        /// When the body started, after the script had what it waits for; null while it still waits.
        /// </summary>
        DateTime? StartedUtc { get; }

        /// <summary>
        /// Whether the script has called a write command, as Redis counts it: set before the command runs, whatever the
        /// command then does, and never cleared. Such a script cannot be killed in Memory mode.
        /// </summary>
        bool HasWritten { get; }

        /// <summary>
        /// Whether the server was out of memory, and could evict nothing, before the script started. Redis settles this once, so
        /// it does not change while the script runs. Always false in Durable mode.
        /// </summary>
        bool IsOverMemoryLimit { get; }

        /// <summary>
        /// Whether the engine runs the script again, alone in its container, when it takes too long before its first write. What the
        /// script does until then must not be visible to others, such as messages in the log.
        /// </summary>
        bool CanRestart { get; }

        /// <summary>
        /// The context the script's commands run in: the caller's, with the clock fixed, blocking off, and the database that the
        /// script has selected. The host may change its reply protocol between commands.
        /// </summary>
        DataTypeContext Context { get; }

        /// <summary>
        /// What the transaction holds for its scripts until it ends, or null when the engine writes at once.
        /// </summary>
        internal ScriptTransactionMemory? Memory => null;

        /// <summary>
        /// Run one command in <see cref="Context"/>.
        /// </summary>
        /// <param name="command">Parsed command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">The command failed and changed nothing. This is the only
        /// kind of exception that a script may catch.</exception>
        /// <exception cref="PepperX.Core.Exceptions.ScriptAbortedException">The script must stop.</exception>
        Task<CommandReply> ExecuteAsync(DataTypeCommand command, CancellationToken token = default);

        /// <summary>
        /// Run one command in another context, such as one for the database the script selected. Its clock is replaced with
        /// the script's, and it never blocks.
        /// </summary>
        /// <param name="command">Parsed command.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">The command failed and changed nothing.</exception>
        /// <exception cref="InvalidOperationException">The script has ended, or another of its commands is still running.</exception>
        /// <exception cref="PepperX.Core.Exceptions.ScriptIsolationException">The command reaches a container the script
        /// does not hold.</exception>
        Task<CommandReply> ExecuteAsync(DataTypeCommand command, DataTypeContext context, CancellationToken token = default);

        /// <summary>
        /// Which run of the body this is, from 0. In Durable mode the body runs again from the start, with a new clock, after a
        /// conflict, so it must keep no state between runs.
        /// </summary>
        int Attempt { get; }

        /// <summary>
        /// Change the database that later commands use, for the rest of the script only.
        /// </summary>
        /// <param name="databaseIndex">Database index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">There is no such database.</exception>
        Task SelectAsync(int databaseIndex, CancellationToken token = default);

        /// <summary>
        /// Run something once the script's writes are final, and never if they are undone (a <c>PUBLISH</c>). Memory mode cannot
        /// undo them, so there it runs at once. Actions run in order, after the keyspace events of a Durable script.
        /// </summary>
        /// <param name="action">Action. A failure is logged and does not reach the script.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task AfterCommitAsync(Func<Task> action, CancellationToken token = default);

        /// <summary>
        /// Doom the script because of a limit that the host enforces. The first reason given wins, and
        /// <see cref="IScriptEngine.ScriptExecuteAsync"/> throws it. Durable mode undoes the script's writes.
        /// </summary>
        /// <param name="reason">Why.</param>
        /// <returns>The exception to throw out of the body.</returns>
        PepperX.Core.Exceptions.ScriptAbortedException Abort(Exception reason);
    }
}
