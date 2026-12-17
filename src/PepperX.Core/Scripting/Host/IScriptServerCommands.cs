namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;

    /// <summary>
    /// What scripts need from the server: the commands that no data-type engine runs, such as <c>PUBLISH</c> and <c>INFO</c>, the
    /// memory state, and the log. The server project implements it, so that PepperX.Core does not depend on the RESP layer.
    /// </summary>
    public interface IScriptServerCommands
    {
        /// <summary>
        /// Run a command that the engine does not run. The host has already checked its arguments and permissions, and answers
        /// <c>PING</c>, <c>ECHO</c>, <c>TIME</c>, and <c>SELECT</c> itself.
        /// </summary>
        /// <param name="spec">The command, or the subcommand when it has one.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="session">The running script, whose context has the container that it has selected.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        Task<CommandReply> ExecuteAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, IScriptSession session, CancellationToken token = default);

        /// <summary>
        /// Count a command that a script has called.
        /// </summary>
        /// <param name="spec">The command, or the subcommand when it has one.</param>
        /// <param name="args">Its arguments, index 0 being the command name.</param>
        /// <param name="source">Protocol of the script's caller.</param>
        /// <param name="containerId">The container that the script has selected.</param>
        /// <param name="elapsed">How long it took, or null when it was refused before it ran.</param>
        /// <param name="reply">Its reply.</param>
        void Record(RespCommandSpec spec, IReadOnlyList<byte[]> args, CommandSourceEnum source, string containerId, TimeSpan? elapsed, CommandReply reply);

        /// <summary>
        /// Count commands that scripts have called, all at once.
        /// </summary>
        /// <param name="tally">The calls.</param>
        void Record(ScriptCommandTally tally);

        /// <summary>
        /// Ask whether a call's key is wanted as a sample for the statistics of busy keys. Each call is asked about once.
        /// </summary>
        /// <param name="spec">The command, or the subcommand when it has one.</param>
        /// <param name="args">Its arguments, index 0 being the command name.</param>
        /// <returns>The key, never longer than a key can be, or null.</returns>
        byte[]? SampleKey(RespCommandSpec spec, IReadOnlyList<byte[]> args);

        /// <summary>
        /// Write a message of <c>redis.log</c> to the server's log. The text is already shortened and has no control characters.
        /// </summary>
        /// <param name="level">Redis level, 0 (debug) to 3 (warning).</param>
        /// <param name="sha">SHA-1 of the script.</param>
        /// <param name="message">Message.</param>
        void Log(int level, string sha, string message);
    }
}
