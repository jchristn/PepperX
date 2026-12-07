namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// The command is not allowed on the command interface (blocking, pub/sub, connection, server, or
    /// transaction control commands). Maps to HTTP 400.
    /// </summary>
    public class CommandNotAllowedException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The refused command name, upper case.
        /// </summary>
        public string Command { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="command">The refused command.</param>
        /// <param name="reason">Why it is refused.</param>
        public CommandNotAllowedException(string command, string reason)
            : base(ApiErrorEnum.CommandNotAllowed, 400, "Command '" + command + "' is not allowed on the command interface: " + reason)
        {
            Command = command;
        }

        #endregion
    }
}
