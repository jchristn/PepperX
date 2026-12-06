namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when an operation is not available in the node's mode (409): backups and rehydrate on a Memory-mode
    /// node, or changing memory settings (<c>PUT /v1.0/admin/memory</c>) on a Durable node. Reading memory statistics
    /// or top keys on a Durable node does not raise; the reply carries <c>Applicable</c> false.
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
