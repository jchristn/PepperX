namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a case-insensitive container already holds a name that differs only in case (409). The container
    /// treats both as the same name; choose another.
    /// </summary>
    public class NameCaseConflictException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public NameCaseConflictException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.NameCaseConflict, statusCode, message, body)
        {
        }

        #endregion
    }
}
