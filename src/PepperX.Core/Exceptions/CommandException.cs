namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A data-type command failed with a Redis error. The message is the Redis error text verbatim (for
    /// example <c>WRONGTYPE Operation against a key holding the wrong kind of value</c>), without the
    /// leading '-'. Maps to HTTP 400 on the command interface and to an error reply on RESP.
    /// </summary>
    public class CommandException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="redisMessage">Redis error text, starting with its error code (ERR, WRONGTYPE, and so on).</param>
        public CommandException(string redisMessage)
            : base(ApiErrorEnum.CommandError, 400, redisMessage)
        {
        }

        #endregion
    }
}
