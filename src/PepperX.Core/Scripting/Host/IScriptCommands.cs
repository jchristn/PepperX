namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// What a running script body uses to reach its engine. Valid only while the body runs, for one command at a time.
    /// <para>Only a <see cref="CommandException"/> may be offered to the script to catch. Everything else arrives as a
    /// <see cref="ScriptAbortedException"/>, which must pass through <c>pcall</c>: once one was thrown every later call
    /// throws it again, and the script is undone even if the body returns normally.</para>
    /// </summary>
    public interface IScriptCommands
    {
        /// <summary>
        /// The context commands run in: the selected database, and the reply protocol, which the host may change between
        /// commands. The clock and the rule that nothing blocks are applied to each command whatever is set here.
        /// </summary>
        DataTypeContext Context { get; }

        /// <summary>
        /// The script's clock (UTC), fixed for the whole run.
        /// </summary>
        DateTime NowUtc { get; }

        /// <summary>
        /// Which run of the body this is, from 0. The body runs again from the start, with a new clock, after a conflict;
        /// seed random numbers afresh for each run.
        /// </summary>
        int Attempt { get; }

        /// <summary>
        /// Run one command.
        /// </summary>
        /// <param name="command">Parsed command.</param>
        /// <param name="token">Cancellation token. Cancelling it aborts the script, as the script's own token does.</param>
        /// <returns>Reply.</returns>
        /// <exception cref="CommandException">The command failed and changed nothing; the script may go on.</exception>
        /// <exception cref="ScriptAbortedException">The script must stop.</exception>
        Task<CommandReply> ExecuteAsync(DataTypeCommand command, CancellationToken token = default);

        /// <summary>
        /// Change the database later commands use, for the rest of the script only.
        /// </summary>
        /// <param name="databaseIndex">Database index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="CommandException">No such database.</exception>
        /// <exception cref="ScriptAbortedException">The script must stop.</exception>
        Task SelectAsync(int databaseIndex, CancellationToken token = default);

        /// <summary>
        /// Run something once the script's writes are committed, and never if they are undone (a <c>PUBLISH</c>). Actions run
        /// in the order they were added, after the keyspace events; a failure in one is logged.
        /// </summary>
        /// <param name="action">Action.</param>
        void AfterCommit(Func<Task> action);

        /// <summary>
        /// Doom the script because of a limit the host enforces (memory, instructions, commands). The first reason given
        /// wins, and <see cref="IScriptEngine.ScriptExecuteAsync"/> throws it.
        /// </summary>
        /// <param name="reason">Why.</param>
        /// <returns>The exception to throw out of the body.</returns>
        ScriptAbortedException Abort(Exception reason);
    }
}
