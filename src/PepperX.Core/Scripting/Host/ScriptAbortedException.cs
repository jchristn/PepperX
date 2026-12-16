namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// The engine failed in a way that a script must not see or catch, such as a lost database connection. The caller of the
    /// host gets the original exception.
    /// </summary>
    internal sealed class ScriptAbortedException : OperationCanceledException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="cause">The failure.</param>
        internal ScriptAbortedException(Exception cause)
            : base("The script was stopped.", cause)
        {
        }

        #endregion
    }
}
