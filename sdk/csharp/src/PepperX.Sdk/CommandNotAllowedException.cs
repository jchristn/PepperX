namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a command is not allowed on the command interface: blocking, pub/sub, connection, server, and
    /// transaction-control commands run only over RESP, as do <c>SCRIPT</c> and <c>FUNCTION</c>. Scripts and functions are refused
    /// unless the node's setting <c>Resp.Scripting.AllowOnCommandInterface</c> is on (400).
    /// </summary>
    public class CommandNotAllowedException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public CommandNotAllowedException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.CommandNotAllowed, statusCode, message, body)
        {
        }

        #endregion
    }
}
