namespace PepperX.Core.Exceptions
{
    using System;

    /// <summary>
    /// A running script must stop and everything it wrote is undone: an infrastructure error, a kill, or a limit. The
    /// cause is <see cref="Exception.InnerException"/>. Deliberately not a <see cref="CommandException"/>, the only kind a
    /// script may catch.
    /// </summary>
    public class ScriptAbortedException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="reason">Why the script stops.</param>
        /// <exception cref="ArgumentNullException"><paramref name="reason"/> is null.</exception>
        public ScriptAbortedException(Exception reason)
            : base("The script was aborted: " + (reason ?? throw new ArgumentNullException(nameof(reason))).Message, reason)
        {
        }

        #endregion
    }
}
