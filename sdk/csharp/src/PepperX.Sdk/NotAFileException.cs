namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when the path is a structured value or a link where a file was expected (409). Change a structured value
    /// over RESP or the value routes; resolve a link first.
    /// </summary>
    public class NotAFileException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public NotAFileException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.NotAFile, statusCode, message, body)
        {
        }

        #endregion
    }
}
