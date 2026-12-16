namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// A script in a transaction was stopped, so the transaction was undone. The message is the script's error.
    /// </summary>
    internal sealed class ScriptLimitException : OperationCanceledException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">The script's error.</param>
        /// <param name="inner">What the engine reported.</param>
        internal ScriptLimitException(string message, Exception inner) : base(message, inner)
        {
        }

        #endregion
    }
}
