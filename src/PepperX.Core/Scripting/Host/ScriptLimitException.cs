namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// A script in a transaction was stopped, so the transaction was undone. The message is the script's error.
    /// </summary>
    internal sealed class ScriptLimitException : OperationCanceledException
    {
        #region Internal-Members

        /// <summary>How the script ended.</summary>
        internal ScriptResult Result { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="result">How the script ended.</param>
        /// <param name="inner">What the engine reported.</param>
        internal ScriptLimitException(ScriptResult result, Exception inner) : base(result.Reply.AsString(), inner)
        {
            Result = result;
        }

        #endregion
    }
}
