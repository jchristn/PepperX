namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when the key has no version with the requested version ID (404). Without a version ID, a missing object
    /// is reported as null or false, not as this exception.
    /// </summary>
    public class NoSuchVersionException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public NoSuchVersionException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.NoSuchVersion, statusCode, message, body)
        {
        }

        #endregion
    }
}
