namespace PepperX.Core.Scripting.Host
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Resp;

    /// <summary>
    /// Decides which commands a script may call, in addition to the rules that hold for every script.
    /// </summary>
    public interface IScriptCommandPolicy
    {
        /// <summary>
        /// Whether the script may call a command.
        /// </summary>
        /// <param name="spec">The command, or the subcommand when it has one.</param>
        /// <param name="args">Its arguments, index 0 being the command name. Some commands name another database.</param>
        /// <param name="container">The container that the script has selected.</param>
        /// <returns>False to refuse the command.</returns>
        bool Allows(RespCommandSpec spec, IReadOnlyList<byte[]> args, DataTypeContainer container);
    }
}
