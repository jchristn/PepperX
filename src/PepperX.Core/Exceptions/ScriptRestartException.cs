namespace PepperX.Core.Exceptions
{
    using System;

    /// <summary>
    /// A script that holds only the locks of its keys ran too long before its first write. It has changed nothing, and the engine
    /// runs it again, alone in its container.
    /// </summary>
    internal sealed class ScriptRestartException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal ScriptRestartException() : base("The script has to run again, alone in its container.")
        {
        }

        #endregion
    }
}
