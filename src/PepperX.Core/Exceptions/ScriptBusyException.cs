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
        public ScriptBusyException() : base(RedisErrors.ScriptBusy)
        {
        }

        #endregion
    }
}
