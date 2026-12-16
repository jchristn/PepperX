namespace PepperX.Core.Scripting.Host
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Resp;

    /// <summary>
    /// What scripts need from the server: the commands that no data-type engine runs, such as <c>PUBLISH</c> and <c>INFO</c>, the
    /// memory state, and the log. The server project implements it, so that PepperX.Core does not depend on the RESP layer.
    /// </summary>
    public interface IScriptServerCommands
    {
        /// <summary>
        /// Whether memory is over the limit, so that commands that can use more memory are refused.
        /// </summary>
        /// <returns>True when over the limit.</returns>
        bool IsOverMemoryLimit();

        /// <summary>
        /// Run a command that the engine does not run. The host has already checked its arguments and permissions, and answers
        /// <c>PING</c>, <c>ECHO</c>, <c>TIME</c>, and <c>SELECT</c> itself.
        /// </summary>
        /// <param name="spec">The command, or the subcommand when it has one.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="context">The script's context, with the container that it has selected.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        Task<CommandReply> ExecuteAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, DataTypeContext context, CancellationToken token = default);

        /// <summary>
        /// Write a message of <c>redis.log</c> to the server's log. The text is already shortened and has no control characters.
        /// </summary>
        /// <param name="level">Redis level, 0 (debug) to 3 (warning).</param>
        /// <param name="sha">SHA-1 of the script.</param>
        /// <param name="message">Message.</param>
        void Log(int level, string sha, string message);
    }
}
