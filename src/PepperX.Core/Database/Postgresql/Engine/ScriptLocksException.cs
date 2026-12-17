namespace PepperX.Core.Database.Postgresql
{
    using System;

    /// <summary>
    /// A script wanted more key locks than it may have. Its transaction is undone, and the message is the error for the client. It is
    /// no command error, because the script could catch that and go on.
    /// </summary>
    internal sealed class ScriptLocksException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Error text.</param>
        internal ScriptLocksException(string message) : base(message)
        {
        }

        #endregion
    }
}
