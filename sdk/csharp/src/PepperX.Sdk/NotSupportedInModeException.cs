namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when an operation is not available in the node's mode: backups and rehydrate on a Memory-mode node
    /// (409), or a Memory-only route such as memory statistics on a Durable node (404).
    /// </summary>
    public class NotSupportedInModeException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public NotSupportedInModeException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.NotSupportedInMode, statusCode, message, body)
        {
        }

        #endregion
    }
}
