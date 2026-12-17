namespace PepperX.Core.Exceptions
{
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A command waited for a container longer than the busy threshold because a script holds it (Redis <c>BUSY</c>). The
    /// command did not run.
    /// </summary>
    public class ScriptBusyException : CommandException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with Redis's error text.
        /// </summary>
        /// <param name="isFunction">Whether a function of a library holds the container.</param>
        public ScriptBusyException(bool isFunction = false) : base(isFunction ? RedisErrors.FunctionBusy : RedisErrors.ScriptBusy)
        {
        }

        /// <summary>
        /// Instantiate with the text for a script that runs where the caller is, or for one in another database.
        /// </summary>
        /// <param name="isFunction">Whether a function of a library holds the lock.</param>
        /// <param name="isElsewhere">Whether it runs in another database than the caller's.</param>
        internal ScriptBusyException(bool isFunction, bool isElsewhere) : base(isElsewhere ? RedisErrors.ScriptBusyElsewhere : isFunction ? RedisErrors.FunctionBusy : RedisErrors.ScriptBusy)
        {
        }

        #endregion
    }
}
