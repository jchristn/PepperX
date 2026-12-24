namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a path goes through a file as if it were a folder (409): nothing can be inside a file.
    /// </summary>
    public class NotADirectoryException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public NotADirectoryException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.NotADirectory, statusCode, message, body)
        {
        }

        #endregion
    }
}
