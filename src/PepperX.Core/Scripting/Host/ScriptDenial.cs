namespace PepperX.Core.Scripting.Host
{
    /// <summary>
    /// A command that a <see cref="ScriptContext"/> kept a script from running.
    /// </summary>
    internal sealed class ScriptDenial
    {
        #region Internal-Members

        /// <summary>Command name.</summary>
        internal string Command { get; }

        /// <summary>SHA-1 of the script, or the name of the function.</summary>
        internal string Script { get; }

        /// <summary>How often it happened.</summary>
        internal long Count { get; set; } = 1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="command">Command name.</param>
        /// <param name="script">SHA-1 or function name.</param>
        internal ScriptDenial(string command, string script)
        {
            Command = command;
            Script = script;
        }

        #endregion
    }
}
