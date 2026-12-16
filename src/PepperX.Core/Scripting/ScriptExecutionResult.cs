namespace PepperX.Core.Scripting
{
    using System;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// What a script run gave. Immutable.
    /// </summary>
    public sealed class ScriptExecutionResult
    {
        #region Public-Members

        /// <summary>
        /// The script's reply.
        /// </summary>
        public CommandReply Reply { get; }

        /// <summary>
        /// Whether the script called a write command (<see cref="IScriptSession.HasWritten"/>).
        /// </summary>
        public bool HasWritten { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="hasWritten">Whether the script called a write command.</param>
        /// <exception cref="ArgumentNullException">The reply is null.</exception>
        public ScriptExecutionResult(CommandReply reply, bool hasWritten)
        {
            Reply = reply ?? throw new ArgumentNullException(nameof(reply));
            HasWritten = hasWritten;
        }

        #endregion
    }
}
