namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// <c>SCRIPT</c> and its subcommands.
    /// </summary>
    internal sealed class RespScriptCommands
    {
        #region Private-Members

        private const string _NotBusy = "NOTBUSY No scripts in execution right now.";
        private const string _Unkillable = "UNKILLABLE Sorry the script already executed write commands against the dataset. You can either wait the script termination or kill the server in a hard way using the SHUTDOWN NOSAVE command.";

        private readonly RespProtocolHandler _Handler;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handler">RESP handler.</param>
        internal RespScriptCommands(RespProtocolHandler handler)
        {
            _Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a command.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <param name="args">Arguments, index 0 being the command name.</param>
        /// <param name="state">Connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        internal async Task<CommandReply> ExecuteAsync(RespCommandSpec spec, IReadOnlyList<byte[]> args, RespConnectionState state, CancellationToken token)
        {
            ScriptAccess access = _Handler.ScriptAccessFor(state);
            switch (spec.Name)
            {
                case "script|load":
                    return CommandReply.Bulk((await access.Service.LoadAsync(access, args[2], token).ConfigureAwait(false)).Sha);
                case "script|exists":
                    return await ExistsAsync(access, args, token).ConfigureAwait(false);
                case "script|flush":
                    if (args.Count > 3 || (args.Count == 3 && !Is(args[2], "sync") && !Is(args[2], "async"))) return CommandReply.Error("ERR SCRIPT FLUSH only support SYNC|ASYNC option");
                    await access.Service.FlushAsync(access, token).ConfigureAwait(false);
                    return CommandReply.Ok;
                case "script|kill":
                    DataTypeContainer container = await _Handler.CurrentContainerAsync(state, token).ConfigureAwait(false);
                    return KillReply(await access.Service.KillAsync(access, container.Id, false, token).ConfigureAwait(false));
                case "script|debug":
                    if (Is(args[2], "no")) return CommandReply.Ok;
                    if (Is(args[2], "yes") || Is(args[2], "sync")) return CommandReply.Error("ERR PepperX has no script debugger");
                    return CommandReply.Error("ERR Use SCRIPT DEBUG YES/SYNC/NO");
                case "script|help":
                    return Help();
                default:
                    return CommandReply.Error(RedisErrors.WrongArgumentCount("script"));
            }
        }

        #endregion

        #region Private-Methods

        private static bool Is(byte[] argument, string word)
        {
            return String.Equals(Encoding.UTF8.GetString(argument), word, StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<CommandReply> ExistsAsync(ScriptAccess access, IReadOnlyList<byte[]> args, CancellationToken token)
        {
            List<byte[]> shas = new List<byte[]>(args.Count - 2);
            for (int i = 2; i < args.Count; i++) shas.Add(args[i]);
            List<CommandReply> replies = new List<CommandReply>(shas.Count);
            foreach (bool exists in await access.Service.ExistsAsync(access, shas, token).ConfigureAwait(false)) replies.Add(exists ? CommandReply.One : CommandReply.Zero);
            return CommandReply.Arr(replies);
        }

        /// <summary>
        /// The reply to <c>SCRIPT KILL</c> and <c>FUNCTION KILL</c>.
        /// </summary>
        /// <param name="result">What happened.</param>
        /// <returns>Reply.</returns>
        internal static CommandReply KillReply(ScriptKillResultEnum result)
        {
            switch (result)
            {
                case ScriptKillResultEnum.Killed:
                    return CommandReply.Ok;
                case ScriptKillResultEnum.Unkillable:
                    return CommandReply.Error(_Unkillable);
                default:
                    return CommandReply.Error(_NotBusy);
            }
        }

        /// <summary>
        /// The reply to <c>HELP</c>. Needs no connection, so a script can ask for it.
        /// </summary>
        /// <returns>Reply.</returns>
        internal static CommandReply Help()
        {
            return DataTypeCommandParser.HelpReply("SCRIPT", new string[]
            {
                "DEBUG (YES|SYNC|NO)",
                "    Set the debug mode for subsequent scripts executed.",
                "EXISTS <sha1> [<sha1> ...]",
                "    Return information about the existence of the scripts in the script cache.",
                "FLUSH [ASYNC|SYNC]",
                "    Flush the Lua scripts cache. Very dangerous on replicas.",
                "    When called without the optional mode argument, the behavior is determined by the",
                "    lazyfree-lazy-user-flush configuration directive. Valid modes are:",
                "    * ASYNC: Asynchronously flush the scripts cache.",
                "    * SYNC: Synchronously flush the scripts cache.",
                "KILL",
                "    Kill the currently executing Lua script.",
                "LOAD <script>",
                "    Load a script into the scripts cache without executing it."
            });
        }

        #endregion
    }
}
