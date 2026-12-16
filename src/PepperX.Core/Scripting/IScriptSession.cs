namespace PepperX.Core.Scripting
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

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
        /// The context the script's commands run in: the caller's, with the clock fixed and blocking off. Clone it with another
        /// container for a script that selected another database.
        /// </summary>
        DataTypeContext Context { get; }

        /// <summary>
        /// Run one command in <see cref="Context"/>.
        /// </summary>
        /// <param name="command">Parsed command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply; a command that fails gives an error reply.</returns>
        Task<CommandReply> ExecuteAsync(DataTypeCommand command, CancellationToken token = default);

        /// <summary>
        /// Run one command in another context, such as one for the database the script selected. Its clock is replaced with
        /// the script's, and it never blocks.
        /// </summary>
        /// <param name="command">Parsed command.</param>
        /// <param name="context">Context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply; a command that fails gives an error reply.</returns>
        /// <exception cref="InvalidOperationException">The script has ended, or another of its commands is still running.</exception>
        /// <exception cref="PepperX.Core.Exceptions.ScriptIsolationException">The command reaches a container the script
        /// does not hold.</exception>
        Task<CommandReply> ExecuteAsync(DataTypeCommand command, DataTypeContext context, CancellationToken token = default);
    }
}
