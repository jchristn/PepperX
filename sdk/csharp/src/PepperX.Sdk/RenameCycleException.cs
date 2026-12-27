namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a folder would move into itself or one of its descendants (409).
    /// </summary>
    public class RenameCycleException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public RenameCycleException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.RenameCycle, statusCode, message, body)
        {
        }

        #endregion
    }
}
