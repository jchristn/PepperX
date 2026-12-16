namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A script for <see cref="IScriptEngine"/> to run.
    /// </summary>
    public sealed class ScriptRunRequest
    {
        #region Public-Members

        /// <summary>
        /// The keys the script declared. They are locked before the body starts; a key it touches without declaring it is
        /// locked when a command first names it.
        /// </summary>
        public IReadOnlyList<DataTypeLockKey> Keys { get; }

        /// <summary>
        /// The body. It returns the script's reply, and may run more than once (<see cref="IScriptCommands.Attempt"/>), so it
        /// must keep no state between runs.
        /// </summary>
        public Func<IScriptCommands, CancellationToken, Task<CommandReply>> Body { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="keys">Declared keys.</param>
        /// <param name="body">Body.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ScriptRunRequest(IReadOnlyList<DataTypeLockKey> keys, Func<IScriptCommands, CancellationToken, Task<CommandReply>> body)
        {
            Keys = keys ?? throw new ArgumentNullException(nameof(keys));
            Body = body ?? throw new ArgumentNullException(nameof(body));
        }

        #endregion
    }
}
