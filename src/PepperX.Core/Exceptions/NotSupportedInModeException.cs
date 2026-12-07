namespace PepperX.Core.Exceptions
{
    using PepperX.Core.Enums;

    /// <summary>
    /// The operation is not available in the server's current mode. Maps to HTTP 409, or 404 for an
    /// endpoint that exists only in the other mode.
    /// </summary>
    public class NotSupportedInModeException : PepperXException
    {
        #region Public-Members

        /// <summary>
        /// The mode the server is running in.
        /// </summary>
        public ServerModeEnum Mode { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="mode">The server's current mode.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="statusCode">HTTP status code: 409 (default) or 404.</param>
        public NotSupportedInModeException(ServerModeEnum mode, string message, int statusCode = 409)
            : base(ApiErrorEnum.NotSupportedInMode, statusCode, message)
        {
            Mode = mode;
        }

        #endregion
    }
}
