namespace PepperX.Sdk
{
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when too few storage nodes answer to write, or to read, an object now (503). Retrying may work;
    /// <see cref="PepperXRestClient.StorageHealthAsync"/> says what is wrong.
    /// </summary>
    public class StorageUnavailableException : PepperXException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">Human-readable message.</param>
        /// <param name="body">Raw response body, when available.</param>
        public StorageUnavailableException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.StorageUnavailable, statusCode, message, body)
        {
        }

        #endregion
    }
}
