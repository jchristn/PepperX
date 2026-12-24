namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when the path is a folder where a file was expected (409). Read and write files; list a folder's entries
    /// instead.
    /// </summary>
    public class IsADirectoryException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public IsADirectoryException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.IsADirectory, statusCode, message, body)
        {
        }

        #endregion
    }
}
