namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when an operation would discard data and was not confirmed, for example restarting a Memory-mode node
    /// without <c>confirmDataLoss</c> (409).
    /// </summary>
    public class DataLossConfirmationRequiredException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public DataLossConfirmationRequiredException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.DataLossConfirmationRequired, statusCode, message, body)
        {
        }

        #endregion
    }
}
